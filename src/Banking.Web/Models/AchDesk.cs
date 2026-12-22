using Banking.Domain;

namespace Banking.Web.Models;

public sealed record AchDeskRow(Guid Id, Guid? File, string Company, string Name, decimal Amount,
    string? Trace, bool Origin, bool Credit, AchFlow Flow, bool OnUs)
{
    public decimal Net => OnUs ? 0 : Origin == Credit ? -Amount : Amount;
}

public sealed record AchAdvice(Guid Id, bool IsReturn, DateTimeOffset At, List<AchDeskRow> Items,
    decimal? Reserve, decimal Booked)
{
    public decimal Net => Items.Sum(x => x.Net) * (IsReturn ? -1 : 1);
    public bool Matched => Net == Reserve && Net == Booked;
}

public sealed record CompanyUsage(decimal Credits, decimal Debits, decimal Rolling, decimal Fees, int Count, int Returned);

public sealed record AchDeskModel(Bank Bank, DateTimeOffset Clock, DateOnly Day, AchDeskSetting Settings,
    List<AchDeskRow> Rows, List<AchAdvice> Advice, List<AchCompany> Companies, List<AchControl> Controls,
    List<AchPlan> Plans, List<AchActivity> History, List<AchUpload> Uploads, Dictionary<Guid, string> Accounts,
    int Sent, int Acknowledging, int Originated, int Received, int Changes, int Returns, int Forward,
    decimal Pending, decimal Suspense, Dictionary<string, CompanyUsage> Usage, decimal Exposure)
{
    public DateOnly Today => DateOnly.FromDateTime(Clock.UtcDateTime);
    public DateOnly NextDate => AchBusinessCalendar.IsBankingDay(Today) ? Today : AchBusinessCalendar.NextBankingDay(Today);
}
