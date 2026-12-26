using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed record RunOutcome(DateOnly Day, int Number, LabSlot Choice, string Peer, string Result,
    string Observation, decimal? Amount, DayPayment? Payment, int Retries, string Journals, string? Prior, bool HoldMismatch, int CaseCount);
public sealed record LabRunEvidence(string Title, LabRun Run, Guid PlanId, Guid? PriorId, string State,
    DateTimeOffset Clock, List<RunOutcome> Outcomes, List<string> Notes, int HoldMismatches)
{
    public static async Task<LabRunEvidence> Read(BankingDbContext db, StudioCampaign campaign, CancellationToken ct)
    {
        var bank = campaign.BankId;
        var run = LabRun.From(campaign);
        var history = db.Set<LabDecision>().AsNoTracking().Where(d => d.BankId == bank);
        var start = await history.SingleAsync(d => d.Step == "Run start" && d.ItemId == campaign.Id, ct);
        var prior = await history.Where(d => d.Step == "Run start" && d.Correlation == start.Correlation && d.At < start.At)
            .OrderByDescending(d => d.At).Select(d => d.ItemId).FirstOrDefaultAsync(ct);
        var profile = await db.Set<LabProfile>().AsNoTracking().SingleOrDefaultAsync(x => x.BankId == bank, ct);
        var current = profile?.Rail == LabRunPlan.Rail && profile.Started == campaign.CreatedAt;
        var clock = await db.SimulationStates.Where(s => s.Name == "default").Select(s => s.CurrentUtc).SingleAsync(ct);
        var today = DateOnly.FromDateTime(clock.UtcDateTime);
        var prefix = run.Prefix;
        var decisions = await history.Where(d => d.Key.StartsWith(prefix)).OrderByDescending(d => d.At).ToListAsync(ct);
        var byKey = decisions.ToDictionary(d => d.Key);
        var priorPrefix = $"run:{prior:N}:";
        var priorDecisions = prior.HasValue ? await history.Where(d => d.Key.StartsWith(priorPrefix) && d.Step == "Generate")
            .ToListAsync(ct) : new List<LabDecision>();
        var submitted = decisions.Where(d => d.Step == "Generate").Concat(priorDecisions).ToList();
        var enrolled = submitted.Select(d => new EnrolledPayment(d.ItemId, d.Rail)).ToList();
        var payments = await BankDayReader.PaymentsAsync(db, bank, enrolled, today, ct);
        var states = submitted.Zip(payments).ToDictionary(pair => pair.First.Key, pair => pair.Second);
        var ids = decisions.Where(d => d.Step == "Generate" && d.ItemId.HasValue).Select(d => d.ItemId!.Value).ToArray();
        var retries = await history.Where(d => d.Step == "Replay" && d.ItemId.HasValue && ids.Contains(d.ItemId.Value))
            .GroupBy(d => d.ItemId!.Value).Select(g => new { Id = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.Count, ct);
        var wires = await db.LedgerEntries.Where(l => l.WireTransfer.BankId == bank && ids.Contains(l.WireTransferId))
            .Select(l => new { Id = l.WireTransferId, l.JournalId, l.Debit, l.Credit }).ToListAsync(ct);
        var ach = await db.AchLedgerEntries.Where(l => l.Entry.OriginatingBankId == bank && (l.BankId == bank || l.BankId == null)
            && ids.Contains(l.AchEntryId)).Select(l => new { Id = l.AchEntryId, l.JournalId, l.Debit, l.Credit }).ToListAsync(ct);
        var lines = wires.Concat(ach).ToLookup(l => l.Id);
        var references = ids.Select(id => id.ToString()).ToArray();
        var cases = await db.OperationsCases.Where(c => c.BankId == bank && references.Contains(c.Reference))
            .GroupBy(c => c.Reference).Select(g => new { Reference = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Reference, x => x.Count, ct);
        var controls = await PaymentReconciliationService.ReconcileAsync(db, bank, ct);
        var mismatches = controls.Findings.Where(f => f.Area == "Holds").Select(f => f.ItemId).ToArray();
        var affected = await db.WireTransfers.Where(w => w.BankId == bank && ids.Contains(w.Id)
            && w.FromAccountId.HasValue && mismatches.Contains(w.FromAccountId.Value)).Select(w => w.Id)
            .Concat(db.AchEntries.Where(e => e.OriginatingBankId == bank && ids.Contains(e.Id)
                && mismatches.Contains(e.OriginatingAccountId)).Select(e => e.Id)).ToListAsync(ct);
        var peers = run.Plan.Peers;
        var names = await db.Banks.Where(b => peers.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.Name, ct);
        var ended = decisions.Any(d => d.Step == "Run ended");
        var state = current ? profile!.State : ended ? "Generation ended" : "Replaced";
        var notes = decisions.Where(d => d.Step == "Run ended" || d.Step == "Run closed")
            .Select(d => $"{d.Day:yyyy-MM-dd} / {d.Reason}").ToList();
        if (current && profile!.State == "Running")
        {
            if (today < run.Dates[0]) notes.Insert(0, $"Waiting for the first banking date {run.Dates[0]:yyyy-MM-dd}.");
            var banks = await db.Banks.CountAsync(ct);
            var ready = await db.Set<LabProfile>().CountAsync(p => p.State == "Running" && p.Continuous
                && p.Operations == LabPolicy.Automatic && p.ClockUntil > clock, ct);
            if (ready < banks) notes.Insert(0, $"Shared clock consent and participation at {ready} of {banks} banks. Advance manually or obtain the remaining grants.");
        }
        if (current && !LabRunPlan.Authorized(profile!)) notes.Insert(0, "Automatic role consent is incomplete.");
        var outcomes = new List<RunOutcome>();
        for (var day = 0; day < run.Dates.Length; day++)
        {
            var date = run.Dates[day];
            var closed = ended || !current || date < today || byKey.ContainsKey(run.CloseKey(date))
                || profile?.State is "Stopped" or "Draining" or "PausedDrain";
            for (var number = 0; number < run.Plan.Count; number++)
            {
                var key = run.SlotKey(day, number);
                var choice = run.Plan.Slot(day, number);
                var decision = byKey.GetValueOrDefault(key);
                var item = states.GetValueOrDefault(key);
                var id = decision?.ItemId ?? Guid.Empty;
                var journals = lines[id].GroupBy(l => l.JournalId).ToArray();
                var unbalanced = journals.Any(g => !JournalControl.IsBalanced(g.Select(l => new JournalLine(l.Debit, l.Credit))));
                var missing = journals.Length == 0 && item?.Status is "Settled" or "Posted" or "NocReceived" or "Returned";
                var rejectedPosting = item?.Status == "Rejected" && journals.Length > 0;
                var journal = rejectedPosting ? "Posted on rejection" : unbalanced ? "Unbalanced" : missing ? "Missing" : journals.Length > 0 ? $"{journals.Length} balanced" : "None";
                var outcome = decision?.Step == "Run skipped" ? "Skipped" : item == null ? (closed ? "Not generated" : "Planned")
                    : missing || unbalanced || rejectedPosting || affected.Contains(id) || item.Status == "Unknown" ? "Review"
                    : item.Blocked ? "Pending" : item.Status == choice.Expected ? "Matched" : "Unexpected";
                var detail = item == null ? decision?.Reason ?? (closed ? "No instruction recorded" :
                    decisions.FirstOrDefault(d => d.Step == "Wait" && d.Key.StartsWith(key + ":"))?.Reason ?? "Awaiting generation")
                    : $"{item.Status} / {item.Explanation}";
                outcomes.Add(new(date, number + 1, choice, names.GetValueOrDefault(choice.Peer, "Unavailable"),
                    outcome, detail, decision?.Amount, item, retries.GetValueOrDefault(id), journal,
                    states.GetValueOrDefault($"{priorPrefix}{day}:{number}")?.Status, affected.Contains(id), cases.GetValueOrDefault(id.ToString())));
            }
        }
        return new(campaign.Title, run, start.Correlation!.Value, prior, state, clock, outcomes, notes, controls.HoldMismatches);
    }
}
