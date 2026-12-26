using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public static class LabLease
{
    public static IQueryable<LabProfile> Due(BankingDbContext db, DateTimeOffset now) =>
        db.Set<LabProfile>().Where(p => (p.State == "Running" || p.State == "Draining")
            && p.Due <= now && (p.Lease == null || p.Lease <= now));

    public static async Task<bool> ClaimAsync(BankingDbContext db, Guid bank, Guid owner, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        return await Due(db, now).Where(p => p.BankId == bank).ExecuteUpdateAsync(set => set
            .SetProperty(p => p.Owner, owner).SetProperty(p => p.Lease, now.AddSeconds(30)), token) == 1;
    }
}
