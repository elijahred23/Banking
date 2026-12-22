using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed class SimulationStateService(IDbContextFactory<BankingDbContext> dbFactory)
{
    public async Task<SimulationState> GetAsync(CancellationToken token = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        return await db.SimulationStates.AsNoTracking().SingleAsync(x => x.Name == "default", token);
    }

    public async Task<DateTimeOffset> UtcNowAsync(CancellationToken token = default) =>
        (await GetAsync(token)).CurrentUtc;

    public async Task<SimulationState> AdvanceAsync(TimeSpan duration, CancellationToken token = default)
    {
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromDays(31))
            throw new ArgumentOutOfRangeException(nameof(duration));
        await using var probe = await dbFactory.CreateDbContextAsync(token);
        SimulationState result = null!;
        await probe.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(token);
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            var state = await db.SimulationStates.SingleAsync(x => x.Name == "default", token);
            state.CurrentUtc = state.CurrentUtc.Add(duration);
            state.UpdatedDate = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            result = state;
        });
        return result;
    }

    public static async Task<LabClockMilestone> NextAchEvent(BankingDbContext db, Guid bankId, DateTimeOffset now,
        IEnumerable<DateOnly> dates, CancellationToken token)
    {
        var fallback = LabClockPolicy.Next(now,dates);
        var upcoming = await (from f in db.AchFlows join e in db.AchEntries on f.EntryId equals e.Id
            where f.Timed && (e.OriginatingBankId == bankId || e.ReceivingBankId == bankId && f.Distributed != null)
                && (f.Stage == "Accepted" || f.Stage == "Distributed" || f.Stage == "Return scheduled")
            select new { f.Stage, f.DistributionDue, f.SettlementDue, f.ReturnDue }).ToListAsync(token);
        return upcoming.Select(x => x.Stage switch
        {
            "Accepted" => new LabClockMilestone(x.DistributionDue!.Value,"ACH distribution"),
            "Distributed" => new LabClockMilestone(x.SettlementDue!.Value,"ACH settlement"),
            _ => new LabClockMilestone(x.ReturnDue!.Value,"ACH return settlement")
        }).Where(x => x.At > now).Append(fallback).MinBy(x => x.At)!;
    }

    public async Task<SimulationState> AdvanceToNextAchDateAsync(Guid bankId, CancellationToken token = default)
    {
        await using var probe = await dbFactory.CreateDbContextAsync(token);
        SimulationState result = null!;
        await probe.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(token);
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            var state = await db.SimulationStates.SingleAsync(x => x.Name == "default", token);
            var date = DateOnly.FromDateTime(state.CurrentUtc.UtcDateTime);
            var dates = await db.AchEntries.Where(x => x.OriginatingBankId == bankId
                && x.Status == AchEntryStatus.Batched && x.EffectiveEntryDate > date)
                .Select(x => x.EffectiveEntryDate).Distinct().ToListAsync(token);
            state.CurrentUtc = (await NextAchEvent(db,bankId,state.CurrentUtc,dates,token)).At;
            state.UpdatedDate = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            result = state;
        });
        return result;
    }

}
