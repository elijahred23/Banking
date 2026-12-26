using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed record MarketOrder(Guid RequestId, Guid DeskId, bool Borrow, decimal Amount,
    decimal QuoteRate, decimal ProposedRate, DateTimeOffset Expires);

public sealed partial class FedFundsTradeService
{
    public string[] DeskRoutes => options.Value.AutomatedRoutingNumbers ??
        ["990000001", "990000002", "990000003", "990000004", "990000005"];

    public async Task<List<MarketOffer>> OffersAsync(BankingDbContext db, Guid bankId, decimal amount,
        DateTimeOffset now, CancellationToken ct)
    {
        var routes = DeskRoutes;
        if (routes.Length == 0) return [];
        var desks = await db.Banks.AsNoTracking().Where(b => b.Id != bankId && b.CountryCode == "US"
            && b.FedParticipantId.Trim() != "" && routes.Contains(b.RoutingNumber)).ToListAsync(ct);
        var lines = await db.FedFundsCreditLines.AsNoTracking()
            .Where(l => l.LenderBankId == bankId || l.BorrowerBankId == bankId).ToListAsync(ct);
        var deskIds = desks.Select(d => d.Id).ToArray();
        var committed = await db.FedFundsTrades.Where(t => deskIds.Contains(t.LenderBankId)
            && t.Status == FedFundsTradeStatus.FundingPending && t.CreditReserved)
            .GroupBy(t => t.LenderBankId).Select(g => new { Bank = g.Key, Amount = g.Sum(t => t.Principal) })
            .ToDictionaryAsync(x => x.Bank, x => x.Amount, ct);
        var offers = new List<MarketOffer>();
        foreach (var desk in desks)
        foreach (var borrow in new[] { true, false })
        {
            var line = lines.SingleOrDefault(l => l.LenderBankId == (borrow ? desk.Id : bankId)
                && l.BorrowerBankId == (borrow ? bankId : desk.Id));
            offers.Add(FedFundsMarket.Quote(desk, borrow, amount, committed.GetValueOrDefault(desk.Id),
                line, now, options.Value.ReferenceRate));
        }
        return offers;
    }

    public Task<Guid> ProposeMarketAsync(FedFundsActor actor, MarketOrder order, CancellationToken ct) =>
        Transaction(db => SubmitMarket(db, actor, order, ct), ct);

    // The coordinator supplies its serializable transaction so the trade, local
    // approval and generation key commit together. Desk review remains asynchronous.
    public async Task<Guid> SubmitLabBorrowingAsync(BankingDbContext db, Guid bank, MarketOffer offer,
        CancellationToken ct)
    {
        var order = new MarketOrder(Guid.NewGuid(), offer.BankId, true, FedFundsMarket.Minimum,
            offer.Rate, offer.Rate, offer.Expires);
        var id = await SubmitMarket(db, new(bank, LabPolicy.Maker), order, ct);
        var trade = db.FedFundsTrades.Local.Single(t => t.Id == id);
        await DecideApproval(db, trade, new(bank, LabPolicy.Approver), true, ct);
        return id;
    }

    private async Task<Guid> SubmitMarket(BankingDbContext db, FedFundsActor actor, MarketOrder order, CancellationToken ct)
    {
        if (order.RequestId == Guid.Empty || order.ProposedRate is < 0 or > 100 ||
            decimal.Round(order.ProposedRate, 8) != order.ProposedRate)
            throw new InvalidOperationException("Invalid market request or rate.");
        var id = StableId(order.RequestId, 0, $"market:{actor.BankId:N}");
        var existing = await db.FedFundsTrades.SingleOrDefaultAsync(t => t.Id == id && t.ProposalBankId == actor.BankId, ct);
        if (existing != null)
        {
            if (existing.CreatedBy != actor.OperatorId || existing.Principal != order.Amount ||
                existing.AnnualRate != order.ProposedRate || existing.LenderBankId != (order.Borrow ? order.DeskId : actor.BankId)
                || existing.BorrowerBankId != (order.Borrow ? actor.BankId : order.DeskId))
                throw new InvalidOperationException("Request already used. Refresh the market.");
            return existing.Id;
        }
        await Eligible(db, actor.BankId, ct);
        var now = await db.SimulationStates.Where(x => x.Name == "default").Select(x => x.CurrentUtc).SingleAsync(ct);
        var offer = (await OffersAsync(db, actor.BankId, order.Amount, now, ct))
            .SingleOrDefault(o => o.BankId == order.DeskId && o.Borrow == order.Borrow);
        if (offer == null || offer.Expires != order.Expires || offer.Rate != order.QuoteRate)
            throw new InvalidOperationException("The quote changed or expired. Review the current market.");
        if (!offer.Eligible) throw new InvalidOperationException(offer.Blocker);
        var value = FedFundsMarket.ValueDate(now, options.Value.Holidays);
        var trade = new FedFundsTrade
        {
            Id = id, ProposalBankId = actor.BankId, CreatedBy = actor.OperatorId,
            LenderBankId = order.Borrow ? order.DeskId : actor.BankId,
            BorrowerBankId = order.Borrow ? actor.BankId : order.DeskId,
            Principal = order.Amount, AnnualRate = order.ProposedRate, ValueDate = value,
            MaturityDate = FedFundsPolicy.NextBusinessDay(value, options.Value.Holidays)
        };
        FedFundsPolicy.Validate(trade, options.Value.Holidays);
        db.FedFundsTrades.Add(trade);
        Audit(trade, "Proposed", actor.OperatorId, $"Market proposal at {order.ProposedRate}% for {order.Amount:C}.");
        var maker = $"desk-maker:{order.DeskId:N}";
        var accepted = FedFundsMarket.Accepts(offer, order.ProposedRate);
        trade.AcceptedBy = maker;
        Audit(trade, FedFundsMarket.Marker, maker,
            $"{offer.Strategy} desk quoted {offer.Rate}% at {now:u}. The lender requires at least its ask and the borrower pays at most its bid.");
        FedFundsPolicy.Transition(trade, accepted ? FedFundsTradeStatus.PendingApprovals : FedFundsTradeStatus.Rejected);
        Audit(trade, accepted ? "Accepted" : "Rejected", maker, accepted
            ? "Price and size accepted. Your independent approver must act before the simulated credit review."
            : "Proposed rate fell outside the simulated desk's price. No credit or cash moved.");
        return trade.Id;
    }

    private async Task ReviewMarketTrade(BankingDbContext db, FedFundsTrade trade, CancellationToken ct)
    {
        var borrow = trade.BorrowerBankId == trade.ProposalBankId;
        var desk = borrow ? trade.LenderBankId : trade.BorrowerBankId;
        if (!trade.Events.Any(e => e.EventType == FedFundsMarket.Marker)
            || trade.AcceptedBy != $"desk-maker:{desk:N}"
            || !trade.Approvals.Any(a => a.BankId == trade.ProposalBankId && a.Approved)
            || trade.Approvals.Any(a => a.BankId == desk)) return;
        var now = await db.SimulationStates.Where(x => x.Name == "default").Select(x => x.CurrentUtc).SingleAsync(ct);
        var offer = (await OffersAsync(db, trade.ProposalBankId, trade.Principal, now, ct))
            .SingleOrDefault(o => o.BankId == desk && o.Borrow == borrow);
        var reason = offer == null ? "Simulated desk disabled." :
            trade.ValueDate < DateOnly.FromDateTime(now.UtcDateTime) ? "Value date passed." : offer.Blocker;
        var reviewer = new FedFundsActor(desk, $"desk-approver:{desk:N}");
        Audit(trade, "DeskReview", reviewer.OperatorId, reason ??
            "Size, value date and active credit checked again. Accepted price retained.");
        await DecideApproval(db, trade, reviewer, reason == null, ct);
    }
}
