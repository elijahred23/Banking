using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed record TreasurySnapshot(string Bank, DateTimeOffset Now, decimal Cash, decimal DaylightLimit,
    decimal CorrespondentAvailable, List<CashMovement> Movements, List<ReleaseCandidate> Candidates);

public static class TreasuryReader
{
    public static async Task<TreasurySnapshot> ReadAsync(BankingDbContext db, Guid id, CancellationToken ct)
    {
        // Read balances and their outstanding instructions together so a posting cannot be counted twice.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var result = await ReadPosition(db, id, ct);
            await tx.CommitAsync(ct);
            return result;
        });
    }

    // Caller owns the serializable transaction for the entire observation.
    internal static async Task<TreasurySnapshot> ReadPosition(BankingDbContext db, Guid id, CancellationToken ct)
    {
        var now = await db.SimulationStates.Where(x => x.Name == "default").Select(x => x.CurrentUtc).SingleAsync(ct);
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var end = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == id, ct);
        var flows = new List<CashMovement>();
        var ach = await (from e in db.AchEntries
            join f in db.AchFlows on e.Id equals f.EntryId
            where (e.OriginatingBankId == id || e.ReceivingBankId == id && f.Distributed != null)
                && e.OriginatingBankId != e.ReceivingBankId
                && (f.Stage == "Return scheduled" && f.ReturnDue < end && f.Returned == null ||
                    (f.Stage == "Accepted" || f.Stage == "Distributed") && f.SettlementDue < end && f.Settled == null)
            select new { e.Id, e.OriginatingBankId, e.TransactionCode, e.Amount, f.Stage, f.ReturnDue, f.SettlementDue, f.Window })
            .ToListAsync(ct);
        foreach (var a in ach)
        {
            var reversal = a.Stage == "Return scheduled";
            var due = reversal ? a.ReturnDue : a.SettlementDue;
            flows.Add(new(due!.Value, reversal ? "ACH return" : "ACH settlement",
                TreasuryForecast.AchDelta(a.Amount, a.TransactionCode, a.OriginatingBankId == id, reversal),
                a.Id, $"{a.Window} · {a.Stage}"));
        }

        var trades = await db.FedFundsTrades.AsNoTracking().Include(t => t.Obligations)
            .Where(t => (t.LenderBankId == id || t.BorrowerBankId == id) &&
                (t.Status == FedFundsTradeStatus.FundingPending || t.Status == FedFundsTradeStatus.Active ||
                 t.Status == FedFundsTradeStatus.MaturityDue || t.Status == FedFundsTradeStatus.Overdue)).ToListAsync(ct);
        var correlations = trades.SelectMany(t => t.Obligations).Select(o => o.CorrelationId).ToArray();
        var settled = await db.FedSettlements.Where(s => correlations.Contains(s.CorrelationId) && s.StatusCode == "ACSC")
            .Select(s => s.CorrelationId).ToHashSetAsync(ct);
        foreach (var trade in trades)
            flows.AddRange(TreasuryForecast.TradeFlows(trade, id, day, now, settled));

        var wires = await db.WireTransfers.Where(w => w.BankId == id && w.Direction == WireDirection.Outgoing
            && w.SenderBankId == id && w.ReceiverBankId != id
            && (w.Rail == PaymentRail.Fedwire || w.Rail == PaymentRail.FedNow)
            && (w.Status == WireStatus.PendingApproval || w.Status == WireStatus.Created ||
                w.Status == WireStatus.Validated || w.Status == WireStatus.ReadyForFed ||
                w.Status == WireStatus.SentToFed || w.Status == WireStatus.PendingAtFed)
            && !db.FedSettlements.Any(s => s.CorrelationId == w.CorrelationId)
            && !db.FedFundsPaymentObligations.Any(o => o.CorrelationId == w.CorrelationId))
            .OrderBy(w => w.CreatedDate)
            .Select(w => new { w.Id, w.Amount, w.Status, w.Rail, w.CreatedDate, w.CustomerReference }).ToListAsync(ct);
        var candidates = new List<ReleaseCandidate>();
        foreach (var w in wires)
        {
            if (w.Status == WireStatus.PendingApproval)
                candidates.Add(new(w.Id, w.Rail.ToString(), w.Amount, w.CreatedDate, w.CustomerReference ?? w.Id.ToString()[..8]));
            else flows.Add(new(now, w.Rail.ToString(), -w.Amount, w.Id, $"Immediate demand · {w.Status}"));
        }

        var checks = await db.CheckDeposits.Where(d => (d.DepositoryBankId == id || d.PayingBankId == id)
            && d.PayingBankId != null && d.PayingBankId != d.DepositoryBankId
            && d.Status == CheckDepositStatus.PresentedToPayingBank)
            .Select(d => new { d.Id, d.Amount, d.PayingBankId }).ToListAsync(ct);
        foreach (var d in checks)
            flows.Add(new(now, "Check presentment", d.PayingBankId == id ? -d.Amount : d.Amount, d.Id, "Assumes payment"));

        var available = await db.CorrespondentAccounts.Where(a => a.RespondentBankId == id)
            .SumAsync(a => (decimal?)(a.RespondentBalance - a.HeldBalance), ct) ?? 0;
        return new(bank.Name, now, bank.MasterAccountBalance, bank.FedwireCreditLimit, available, flows, candidates);
    }
}
