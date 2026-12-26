using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public static class LabRunReader
{
    public static async Task<LabRun> Active(BankingDbContext db, LabProfile profile, CancellationToken ct)
    {
        var campaign = await db.StudioCampaigns.AsNoTracking().SingleAsync(x => x.BankId == profile.BankId
            && x.Kind == LabRunPlan.Kind && x.CreatedAt == profile.Started, ct);
        return LabRun.From(campaign);
    }

    public static async Task<string[]> Conflicts(BankingDbContext db, Guid bank, CancellationToken ct)
    {
        var wire = WireTraffic.StateName(bank);
        var ach = AchTraffic.BankPrefix(bank);
        var conflicts = await db.SimulationStates.Where(s => !s.IsPaused && (s.Name == wire || s.Name.StartsWith(ach)))
            .Select(s => s.Name == wire ? "Wire traffic" : "ACH traffic").ToListAsync(ct);
        conflicts.AddRange(await db.StudioDays.Where(d => d.BankId == bank && d.EndedAt == null)
            .Select(d => d.Kind + " studio day").ToListAsync(ct));
        return conflicts.Distinct().ToArray();
    }

    public static async Task<DateOnly> FirstDate(BankingDbContext db, Guid bank, DateOnly today, CancellationToken ct)
    {
        if (!AchBusinessCalendar.IsBankingDay(today) || await db.Set<LabDecision>().AnyAsync(d => d.BankId == bank
            && d.Day == today && (d.Step == "Generate" || d.Step == "Request" || d.Step == "Close due"
                || d.Step == "Run closed" || d.Step == "Run skipped"), ct))
            return AchBusinessCalendar.NextBankingDay(today);
        return today;
    }
}
