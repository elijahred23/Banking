using System.Text.Json;

namespace Banking.Domain;

public sealed record LabRunPlan(int Seed, int Days, int Count, decimal Budget, string Mix, Guid[] Peers)
{
    public const string Kind = "Lab";
    public const string Rail = "Campaign";

    public bool Valid(Guid bank) => Days is >= 1 and <= 15 && Count is >= 1 and <= 24
        && Budget is >= 1 and <= 1000000 && decimal.Round(Budget, 2) == Budget
        && Mix is "Normal" or "Exceptions" or "Wires"
        && Peers is { Length: > 0 and <= 32 } && !Peers.Contains(bank) && !Peers.Contains(Guid.Empty)
        && Peers.Distinct().Count() == Peers.Length;

    public static bool Authorized(LabProfile p) => p.Maker == LabPolicy.Automatic
        && p.Approver == LabPolicy.Automatic && p.Network == LabPolicy.Automatic
        && p.Compliance == LabPolicy.Automatic && p.Operations == LabPolicy.Automatic;

    public static LabRunPlan Read(string json, Guid bank)
    {
        var plan = JsonSerializer.Deserialize<LabRunPlan>(json);
        return plan != null && plan.Valid(bank) ? plan : throw new InvalidOperationException("Invalid multi-day plan.");
    }

    public DateOnly[] Dates(DateOnly first)
    {
        var dates = new DateOnly[Days];
        dates[0] = AchBusinessCalendar.IsBankingDay(first) ? first : AchBusinessCalendar.NextBankingDay(first);
        for (var i = 1; i < Days; i++) dates[i] = AchBusinessCalendar.NextBankingDay(dates[i - 1]);
        return dates;
    }

    // Relative days keep choices stable when a new run starts on another date.
    public LabSlot Slot(int day, int index)
    {
        var seed = unchecked(Seed + day * 1009 + index);
        var rail = Mix == "Wires" ? (index % 2 == 0 ? "Fedwire" : "FedNow") : LabPolicy.BankDayRail(index);
        var fixture = "Normal";
        if (Mix == "Exceptions")
        {
            var sequence = day + index / 3;
            fixture = rail switch
            {
                "ACH" => sequence % 2 == 0 ? "Return" : "Correction",
                "FedNow" => sequence % 2 == 0 ? "Duplicate" : "Reject",
                _ => new[] { "Delay", "Reject", "FalsePositive" }[sequence % 3]
            };
        }
        return new(rail, fixture, Peers[(int)((uint)seed % (uint)Peers.Length)], seed);
    }
}

public sealed record LabSlot(string Rail, string Fixture, Guid Peer, int Seed)
{
    public string Expected => Fixture switch
    {
        "Return" => "Returned", "Correction" => "NocReceived", "Reject" => "Rejected",
        _ => Rail == "ACH" ? "Posted" : "Settled"
    };
}

public sealed record LabRun(Guid Id, LabRunPlan Plan, DateOnly[] Dates)
{
    public string Prefix => $"run:{Id:N}:";
    public string SlotKey(int day, int slot) => $"{Prefix}{day}:{slot}";
    public string CloseKey(DateOnly day) => $"{Prefix}close:{day:yyyyMMdd}";
    public static LabRun From(StudioCampaign campaign)
    {
        var plan = LabRunPlan.Read(campaign.PlanJson, campaign.BankId);
        return new(campaign.Id, plan, plan.Dates(campaign.FirstDate));
    }
}
