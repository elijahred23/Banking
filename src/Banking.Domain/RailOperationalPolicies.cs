namespace Banking.Domain;

public sealed record AchProcessingWindow(string Name, TimeOnly Cutoff, bool SameDay,
    DateOnly SettlementDate, TimeOnly Distribution, TimeOnly Settlement);

public static class AchOperatingPolicy
{
    public static IReadOnlyList<AchProcessingWindow> For(DateTimeOffset simulatedNow)
    {
        var date = AchSchedule.Day(simulatedNow);
        if (!AchBusinessCalendar.IsBankingDay(date)) date = AchBusinessCalendar.NextBankingDay(date);
        return [
            new("Morning", new(10, 30), true, date, new(12, 0), new(13, 0)),
            new("Afternoon", new(14, 45), true, date, new(16, 0), new(17, 0)),
            new("Evening", new(16, 45), true, date, new(17, 30), new(18, 0))
        ];
    }

    public static DateOnly ReturnDeadline(DateOnly settlementDate, int bankingDays)
    {
        var result = settlementDate;
        for (var i = 0; i < bankingDays; i++) result = AchBusinessCalendar.NextBankingDay(result);
        return result;
    }
}

public sealed record CheckAvailabilitySchedule(decimal ImmediateAmount,
    decimal DeferredAmount, DateOnly AvailableDate, string Explanation);

public static class CheckAvailabilityPolicy
{
    public static CheckAvailabilitySchedule Standard(decimal amount, DateOnly depositDate)
    {
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        var immediate = Math.Min(amount, 225m);
        return new(immediate, amount - immediate, AchBusinessCalendar.NextBankingDay(depositDate),
            "Teaching schedule only: provisional credit remains subject to collection and return.");
    }
}

public static class FedwireOperatingPolicy
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    public static DateTimeOffset Local(DateTimeOffset now) => TimeZoneInfo.ConvertTime(now, Eastern);

    public static DateOnly BusinessDate(DateTimeOffset now)
    {
        var local = Local(now);
        return DateOnly.FromDateTime(local.DateTime).AddDays(local.Hour >= 21 ? 1 : 0);
    }

    // Core online transfers only. No extensions or special accounts in the lab.
    public static bool IsTeachingWindow(DateTimeOffset now,
        WireTransferType type = WireTransferType.CustomerCreditTransfer)
    {
        var time = TimeOnly.FromDateTime(Local(now).DateTime);
        var cutoff = type == WireTransferType.FinancialInstitutionCreditTransfer
            ? new TimeOnly(19, 0) : new TimeOnly(18, 45);
        return AchBusinessCalendar.IsBankingDay(BusinessDate(now))
            && (time >= new TimeOnly(21, 0) || time < cutoff);
    }
}

public sealed record FedNowTimeoutDecision(bool TimedOut, string NextAction);

public static class FedNowOperationsPolicy
{
    public static FedNowTimeoutDecision EvaluateReceiverTimeout(DateTimeOffset sent,
        DateTimeOffset now, TimeSpan threshold) => now - sent >= threshold
        ? new(true, "Open a correlated investigation; do not infer settlement or send a duplicate payment.")
        : new(false, "Continue monitoring the correlated receiver status.");
}

public enum SwiftChargeBearer { Our, Shared, Beneficiary }
public enum SwiftSettlementMethod { Serial, Cover }

public sealed record SwiftSettlementQuote(string SourceCurrency, string TargetCurrency,
    decimal SourceAmount, decimal ExchangeRate, decimal Fee, SwiftChargeBearer Charges,
    SwiftSettlementMethod Method)
{
    public decimal ConvertedAmount => decimal.Round(SourceAmount * ExchangeRate, 2);
    public decimal BeneficiaryAmount => Charges == SwiftChargeBearer.Beneficiary
        ? ConvertedAmount - Fee : ConvertedAmount;
    public decimal DebtorTotal => Charges == SwiftChargeBearer.Our
        ? SourceAmount + Fee : SourceAmount;
}

public static class SwiftSettlementPolicy
{
    public static void Validate(SwiftSettlementQuote quote)
    {
        if (quote.SourceAmount <= 0 || quote.ExchangeRate <= 0 || quote.Fee < 0
            || quote.BeneficiaryAmount < 0)
            throw new InvalidOperationException("FX amount, rate, and correspondent fees must produce positive settlement values.");
    }
}
