using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

public sealed record LabItem(string Status, DateTimeOffset Since, PaymentAttention Attention);
public sealed record DaySnapshot(Guid Id, string Name, ReportRunStatus Status);
public sealed record DayPanel(BankDayProgress Progress, List<DaySnapshot> Snapshots, LabDecision? Controls,
    List<DateOnly> Pending, List<DateOnly> Returns, int Delays, int Escalated);
public sealed record AutomationPage(LabProfile Profile, List<LabDecision> History, Dictionary<Guid, LabItem> States,
    DateTimeOffset Clock, int Participants, int Banks, int ClockGrants, List<FedFundsTrade> Loans,
    Dictionary<Guid, ReportRunStatus> Reports, int OpenReviews, int Delivered, int Accepted, int Settled, int Posted, DayPanel? Panel = null)
{
    public Dictionary<Guid, string> Requests { get; init; } = [];
}

[Authorize, AutoValidateAntiforgeryToken]
public sealed class AutomationController(IDbContextFactory<BankingDbContext> factory) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken token, DateOnly? day = null)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var p = await db.Set<LabProfile>().AsNoTracking().SingleOrDefaultAsync(x => x.BankId == bank, token)
            ?? new LabProfile { BankId = bank };
        var history = await db.Set<LabDecision>().Where(x => x.BankId == bank && x.Step != "Watch")
            .OrderByDescending(x => x.At).ThenBy(x => x.Id).Take(100).ToListAsync(token);
        var ids = history.Select(x => x.ItemId).ToArray();
        var wires = await db.WireTransfers.AsNoTracking().Where(x => x.BankId == bank && ids.Contains(x.Id))
            .Select(x => new
            {
                Wire = x,
                Accepted = x.Events.Any(e => e.EventType == "AcceptedByFed"),
                Delivered = db.MessageDeliveries.Any(e => e.WireTransferId == x.Id && e.Status == DeliveryStatus.Delivered)
            }).ToListAsync(token);
        var states = wires.ToDictionary(x => x.Wire.Id, x => new LabItem(x.Wire.Status.ToString(),
            x.Wire.CreatedDate, PaymentAttentionPolicy.For(x.Wire)));
        foreach (var a in await db.AchEntries.Where(x => x.OriginatingBankId == bank && ids.Contains(x.Id))
            .AsNoTracking().ToListAsync(token)) states[a.Id] = new(a.Status.ToString(), a.CreatedDate, PaymentAttentionPolicy.For(a, p.Day));
        var requests = await db.MessageExchanges.AsNoTracking().Where(x => (x.BankId == bank || x.CounterpartyBankId == bank)
            && ids.Contains(x.Id) && x.Type == MessageExchangeType.RequestForPayment)
            .ToDictionaryAsync(x => x.Id, x => x.Status.ToString(), token);
        var correlations = wires.Select(x => x.Wire.CorrelationId).ToArray();
        var settled = await db.FedSettlements.CountAsync(x => correlations.Contains(x.CorrelationId) && x.StatusCode == "ACSC", token);
        settled += wires.Count(x => x.Wire.Rail == PaymentRail.SwiftCbprPlus && x.Wire.Status == WireStatus.Settled);
        var clock = await db.SimulationStates.Where(x => x.Name == "default").Select(x => x.CurrentUtc).SingleAsync(token);
        var profiles = await db.Set<LabProfile>().AsNoTracking().ToListAsync(token);
        var loans = await db.FedFundsTrades.AsNoTracking().Where(x => (x.LenderBankId == bank || x.BorrowerBankId == bank)
            && x.CreatedBy == LabPolicy.Maker).OrderByDescending(x => x.ValueDate).ThenBy(x => x.Id).Take(8).ToListAsync(token);
        var reports = new Dictionary<Guid, ReportRunStatus>();
        DayPanel? panel = null;
        var reviews = 0;
        if (User.IsInRole(BankSecurity.Operations))
        {
            var today = DateOnly.FromDateTime(clock.UtcDateTime);
            var selected = day ?? today;
            var decisions = db.Set<LabDecision>().AsNoTracking().Where(x => x.BankId == bank);
            var progress = await BankDayReader.ReadAsync(db, bank, selected, today, token);
            var snapshots = await (from d in decisions
                join r in db.BankReportRuns on d.ItemId equals r.Id
                where d.Day == selected && (d.Step == "Report" || d.Step == "Follow-up")
                    && r.BankId == bank && r.Kind == BankReportKind.EndOfDayClose
                orderby d.At select new DaySnapshot(r.Id, r.TaskName, r.Status)).ToListAsync(token);
            var controls = await decisions.Where(x => x.Step == "Reconcile").OrderByDescending(x => x.At).FirstOrDefaultAsync(token);
            var pending = await decisions.Where(d => (d.Step == "Close due" || d.Step == "Report" && d.Key.EndsWith(":EndOfDayClose"))
                    && !decisions.Any(f => f.Day == d.Day && f.Step == "Follow-up"))
                .Select(d => d.Day).Distinct().OrderBy(d => d).ToListAsync(token);
            var returns = await decisions.Where(d => d.Step == "Generate" &&
                (db.AchEntries.Any(a => a.OriginatingBankId == bank && a.Id == d.ItemId && a.Status == AchEntryStatus.Returned)
                || db.WireTransfers.Any(w => w.BankId == bank && w.Id == d.ItemId && w.Status == WireStatus.Returned)))
                .Select(d => d.Day).Distinct().OrderByDescending(d => d).Take(10).ToListAsync(token);
            var delays = db.OperationsCases.Where(c => c.BankId == bank && c.CaseType == "AutomationDelay"
                && c.Status != OperationsCaseStatus.Resolved);
            panel = new(progress, snapshots, controls, pending, returns, await delays.CountAsync(token),
                await delays.CountAsync(c => c.Severity >= OperationsCaseSeverity.High, token));
            reports = await db.BankReportRuns.Where(x => x.BankId == bank && x.RequestedBy == LabPolicy.Operations
                && ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Status, token);
            reviews = await db.OperationsCases.CountAsync(x => x.BankId == bank && x.CaseType == "BankDayReview"
                && x.Status != OperationsCaseStatus.Resolved, token);
        }
        return View(new AutomationPage(p, history, states, clock, profiles.Count(LabPolicy.BankDayEnabled),
            await db.Banks.CountAsync(token), profiles.Count(x => x.ClockUntil > clock && x.State == "Running"
                && x.Continuous && x.Operations == LabPolicy.Automatic), loans, reports, reviews, wires.Count(x => x.Delivered), wires.Count(x => x.Accepted), settled,
            wires.Count(x => x.Wire.Status == WireStatus.Completed), panel) { Requests = requests });
    }

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public async Task<IActionResult> BankDay(CancellationToken token, bool exceptions = false)
    {
        if (!User.HasAllPermissions()) return Forbid();
        await using var db = await factory.CreateDbContextAsync(token);
        var clock = await db.SimulationStates.Where(x => x.Name == "default").Select(x => x.CurrentUtc).SingleAsync(token);
        return await Change((p, now) =>
        {
            if (p.State == "Quarantined") return false;
            p.Maker = p.Approver = p.Compliance = p.Network = p.Operations = LabPolicy.Automatic;
            p.Rail = "Mixed";
            p.Scenario = exceptions ? "Exceptions" : "Cycle";
            p.DailyCount = 6;
            p.DailyValue = 6000;
            p.Seconds = 6;
            p.Pending = 5;
            p.RetryLimit = 3;
            p.Failures = 0;
            p.HumanSince = null;
            p.Started = now;
            p.Day = null;
            p.ClockUntil = clock.AddDays(7);
            p.Continuous = true;
            p.State = "Running";
            return true;
        }, $"Bank day - all grants automatic, seven lab days of clock consent, $10,000 overnight lines. ACH exercises enabled = {exceptions}", token);
    }

    [HttpPost]
    public Task<IActionResult> Grant(string role, int mode, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(role) || !ModelState.IsValid || mode is < 0 or > 2) return Task.FromResult<IActionResult>(BadRequest());
        if (!User.IsInRole(role)) return Task.FromResult<IActionResult>(Forbid());
        return Change((p, _) =>
        {
            switch (role)
            {
                case BankSecurity.PaymentCreator: p.Maker = mode; break;
                case BankSecurity.PaymentApprover: p.Approver = mode; break;
                case BankSecurity.ComplianceOfficer: p.Compliance = mode; break;
                case BankSecurity.Operations: p.Operations = mode; break;
                case BankSecurity.NetworkOperator: p.Network = mode; break;
                default: return false;
            }
            return true;
        }, $"Grant {role} = {mode}", token);
    }

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public async Task<IActionResult> Clock(int hours, CancellationToken token)
    {
        if (!ModelState.IsValid || hours is < 0 or > 744) return BadRequest();
        await using var db = await factory.CreateDbContextAsync(token);
        var clock = await db.SimulationStates.SingleAsync(x => x.Name == "default", token);
        return await Change((p, _) =>
        {
            p.ClockUntil = hours == 0 ? null : clock.CurrentUtc.AddHours(hours);
            return true;
        }, $"Shared clock grant for {hours} lab hours", token);
    }

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public Task<IActionResult> Control(string command, int seed, int seconds, int count, decimal value,
        int pending, int retries, string? rail, string? scenario, bool humans, bool continuous, CancellationToken token) =>
        Change((p, now) =>
        {
            switch (command)
            {
                case "Full":
                    if (new[] { p.Maker, p.Approver, p.Compliance, p.Operations, p.Network }.Any(x => x != LabPolicy.Automatic))
                        return false;
                    rail = "Fedwire";
                    scenario = "Cycle";
                    count = 3;
                    value = 750;
                    pending = 5;
                    seconds = 10;
                    retries = 3;
                    seed = 42;
                    humans = false;
                    continuous = false;
                    goto case "Start";
                case "Start":
                    if (!ModelState.IsValid || seconds is < 2 or > 3600 || count is < 1 or > 500 ||
                        retries is < 0 or > 8 || value is < 1 or > 1000000 || pending is < 1 or > 5 ||
                        !(rail is "Fedwire" or "FedNow" && scenario is "Normal" or "Cycle" or "FalsePositive" or "Confirmed" or "Duplicate" or "OutOfOrder" or "Delay" or "Reject"
                        || rail == "ACH" && scenario is "Normal" or "Return" or "Correction" or "FileReject"
                        || LabPolicy.Exercise(rail, scenario)))
                        return false;
                    p.RetryLimit = retries;
                    p.Failures = 0;
                    p.Seed = seed;
                    p.Seconds = seconds;
                    p.DailyCount = count;
                    p.DailyValue = value;
                    p.Pending = pending;
                    p.Rail = rail!;
                    p.Scenario = scenario!;
                    p.Started = now;
                    p.Day = null;
                    p.HumanSince = humans && rail == "Fedwire" ? now : null;
                    p.Continuous = continuous;
                    p.State = "Running";
                    break;
                case "Pause" when p.State is "Running" or "Draining":
                    p.State = p.State == "Running" ? "Paused" : "PausedDrain";
                    break;
                case "Resume" when p.State is "Paused" or "PausedDrain":
                    p.State = p.State == "Paused" ? "Running" : "Draining";
                    break;
                case "Drain" when p.State == "Running": p.State = "Draining"; p.HumanSince = null; break;
                case "Emergency":
                    p.State = "Stopped";
                    p.ClockUntil = null;
                    p.HumanSince = null;
                    p.Continuous = false;
                    break;
                default: return false;
            }
            return true;
        }, command, token);

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public async Task<IActionResult> Takeover(Guid id, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var wire = await db.WireTransfers.Where(x => x.BankId == bank && x.Id == id)
            .Select(x => (PaymentRail?)x.Rail).SingleOrDefaultAsync(token);
        var request = await db.MessageExchanges.AnyAsync(x => x.CounterpartyBankId == bank && x.Id == id
            && x.Type == MessageExchangeType.RequestForPayment && x.Status == MessageExchangeStatus.Submitted, token);
        if (wire == null && !request && !await db.AchEntries.AnyAsync(x => x.OriginatingBankId == bank && x.Id == id, token))
            return NotFound();
        var key = $"take:{id}";
        if (!await db.Set<LabDecision>().AnyAsync(x => x.BankId == bank && x.Key == key, token))
        {
            var now = DateTimeOffset.UtcNow;
            db.Add(new LabDecision { BankId = bank, ItemId = id, Key = key, Step = "Takeover", At = now,
                Day = DateOnly.FromDateTime(now.UtcDateTime), Rail = request ? "Request" : wire?.ToString() ?? "ACH",
                Actor = User.Identity!.Name!, Reason = "Reserved for manual processing" });
            await db.SaveChangesAsync(token);
        }
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> Change(Func<LabProfile, DateTimeOffset, bool> apply, string reason, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var p = await db.Set<LabProfile>().SingleOrDefaultAsync(x => x.BankId == bank, token);
        if (p == null) db.Add(p = new LabProfile { BankId = bank });
        var before = p.State;
        var now = DateTimeOffset.UtcNow;
        if (!apply(p, now)) return BadRequest("Check the run state, limits and scenario for this rail.");
        p.Revision = Guid.NewGuid();
        p.Owner = null;
        p.Lease = null;
        p.Due = now;
        db.Add(new LabDecision { BankId = bank, Key = $"control:{p.Revision}", Actor = User.Identity!.Name!,
            Step = "Control", Reason = reason, At = now, Day = DateOnly.FromDateTime(now.UtcDateTime),
            Before = before, After = p.State, Rail = p.Rail });
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return Conflict("Profile changed. Reload before continuing."); }
        return RedirectToAction(nameof(Index));
    }
}
