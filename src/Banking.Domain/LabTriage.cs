namespace Banking.Domain;

public sealed class LabTriageSettings
{
    public int ProcessingMinutes { get; set; } = 15;
    public int ResponseMinutes { get; set; } = 10;
    public int ReviewMinutes { get; set; } = 60;

    public TimeSpan Threshold(bool response) =>
        TimeSpan.FromMinutes(Math.Clamp(response ? ResponseMinutes : ProcessingMinutes, 1, 10080));
    public TimeSpan ReviewWindow => TimeSpan.FromMinutes(Math.Clamp(ReviewMinutes, 1, 10080));
}

public sealed record LabWatch(string Stage, bool Pending, bool Response = false, bool Scheduled = false)
{
    public static LabWatch Wire(WireStatus status, bool posted) => status switch
    {
        WireStatus.Settled when !posted => new("Beneficiary posting", true),
        WireStatus.SentToFed or WireStatus.PendingAtFed => new(status.ToString(), true, true),
        WireStatus.Created or WireStatus.Validated or WireStatus.ReadyForFed => new(status.ToString(), true),
        _ => new(status.ToString(), false)
    };

    public static LabWatch Ach(AchEntry entry, AchFlow? flow, DateTimeOffset clock)
    {
        if (entry.Status == AchEntryStatus.PendingApproval) return new("PendingApproval", false);
        var future = entry.EffectiveEntryDate > DateOnly.FromDateTime(clock.UtcDateTime);
        var scheduled = entry.Status == AchEntryStatus.Batched && future || flow?.Stage switch
        {
            "Accepted" => flow.DistributionDue > clock,
            "Distributed" => flow.SettlementDue > clock,
            "Return scheduled" => flow.ReturnDue > clock,
            _ => false
        };
        var response = entry.Status == AchEntryStatus.SentToOperator && flow?.Accepted == null;
        var stage = string.IsNullOrWhiteSpace(flow?.Stage) ? entry.Status.ToString() : $"{entry.Status} / {flow.Stage}";
        return new(stage, entry.Status is AchEntryStatus.Entered or AchEntryStatus.Validated or AchEntryStatus.Batched
            or AchEntryStatus.SentToOperator or AchEntryStatus.Settled, response, scheduled);
    }
}
