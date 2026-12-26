using System.Text.Json;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web;

internal static partial class LabRecovery
{
    public static async Task QueueAsync(BankingDbContext db, Guid bankId, DeadLetterMessage deadLetter,
        CancellationToken token)
    {
        if (deadLetter.BankId != bankId || deadLetter.ReplayedDate != null)
            throw new InvalidOperationException("Stale replay request.");
        var replay = new OutboxMessage
        {
            BankId = bankId,
            Queue = deadLetter.Queue,
            Payload = deadLetter.Payload
        };
        db.OutboxMessages.Add(replay);
        deadLetter.ReplayedDate = DateTimeOffset.UtcNow;
        deadLetter.ReplayOutboxMessageId = replay.Id;
        if (deadLetter.ConsumerInboxMessageId is { } inboxId)
        {
            var inbox = await db.ConsumerInboxMessages.SingleOrDefaultAsync(x => x.Id == inboxId && x.BankId == bankId, token);
            if (inbox is not null) inbox.CompletedDate ??= deadLetter.ReplayedDate;
        }
    }

    public static async Task ReviewAsync(BankingDbContext db, LabProfile p, DateTimeOffset now,
        DateOnly date, CancellationToken token)
    {
        var history = db.Set<LabDecision>().Where(x => x.BankId == p.BankId);
        var failed = await db.DeadLetterMessages.Where(x => x.BankId == p.BankId && x.ReplayedDate == null
            && (x.Queue == Queues.WireCreated || x.Queue == Queues.AchEntryCreated)).OrderBy(x => x.FailedDate)
            .ToListAsync(token);
        var reviewed = new HashSet<Guid>();
        foreach (var dead in failed)
        {
            var wire = dead.Queue == Queues.WireCreated;
            Guid? id;
            try
            {
                id = wire ? JsonSerializer.Deserialize<WireCreated>(dead.Payload)?.WireId
                    : JsonSerializer.Deserialize<AchEntryCreated>(dead.Payload)?.EntryId;
            }
            catch (JsonException) { continue; }
            if (id == null || !reviewed.Add(id.Value)) continue;
            var created = await history.SingleOrDefaultAsync(x => x.ItemId == id && x.Step == "Generate", token);
            if (created == null || await history.AnyAsync(x => x.ItemId == id &&
                (x.Step == "Takeover" || x.Step == "Escalate"), token)) continue;
            var key = $"retry:{dead.Id}:{p.Operations}";
            if (await history.AnyAsync(x => x.Key == key, token)) continue;
            var attempts = await history.CountAsync(x => x.Step == "Replay" && x.ItemId == id, token);
            var eligible = wire
                ? await db.WireTransfers.AnyAsync(x => x.BankId == p.BankId && x.Id == id && x.Status == WireStatus.Created
                    && x.CorrelationId == created.Correlation && x.CreatedBy == LabPolicy.Maker, token)
                : await db.AchEntries.AnyAsync(x => x.OriginatingBankId == p.BankId && x.Id == id && x.AchBatchId == null
                    && x.CreatedBy == LabPolicy.Maker && x.Status == AchEntryStatus.Entered, token);
            var retry = eligible && attempts < p.RetryLimit &&
                dead.Error is "The operation has timed out." or "Execution Timeout Expired.";
            if (retry && now < dead.FailedDate.AddSeconds(10 * Math.Pow(2, attempts))) continue;
            var suggest = p.Operations == LabPolicy.Suggest;
            var reason = retry ? "Retry transient timeout with the original item identifier."
                : "Manual review required. State changed, error unknown or retry budget exhausted.";
            if (!suggest && retry)
                await QueueAsync(db, p.BankId, dead, token);
            else if (!suggest)
                db.OperationsCases.Add(new OperationsCase { BankId = p.BankId, Rail = created.Rail,
                    CaseType = "AutomationReplay", Reference = id.Value.ToString(), Summary = reason,
                    Notes = $"Dead letter {dead.Id}, queue {dead.Queue}, attempts {attempts}.", DueDate = now.AddHours(1) });
            db.Add(new LabDecision { BankId = p.BankId, ItemId = id, Correlation = created.Correlation,
                Step = suggest ? "Suggest" : retry ? "Replay" : "Escalate", Key = key, Actor = LabPolicy.Operations,
                Reason = reason, At = now, Day = date, Rail = created.Rail, Attempt = attempts + 1 });
        }
    }
}
