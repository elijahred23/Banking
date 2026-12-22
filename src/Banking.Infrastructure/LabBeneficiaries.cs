namespace Banking.Infrastructure;

// Published fictional payment instructions shared with the seeder. Never enumerate
// another participant's customer records to build an outgoing payment picker.
public sealed record LabBeneficiary(string Name, string Account)
{
    public static LabBeneficiary? Primary(string routing) => routing switch
    {
        "101000019" => new("John Smith", "123456"),
        "103000648" => new("Mary Jones", "654321"),
        "111901234" => new("Alice Carter", "445566"),
        "111000753" => new("Robert Lee", "778899"),
        "000000001" => new("Anna Müller", "DE89370400440532013000"),
        "000000002" => new("James Wilson", "GB82WEST12345698765432"),
        "990000001" or "990000002" or "990000003" or "990000004" or "990000005"
            => new($"Synthetic customer {(char)('A' + routing[^1] - '1')}", $"{routing}01"),
        _ => null
    };

    public static IEnumerable<LabBeneficiary> Published(string routing)
    {
        if (Primary(routing) is { } primary) yield return primary;
        foreach (var profile in TrafficPopulation.Profiles.Where(x => x.Routing == routing))
            yield return new(profile.Name, TrafficPopulation.AccountNumber(routing, profile.Number));
    }
}
