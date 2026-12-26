namespace Banking.Domain;

public sealed record ForecastPoint(DateTimeOffset Due, decimal Balance);
public sealed record StatementDraft(Guid AccountId, string Number, DateTimeOffset Start, DateTimeOffset End,
    decimal Opening, decimal Credits, decimal Debits, decimal Closing, int Entries, string Xml);
public sealed record TreasuryPackage(decimal OpeningCash, IReadOnlyList<ForecastPoint> Forecast,
    IReadOnlyList<StatementDraft> Drafts)
{
    public decimal ExpectedAt(DateTimeOffset at) =>
        Forecast.Where(x => x.Due <= at).OrderBy(x => x.Due).LastOrDefault()?.Balance ?? OpeningCash;
}

public static class TreasuryReviewPolicy
{
    public static string? ExceptionReason(FedFundsTrade trade, DateOnly day)
    {
        if (trade.Status is FedFundsTradeStatus.Repaid or FedFundsTradeStatus.Cancelled or FedFundsTradeStatus.Rejected)
            return null;
        if (trade.Status == FedFundsTradeStatus.FundingException) return "Funding exception";
        if (trade.Obligations.Any(o => o.Status == FedFundsObligationStatus.Failed
            && o.Type != FedFundsObligationType.Funding)) return "Repayment failed";
        if (trade.Status == FedFundsTradeStatus.Overdue ||
            trade.MaturityDate < day && trade.Status is (FedFundsTradeStatus.Active or FedFundsTradeStatus.MaturityDue))
            return "Maturity overdue";
        return null;
    }
}
