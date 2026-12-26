using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web;

internal static partial class LabRecovery
{
    private const string TriageCase = "AutomationDelay";

    public static async Task TriageAsync(BankingDbContext db, LabProfile profile, DateTimeOffset now,
        DateTimeOffset clock, LabTriageSettings settings, CancellationToken token)
    {
        if (profile.State is not ("Running" or "Draining") ||
            profile.Operations is not (LabPolicy.Suggest or LabPolicy.Automatic)) return;

        var bank = profile.BankId;
        var automatic = profile.Operations == LabPolicy.Automatic;
        var history = db.Set<LabDecision>().AsNoTracking().Where(x => x.BankId == bank);
        var excluded = history.Where(x => x.ItemId != null && (x.Step == "Takeover" || x.Step == "Watch" && x.After == "Finished"))
            .Select(x => x.ItemId);
        var enrollments = await history.Where(x => x.Step == "Generate" && x.ItemId != null
            && !excluded.Contains(x.ItemId)).ToListAsync(token);
        var ids = enrollments.Select(x => x.ItemId!.Value).ToArray();
        var wires = await db.WireTransfers.AsNoTracking().Where(w => w.BankId == bank && ids.Contains(w.Id)
            && w.CreatedBy == LabPolicy.Maker && w.Direction == WireDirection.Outgoing)
            .Select(w => new { w.Id, w.Status, w.CorrelationId, w.Rail,
                Posted = db.WireTransfers.Any(r => r.BankId == w.ReceiverBankId && r.SenderBankId == bank
                    && r.Direction == WireDirection.Incoming && r.CorrelationId == w.CorrelationId && r.Status == WireStatus.Completed)
            }).ToDictionaryAsync(w => w.Id, token);
        var entries = await db.AchEntries.AsNoTracking().Where(e => e.OriginatingBankId == bank
            && e.CreatedBy == LabPolicy.Maker && ids.Contains(e.Id))
            .Select(e => new { Entry = e, Flow = db.AchFlows.FirstOrDefault(f => f.EntryId == e.Id) })
            .ToDictionaryAsync(e => e.Entry.Id, token);
        var events = (await history.Where(x => x.ItemId.HasValue && ids.Contains(x.ItemId.Value)
            && (x.Step == "Watch" || x.Step == "Delay" || x.Step == "Suggest delay"))
            .OrderByDescending(x => x.At).ToListAsync(token)).ToLookup(x => x.ItemId);
        var cases = await db.OperationsCases.Where(c => c.BankId == bank && c.CaseType == TriageCase
            && c.Status != OperationsCaseStatus.Resolved).ToDictionaryAsync(c => c.Id, token);
        var taken = await history.Where(x => x.Step == "Takeover" && x.ItemId != null)
            .Select(x => x.ItemId!.Value).ToListAsync(token);

        foreach (var enrollment in enrollments)
        {
            var id = enrollment.ItemId!.Value;
            LabWatch state;
            if (enrollment.Rail == "ACH" && entries.TryGetValue(id, out var ach))
                state = LabWatch.Ach(ach.Entry, ach.Flow, clock);
            else if (wires.TryGetValue(id, out var wire) && wire.CorrelationId == enrollment.Correlation
                && wire.Rail.ToString() == enrollment.Rail)
                state = LabWatch.Wire(wire.Status, wire.Posted);
            else continue;

            var previous = events[id].FirstOrDefault(x => x.Step == "Watch");
            var stage = state.Scheduled ? "Scheduled" : state.Stage;
            var terminal = !state.Pending && stage is not ("PendingApproval" or "PendingComplianceReview");
            var current = terminal ? "Finished" : stage;
            if (previous == null || previous.After != current)
            {
                // Start wall time only on the first eligible observation. Never subtract simulated timestamps.
                if (previous == null && !state.Pending && !terminal) continue;
                db.Add(Decision(enrollment, "Watch", $"watch:{id:N}:{previous?.Id ?? Guid.Empty:N}",
                    $"Observed {stage}.", current));
                if (previous != null && events[id].Any(x => x.Key == $"delay:{previous.Id:N}"))
                {
                    var evidence = $"Progress observed from {previous.After} to {stage}. Review before closure.";
                    db.Add(Decision(enrollment, "Recovery", $"recovery:{previous.Id:N}", evidence, stage));
                    if (automatic && cases.TryGetValue(previous.Id, out var open))
                        Append(open, evidence);
                }
                continue;
            }
            if (!state.Pending || state.Scheduled || now - previous.At < settings.Threshold(state.Response)) continue;
            var key = $"delay:{previous.Id:N}";
            if (events[id].Any(x => x.Key == key || !automatic && x.Key == $"suggest:{key}")) continue;
            var reason = state.Response ? "Missing response. Verify the outcome before resubmission."
                : "Processing stalled. Inspect worker and posting evidence.";
            var summary = $"{stage} unchanged since {previous.At:u}. {reason}";
            db.Add(Decision(enrollment, automatic ? "Delay" : "Suggest delay", automatic ? key : $"suggest:{key}",
                automatic ? summary : $"Proposed Operations case. {summary}", stage));
            if (!automatic) continue;

            // The watch ID identifies this occurrence, including a later return to the same stage.
            db.OperationsCases.Add(new OperationsCase { Id = previous.Id, BankId = bank, Rail = enrollment.Rail,
                CaseType = TriageCase, Reference = id.ToString(), Summary = summary, CreatedDate = now,
                UpdatedDate = now, DueDate = now + settings.ReviewWindow, Severity = OperationsCaseSeverity.Medium,
                Notes = $"Generated on lab day {enrollment.Day:yyyy-MM-dd}. Observed at {now:u}." });
        }

        if (!automatic) return;
        foreach (var item in cases.Values.Where(c => c.DueDate <= now && c.Severity < OperationsCaseSeverity.High))
        {
            if (!Guid.TryParse(item.Reference, out var id) || taken.Contains(id)) continue;
            var key = $"overdue:{item.Id:N}";
            if (await history.AnyAsync(x => x.Key == key, token)) continue;
            var incident = await history.SingleOrDefaultAsync(x => x.ItemId == id && x.Key == $"delay:{item.Id:N}", token);
            if (incident == null) continue;
            item.Severity = OperationsCaseSeverity.High;
            Append(item, "Overdue review escalated to High.");
            db.Add(Decision(incident, "Overdue", key, $"Operations case {item.Id} overdue. Human review required.", "High"));
        }

        LabDecision Decision(LabDecision source, string step, string key, string reason, string after) => new()
        {
            BankId = bank, Day = source.Day, ItemId = source.ItemId, Correlation = source.Correlation,
            Actor = LabPolicy.Operations, Rail = source.Rail, At = now, Step = step, Key = key, Reason = reason, After = after
        };

        void Append(OperationsCase item, string evidence)
        {
            var notes = $"{item.Notes} {now:u} {evidence}";
            if (notes.Length <= 2000) item.Notes = notes;
            item.UpdatedDate = now;
        }
    }
}
