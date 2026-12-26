using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed record LabRoster(int Missing, IReadOnlyList<Guid> Conflicts)
{
    public static async Task<LabRoster> ReconcileAsync(BankingDbContext db, bool provision, CancellationToken token)
    {
        var missing = 0;
        var conflicts = new List<Guid>();
        var desired = new[] {
            ("Central Oklahoma Bank", "990000001", "LABBANKA", "COBAUS44XXX", 5_000_000m),
            ("First Prairie Bank", "990000002", "LABBANKB", "FPBAUS44XXX", 3_000_000m),
            ("Red River Network Bank", "990000003", "LABBANKC", "RRNBUS44XXX", 2_500_000m),
            ("Heartland Trust Bank", "990000004", "LABBANKD", "HTBAUS44XXX", 7_000_000m),
            ("Community Savings Bank", "990000005", "LABBANKE", "CSBAUS44XXX", 1_500_000m)
        };
        foreach (var (name, routing, participant, bic, balance) in desired)
        {
            var matches = await db.Banks.AsNoTracking().Where(x => x.RoutingNumber == routing ||
                x.FedParticipantId == participant || x.Bic == bic).ToListAsync(token);
            if (matches.Count > 0)
            {
                if (matches.Count != 1 || matches[0].RoutingNumber != routing || matches[0].FedParticipantId != participant
                    || matches[0].Bic != bic || matches[0].CountryCode != "US")
                    conflicts.AddRange(matches.Select(x => x.Id));
                continue;
            }
            missing++;
            if (!provision) continue;
            var bank = DatabaseInitializer.Bank(name, routing, participant, balance, 100_000m);
            bank.Bic = bic;
            db.Banks.Add(bank);
        }
        return new LabRoster(missing, conflicts.Distinct().ToArray());
    }
}
