using System.ComponentModel.DataAnnotations;

namespace Banking.Domain;

public sealed class AchDeskSetting
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    public bool Timed { get; set; }
    public bool Managed { get; set; }
}

public sealed class AchCompany
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    [MaxLength(10)] public string CompanyId { get; set; } = "";
    [MaxLength(16)] public string Name { get; set; } = "";
    public Guid AccountId { get; set; }
    public bool Active { get; set; }
    public bool SameDay { get; set; }
    public bool Prefund { get; set; }
    public decimal DailyCredits { get; set; }
    public decimal DailyDebits { get; set; }
    public decimal PerEntry { get; set; }
    public decimal Rolling { get; set; }
    public decimal ReviewAbove { get; set; }
    public decimal Fee { get; set; }
    [MaxLength(48)] public string Allowed { get; set; } = "";
    [MaxLength(120)] public string Originator { get; set; } = "";
    [MaxLength(16)] public string Risk { get; set; } = "";
}

public sealed class AchControl
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    public Guid AccountId { get; set; }
    [MaxLength(10)] public string CompanyId { get; set; } = "";
    [MaxLength(24)] public string Kind { get; set; } = "";
    [MaxLength(9)] public string Routing { get; set; } = "";
    [MaxLength(17)] public string Target { get; set; } = "";
    public decimal Limit { get; set; }
    public DateOnly Starts { get; set; }
    public DateOnly Expires { get; set; }
    [MaxLength(240)] public string Evidence { get; set; } = "";
    public bool Active { get; set; }
    public Guid? UsedBy { get; set; }
    [MaxLength(120)] public string Actor { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}

public sealed class AchFlow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EntryId { get; set; }
    [MaxLength(24)] public string Stage { get; set; } = "";
    [MaxLength(350)] public string Reason { get; set; } = "";
    public decimal Fee { get; set; }
    public DateTimeOffset? Accepted { get; set; }
    public DateTimeOffset? DistributionDue { get; set; }
    public DateTimeOffset? Distributed { get; set; }
    public DateTimeOffset? SettlementDue { get; set; }
    public DateTimeOffset? Settled { get; set; }
    public DateTimeOffset? Posted { get; set; }
    public Guid? GroupId { get; set; }
    public Guid? ReturnGroupId { get; set; }
    public DateTimeOffset? ReturnDue { get; set; }
    public DateTimeOffset? Returned { get; set; }
    [MaxLength(3)] public string ReturnCode { get; set; } = "";
    [MaxLength(24)] public string Window { get; set; } = "";
    public bool Timed { get; set; }
    public bool RiskCleared { get; set; }
    [MaxLength(120)] public string ReleasedBy { get; set; } = "";
}

public sealed class AchActivity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    public Guid? EntryId { get; set; }
    [MaxLength(32)] public string Kind { get; set; } = "";
    [MaxLength(500)] public string Detail { get; set; } = "";
    [MaxLength(120)] public string Actor { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public sealed class AchPlan
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    public Guid EntryId { get; set; }
    [MaxLength(80)] public string Label { get; set; } = "";
    public int EveryDays { get; set; }
    public DateOnly NextDate { get; set; }
    public bool Active { get; set; }
    [MaxLength(120)] public string Actor { get; set; } = "";
}

public sealed class AchUpload
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    public Guid AccountId { get; set; }
    [MaxLength(64)] public string Reference { get; set; } = "";
    public string Original { get; set; } = "";
    [MaxLength(500)] public string Result { get; set; } = "";
    [MaxLength(120)] public string Actor { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

public sealed class AchLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    public Guid EntryId { get; set; }
    public Guid? SourceId { get; set; }
    public Guid? UploadId { get; set; }
    [MaxLength(24)] public string Kind { get; set; } = "";
}
