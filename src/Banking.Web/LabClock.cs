using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web;

internal static class LabClock
{
    // The lowest bank's expiring lease elects one writer. Manual advances use
    // the same serializable default-state row and reset the wall-time gate.
    internal static async Task TryAdvance(BankingDbContext db, LabProfile leader, SimulationState clock,
        DateTimeOffset now, CancellationToken token)
    {
        if (clock.UpdatedDate > now.AddSeconds(-30)) return;
        var profiles = await db.Set<LabProfile>().OrderBy(x => x.BankId).ToListAsync(token);
        if (profiles[0].BankId != leader.BankId || profiles.Count != await db.Banks.CountAsync(token)
            || profiles.Any(p => p.Operations != LabPolicy.Automatic || p.State != "Running"
                || !p.Continuous || !(p.ClockUntil > clock.CurrentUtc))) return;
        var date = DateOnly.FromDateTime(clock.CurrentUtc.UtcDateTime);
        if (AchBusinessCalendar.IsBankingDay(date))
        {
            var closed = await db.Set<LabDecision>().Where(x => x.Key == $"phase:{date:yyyyMMdd}:3")
                .Select(x => x.BankId).ToListAsync(token);
            if (profiles.Any(x => x.Maker == LabPolicy.Automatic && !closed.Contains(x.BankId))) return;
        }
        if (await db.AchFlows.AnyAsync(f => f.Timed && (f.Stage == "Accepted" && f.DistributionDue <= clock.CurrentUtc
            || f.Stage == "Distributed" && f.SettlementDue <= clock.CurrentUtc
            || f.Stage == "Return scheduled" && f.ReturnDue <= clock.CurrentUtc), token)
            || await db.AchEntries.AnyAsync(x => x.CreatedBy == LabPolicy.Maker &&
                (x.Status == AchEntryStatus.Entered || x.Status == AchEntryStatus.Validated ||
                 x.Status == AchEntryStatus.Batched && x.EffectiveEntryDate <= date ||
                 x.Status == AchEntryStatus.SentToOperator), token)) return;

        // Keep the value date open while a lab desk or funding wire is in flight.
        if (await db.FedFundsTrades.AnyAsync(t => t.CreatedBy == LabPolicy.Maker && t.ValueDate <= date
            && (t.Status == FedFundsTradeStatus.PendingApprovals || t.Status == FedFundsTradeStatus.FundingPending), token))
            return;

        var next = LabClockPolicy.Next(clock.CurrentUtc, []);
        foreach (var p in profiles)
        {
            var due = await SimulationStateService.NextAchEvent(db, p.BankId, clock.CurrentUtc, [], token);
            if (due.At < next.At) next = due;
        }
        if (profiles.Any(x => x.ClockUntil < next.At)) return;
        foreach (var p in profiles)
            db.Add(new LabDecision { BankId = p.BankId, Key = $"clock:{next.At.UtcTicks}", Step = "Clock",
                Actor = LabPolicy.Operations, Before = clock.CurrentUtc.ToString("u"), After = next.At.ToString("u"),
                Reason = next.Label, Day = date, At = now, Rail = "Shared" });
        clock.CurrentUtc = next.At;
        clock.UpdatedDate = now;
    }
}
