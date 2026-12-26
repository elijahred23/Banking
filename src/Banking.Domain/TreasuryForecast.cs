namespace Banking.Domain;

public sealed record CashMovement(DateTimeOffset Due, string Source, decimal Delta, Guid Id, string Basis);
public enum TreasuryPriority { Oldest, Smallest, Instant }
public sealed record ReleaseCandidate(Guid Id, string Rail, decimal Amount, DateTimeOffset Created, string Reference);
public sealed record ReleasePlan(ReleaseCandidate Payment, bool Fits, decimal Remaining);
public sealed record TreasuryWindow(DateTimeOffset At, CashMovement[] Items, decimal Balance)
{
    public decimal In => Items.Where(x => x.Delta > 0).Sum(x => x.Delta);
    public decimal Out => -Items.Where(x => x.Delta < 0).Sum(x => x.Delta);
    public string Drivers => string.Join(", ", Items.Where(x => x.Delta < 0).GroupBy(x => x.Source)
        .OrderBy(g => g.Sum(x => x.Delta)).Select(g => g.Key));
}

public sealed record TreasuryForecast(decimal Cash, decimal Target, TreasuryWindow[] Windows)
{
    public decimal Incoming => Windows.Sum(w => w.In);
    public decimal Outgoing => Windows.Sum(w => w.Out);
    public decimal Closing => Cash + Incoming - Outgoing;
    public decimal Low => Math.Min(Cash, Windows.Select(w => w.Balance).DefaultIfEmpty(Cash).Min());
    public decimal Shortfall => Math.Max(0, Target - Low);
    public decimal Surplus => Math.Max(0, Low - Target);
    public TreasuryWindow? FirstBreach => Cash < Target ? null : Windows.FirstOrDefault(w => w.Balance < Target);

    public IEnumerable<ReleasePlan> Plan(IEnumerable<ReleaseCandidate> payments, TreasuryPriority priority)
    {
        var remaining = Surplus;
        var ordered = priority switch
        {
            TreasuryPriority.Smallest => payments.OrderBy(p => p.Amount).ThenBy(p => p.Created),
            TreasuryPriority.Instant => payments.OrderByDescending(p => p.Rail == nameof(PaymentRail.FedNow)).ThenBy(p => p.Created),
            _ => payments.OrderBy(p => p.Created)
        };
        foreach (var p in ordered.ThenBy(p => p.Id))
        {
            var fits = p.Amount <= remaining;
            if (fits) remaining -= p.Amount;
            yield return new(p, fits, remaining);
        }
    }

    public static TreasuryForecast Project(DateTimeOffset now, decimal cash, decimal target,
        IEnumerable<CashMovement> movements)
    {
        if (target < 0) throw new ArgumentOutOfRangeException(nameof(target));
        var end = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        var running = cash;
        var windows = new List<TreasuryWindow>();
        foreach (var group in movements.Where(m => m.Due < end && m.Delta != 0)
            .GroupBy(m => m.Due < now ? now : m.Due).OrderBy(g => g.Key))
        {
            running += group.Sum(x => x.Delta);
            windows.Add(new(group.Key, group.OrderBy(x => x.Delta).ToArray(), running));
        }
        return new(cash, target, windows.ToArray());
    }

    public static decimal AchDelta(decimal amount, AchTransactionCode code, bool originator, bool reversal)
    {
        var debitOriginator = AchRules.IsCredit(code) != reversal;
        return debitOriginator == originator ? -amount : amount;
    }

    public static IEnumerable<CashMovement> TradeFlows(FedFundsTrade trade, Guid bank,
        DateOnly day, DateTimeOffset now, IReadOnlySet<Guid> settled)
    {
        if (trade.LenderBankId != bank && trade.BorrowerBankId != bank) yield break;
        var lender = trade.LenderBankId == bank;
        var funding = trade.Status == FedFundsTradeStatus.FundingPending;
        if (!funding && trade.Status is not (FedFundsTradeStatus.Active or FedFundsTradeStatus.Overdue
            or FedFundsTradeStatus.MaturityDue)) yield break;
        var obligations = trade.Obligations.Where(o => (o.Type == FedFundsObligationType.Funding) == funding).ToList();
        var sign = lender == funding ? -1m : 1m;
        if (!funding && obligations.Count == 0 && trade.MaturityDate <= day)
        {
            var interest = FedFundsInterestCalculator.Calculate(trade.Principal, trade.AnnualRate,
                trade.ValueDate, trade.MaturityDate);
            yield return new(now, "Fed funds maturity", sign * (trade.Principal + interest),
                trade.Id, "Estimated principal and interest due today or overdue");
        }
        foreach (var o in obligations.Where(o => o.DueDate <= day &&
            o.Status != FedFundsObligationStatus.Settled && !settled.Contains(o.CorrelationId)))
        {
            if (o.Status == FedFundsObligationStatus.Failed && sign > 0) continue;
            yield return new(now, $"Fed funds {o.Type}", sign * o.Amount, trade.Id,
                $"Due {o.DueDate:yyyy-MM-dd} · {o.Status}");
        }
    }
}
