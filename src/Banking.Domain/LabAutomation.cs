using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Banking.Domain;

public sealed class LabProfile
{
    [Key] public Guid BankId { get; set; }
    public int Maker { get; set; }
    public int Approver { get; set; }
    public int Compliance { get; set; }
    public int Operations { get; set; }
    public int Network { get; set; }
    [MaxLength(20)] public string State { get; set; } = "Idle";
    public bool Continuous { get; set; }
    public DateTimeOffset? HumanSince { get; set; }
    public int Seed { get; set; } = 42;
    public int Seconds { get; set; } = 10;
    public int DailyCount { get; set; } = 3;
    [Column(TypeName = "decimal(19,4)")] public decimal DailyValue { get; set; } = 1000;
    public int Pending { get; set; } = 5;
    [MaxLength(16)] public string Rail { get; set; } = "Fedwire";
    [MaxLength(20)] public string Scenario { get; set; } = "Cycle";
    public DateOnly? Day { get; set; }
    public DateTimeOffset? Started { get; set; }
    public DateTimeOffset Due { get; set; }
    public DateTimeOffset? Lease { get; set; }
    public Guid? Owner { get; set; }
    public DateTimeOffset? ClockUntil { get; set; }
    public int RetryLimit { get; set; } = 3;
    public int Failures { get; set; }
    public Guid Revision { get; set; }
}

public sealed class LabDecision
{
    [Key] public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BankId { get; set; }
    public Guid? ItemId { get; set; }
    public Guid? Correlation { get; set; }
    [MaxLength(180)] public string Key { get; set; } = "";
    [MaxLength(120)] public string Actor { get; set; } = "";
    [MaxLength(40)] public string Step { get; set; } = "";
    [MaxLength(60)] public string Before { get; set; } = "";
    [MaxLength(60)] public string After { get; set; } = "";
    [MaxLength(500)] public string Reason { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public DateOnly Day { get; set; }
    [Column(TypeName = "decimal(19,4)")] public decimal Amount { get; set; }
    [MaxLength(16)] public string Rail { get; set; } = "";
    public int Policy { get; set; } = 1;
    public int Attempt { get; set; } = 1;
}

public static class LabPolicy
{
    public const string Maker = "lab:v1:maker", Approver = "lab:v1:approver",
        Compliance = "lab:v1:compliance", Operations = "lab:v1:operations";
    public const int Manual = 0, Suggest = 1, Automatic = 2;

    public static bool BankDayEnabled(LabProfile p) =>
        p.State == "Running" && p.Rail == "Mixed" && p.Maker == Automatic && p.Approver == Automatic
        && p.Network == Automatic && p.Operations == Automatic && p.Compliance == Automatic;

    public static string BankDayRail(int slot) => (slot % 3) switch
    {
        0 => "Fedwire", 1 => "FedNow", _ => "ACH"
    };

    public static string BankDayFixture(string rail, int slot, DateOnly date, bool exceptions)
    {
        if (rail != "ACH") return Fixture("Cycle", slot / 3);
        if (!exceptions || slot < 3) return "Normal";
        return date.DayNumber % 2 == 0 ? "Return" : "Correction";
    }

    public static string Fixture(string scenario, int slot) => scenario == "Cycle"
        ? new[] { "Normal", "FalsePositive", "Confirmed" }[slot % 3] : scenario;

    public static bool? Screen(WireTransfer wire, LabDecision? creation)
    {
        if (creation is not { Step: "Generate", Actor: Maker, Policy: 1 }
            || creation.BankId != wire.BankId || creation.ItemId != wire.Id
            || creation.Correlation != wire.CorrelationId || wire.CreatedBy != Maker
            || wire.Status != WireStatus.PendingComplianceReview || wire.ComplianceStatus != "ReviewRequired"
            || wire.ComplianceReason?.Contains("Exact synthetic watchlist term: SANCTIONED", StringComparison.Ordinal) != true || wire.ReceiverName != "SANCTIONED PARTY (lab)")
            return null;
        return creation.Reason switch { "FalsePositive" => true, "Confirmed" => false, _ => null };
    }

    public static readonly TimeSpan RequestLifetime = TimeSpan.FromMinutes(5);

    public static bool Exercise(string? rail, string? scenario) => rail switch
    {
        "Request" => scenario is "Normal" or "Accept" or "Decline" or "Expire",
        "Check" => scenario is "Normal" or "Duplicate" or "Return",
        "SwiftCbprPlus" => scenario is "Normal" or "Reject",
        "Cases" => scenario is "Investigate" or "Cancel",
        _ => false
    };

    public static string Draft(WireTransfer wire, WireCaseType type)
    {
        var response = WireCasePolicy.ResponseMessageType(type, wire.Rail);
        var outcome = type == WireCaseType.ReturnRequest
            ? "Cancellation requested. Review any separate return before confirming a refund."
            : $"Observed status {wire.Status}. Verify settlement and posting separately.";
        return $"Draft {response} for {WireCasePolicy.RequestMessageType(type, wire.Rail)} on {wire.CorrelationId}. {outcome}";
    }

    public static bool Eligible(LabProfile p, WireTransfer wire, bool enrolled) =>
        wire.BankId == p.BankId && wire.SenderBankId == p.BankId && wire.Direction == WireDirection.Outgoing
        && (wire.Rail == PaymentRail.Fedwire || (wire.Rail == PaymentRail.FedNow || wire.Rail == PaymentRail.SwiftCbprPlus && p.Rail == "SwiftCbprPlus") && wire.CreatedBy == Maker)
        && wire.TransferType == WireTransferType.CustomerCreditTransfer
        && !string.IsNullOrWhiteSpace(wire.CreatedBy)
        && !string.Equals(wire.CreatedBy, Approver, StringComparison.OrdinalIgnoreCase)
        && (wire.CreatedBy == Maker ? enrolled : wire.CreatedBy != WireTraffic.Maker
            && p.HumanSince is { } since && wire.CreatedDate >= since && wire.CreatedDate >= p.Started);

    public static bool CanSend(Bank bank, decimal amount, PaymentRail rail) => rail switch
    {
        PaymentRail.SwiftCbprPlus => bank.SwiftEnabled,
        PaymentRail.Fedwire => PaymentRiskPolicy.WithinFedwireLiquidity(bank, amount),
        PaymentRail.FedNow => bank.FedNowEnabled && bank.FedNowSendEnabled && bank.MasterAccountBalance >= amount
            && amount <= FedNowProfile.CustomerCreditTransferLimit,
        _ => false
    };

    public static bool CanReceive(Bank bank, PaymentRail rail) => rail == PaymentRail.Fedwire
        || rail == PaymentRail.SwiftCbprPlus && bank.SwiftEnabled
        || rail == PaymentRail.FedNow && bank.FedNowEnabled && bank.FedNowReceiveEnabled && bank.FedNowOnline;

    public static bool Fits(LabProfile p, int count, decimal used, decimal amount) =>
        count < p.DailyCount && amount > 0 && amount <= p.DailyValue - used;
}
