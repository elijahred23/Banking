namespace Banking.Domain;

public sealed record AchSchedule(string Window, DateTimeOffset Distribution, DateTimeOffset Settlement)
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
    public static DateTimeOffset Local(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Eastern);
    public static DateOnly Day(DateTimeOffset utc) => DateOnly.FromDateTime(Local(utc).DateTime);
    public static DateTimeOffset At(DateOnly date, TimeOnly time) =>
        new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(time), Eastern));

    public static decimal SameDayLimit(DateOnly day) =>
        day >= new DateOnly(2027, 9, 17) ? 10_000_000m : 1_000_000m;

    public static AchSchedule Select(DateTimeOffset now, DateOnly effective, decimal amount, bool sameDay)
    {
        var day = Day(now);
        var local = TimeOnly.FromDateTime(Local(now).DateTime);
        var next = AchOperatingPolicy.For(now).FirstOrDefault(w => local < w.Cutoff);
        var banking = AchBusinessCalendar.IsBankingDay(day);
        if (banking && next != null && effective <= day && sameDay && amount <= SameDayLimit(day))
            return new(next.Name, At(day, next.Distribution), At(day, next.Settlement));

        var due = effective > day ? effective : AchBusinessCalendar.NextBankingDay(day);
        while (!AchBusinessCalendar.IsBankingDay(due)) due = due.AddDays(1);
        var distribution = At(due, new(6, 0));
        if (banking && next != null) distribution = At(day, next.Distribution);
        else if (banking && local < new TimeOnly(20, 0)) distribution = At(day, new(22, 0));
        else if (banking && local < new TimeOnly(22, 45)) distribution = At(day, new(23, 30));
        return new("Standard", distribution, At(due, new(8, 30)));
    }
}

public static class AchExceptions
{
    public static readonly IReadOnlyDictionary<string, string> Reasons = new Dictionary<string, string>
    {
        ["R01"] = "Insufficient funds",
        ["R02"] = "Closed account",
        ["R03"] = "Account not found",
        ["R04"] = "Invalid account",
        ["R05"] = "Unauthorized corporate code on consumer account",
        ["R07"] = "Authorization revoked",
        ["R08"] = "Payment stopped",
        ["R09"] = "Uncollected funds",
        ["R10"] = "Unauthorized consumer debit",
        ["R11"] = "Authorization terms disputed",
        ["R13"] = "Invalid routing",
        ["R16"] = "Frozen account",
        ["R20"] = "Non-transaction account",
        ["R23"] = "Credit refused",
        ["R24"] = "Duplicate",
        ["R29"] = "Unauthorized corporate debit"
    };

    public static bool WrittenStatement(string code) => code is "R05" or "R07" or "R10" or "R11";

    public static bool Eligible(AchEntry e, string code) => code switch
    {
        "R23" => AchRules.IsCredit(e.TransactionCode),
        "R05" or "R29" => AchRules.IsDebit(e.TransactionCode) && e.SecCode is AchStandardEntryClass.Ccd or AchStandardEntryClass.Ctx,
        "R07" or "R10" or "R11" => AchRules.IsDebit(e.TransactionCode) && e.SecCode is AchStandardEntryClass.Ppd or AchStandardEntryClass.Tel or AchStandardEntryClass.Web,
        "R01" or "R08" or "R09" => AchRules.IsDebit(e.TransactionCode),
        _ => Reasons.ContainsKey(code)
    };

    public static DateOnly Deadline(DateOnly settlement, string code)
    {
        if (!WrittenStatement(code)) return AchOperatingPolicy.ReturnDeadline(settlement, 2);
        var end = settlement.AddDays(60);
        return AchBusinessCalendar.IsBankingDay(end) ? end : AchBusinessCalendar.NextBankingDay(end);
    }

    public static string? Scenario(AchProcessingScenario scenario) => scenario switch
    {
        AchProcessingScenario.InvalidRoutingNumber => "R13",
        AchProcessingScenario.AccountClosed => "R02",
        AchProcessingScenario.InvalidAccountNumber => "R04",
        AchProcessingScenario.AccountNotFound => "R03",
        AchProcessingScenario.InsufficientFunds => "R01",
        _ => null
    };

    public static string? CheckAccount(AchEntry entry, Account? account)
    {
        if (Scenario(entry.Scenario) is string forced) return forced;
        if (account is null) return "R03";
        if (account.Status == AccountStatus.Closed) return "R02";
        if (account.Status != AccountStatus.Open) return "R16";
        if (AchRules.IsDebit(entry.TransactionCode) && account.AvailableBalance < entry.Amount)
            return account.Balance >= entry.Amount && account.UncollectedBalance > 0 ? "R09" : "R01";
        return null;
    }
}
