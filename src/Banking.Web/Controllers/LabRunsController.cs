using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Text.Json;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

public sealed class LabRunForm
{
    [Required, StringLength(100)] public string Title { get; set; } = "Three banking days";
    public int Seed { get; set; } = 42;
    public int Days { get; set; } = 3;
    public int Count { get; set; } = 6;
    public decimal Budget { get; set; } = 6000;
    public string Mix { get; set; } = "Exceptions";
    public Guid[] Peers { get; set; } = [];
}

public sealed record RunPeer(Guid Id, string Name, bool Ready);
public sealed record RunPage(string Bank, LabProfile Profile, List<RunPeer> Peers, List<StudioScenario> Plans,
    StudioScenario? Selected, LabRunPlan? Plan, List<StudioCampaign> Runs, DateOnly First, string[] Conflicts,
    int Consenting, int Banks, bool Domestic, Guid ControlId);

[Authorize(Roles = BankSecurity.Operations), AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LabRunsController(IDbContextFactory<BankingDbContext> factory) : Controller
{
    // Ticks renew the profile revision even when the operator has not changed the schedule.
    private static Task<Guid> LatestControl(BankingDbContext db, Guid bank, CancellationToken token) =>
        db.Set<LabDecision>().Where(d => d.BankId == bank && (d.Step == "Control" || d.Step == "Run start"))
            .OrderByDescending(d => d.At).ThenByDescending(d => d.Id).Select(d => d.Id).FirstOrDefaultAsync(token);

    [HttpGet]
    public async Task<IActionResult> Index(Guid? planId, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var local = await db.Banks.Where(b => b.Id == bank).Select(b => new { b.Name, b.CountryCode }).SingleAsync(token);
        var profiles = db.Set<LabProfile>().AsNoTracking();
        var profile = await profiles.SingleOrDefaultAsync(p => p.BankId == bank, token) ?? new LabProfile { BankId = bank };
        var peers = await db.Banks.Where(b => b.Id != bank && b.CountryCode == "US").OrderBy(b => b.Name)
            .Select(b => new RunPeer(b.Id, b.Name, profiles.Any(p => p.BankId == b.Id && p.Network == LabPolicy.Automatic
                && p.Operations == LabPolicy.Automatic && (p.State == "Running" || p.State == "Draining")))).ToListAsync(token);
        var plans = await db.StudioScenarios.AsNoTracking().Where(s => s.BankId == bank && s.Kind == LabRunPlan.Kind)
            .OrderByDescending(s => s.CreatedAt).ToListAsync(token);
        var selected = planId.HasValue ? plans.SingleOrDefault(x => x.Id == planId) : plans.FirstOrDefault();
        if (selected == null && planId.HasValue) return NotFound();
        var plan = selected == null ? null : LabRunPlan.Read(selected.PlanJson, bank);
        var runs = await db.StudioCampaigns.AsNoTracking().Where(s => s.BankId == bank && s.Kind == LabRunPlan.Kind)
            .OrderByDescending(s => s.CreatedAt).ToListAsync(token);
        var clock = await db.SimulationStates.Where(s => s.Name == "default").Select(s => s.CurrentUtc).SingleAsync(token);
        var first = await LabRunReader.FirstDate(db, bank, DateOnly.FromDateTime(clock.UtcDateTime), token);
        var last = plan == null ? first : plan.Dates(first)[^1];
        var end = new DateTimeOffset(last.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
        var consenting = await profiles.CountAsync(p => p.ClockUntil >= end && p.Operations == LabPolicy.Automatic
            && (p.BankId == bank || p.State == "Running" && p.Continuous), token);
        return View(new RunPage(local.Name, profile, peers, plans, selected, plan, runs, first,
            await LabRunReader.Conflicts(db, bank, token), consenting, await db.Banks.CountAsync(token), local.CountryCode == "US", await LatestControl(db, bank, token)));
    }

    [HttpPost]
    public async Task<IActionResult> Save(LabRunForm input, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var plan = new LabRunPlan(input.Seed, input.Days, input.Count, input.Budget, input.Mix, input.Peers);
        if (!ModelState.IsValid || !plan.Valid(bank) || string.IsNullOrWhiteSpace(input.Title)
            || await db.Banks.CountAsync(b => b.CountryCode == "US" && input.Peers.Contains(b.Id), token) != input.Peers.Length)
            return BadRequest("Choose 1 to 32 other US banks, a valid mix, 1 to 15 days, 1 to 24 items and a daily USD limit.");
        var scenario = new StudioScenario { BankId = bank, Kind = LabRunPlan.Kind, Title = input.Title.Trim(),
            PlanJson = JsonSerializer.Serialize(plan), CreatedBy = User.Identity!.Name ?? "Operations" };
        db.StudioScenarios.Add(scenario);
        await db.SaveChangesAsync(token);
        return RedirectToAction(nameof(Index), new { planId = scenario.Id });
    }

    [HttpPost]
    public async Task<IActionResult> Start(Guid planId, Guid controlId, DateOnly first, bool replace,
        bool overlap, CancellationToken token)
    {
        if (!ModelState.IsValid || !replace) return BadRequest("Confirm the local schedule replacement.");
        await using var probe = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, probe, token);
        var id = Guid.NewGuid();
        return await probe.Database.CreateExecutionStrategy().ExecuteAsync(async Task<IActionResult> () =>
        {
            await using var db = await factory.CreateDbContextAsync(token);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            if (await db.StudioCampaigns.AnyAsync(c => c.BankId == bank && c.Id == id && c.Kind == LabRunPlan.Kind, token))
                return RedirectToAction(nameof(Details), new { id });
            var saved = await db.StudioScenarios.AsNoTracking().SingleOrDefaultAsync(s => s.BankId == bank
                && s.Kind == LabRunPlan.Kind && s.Id == planId, token);
            if (saved == null) return NotFound();
            var plan = LabRunPlan.Read(saved.PlanJson, bank);
            var p = await db.Set<LabProfile>().SingleOrDefaultAsync(x => x.BankId == bank, token);
            if (p == null || !LabRunPlan.Authorized(p) || p.State == "Quarantined") return Forbid();
            if (await LatestControl(db, bank, token) != controlId || p.Rail == LabRunPlan.Rail && p.State is ("Running" or "Paused"))
                return Conflict("The schedule changed or a campaign is active. Stop generation and refresh the preview.");
            if (!await db.Banks.AnyAsync(b => b.Id == bank && b.CountryCode == "US", token)
                || await db.Banks.CountAsync(b => b.CountryCode == "US" && plan.Peers.Contains(b.Id), token) != plan.Peers.Length)
                return Conflict("Review the selected domestic participants.");
            if (!overlap && (await LabRunReader.Conflicts(db, bank, token)).Length > 0)
                return Conflict("An independent studio is active. Preview the plan again.");
            var clock = await db.SimulationStates.SingleAsync(s => s.Name == "default", token);
            var today = DateOnly.FromDateTime(clock.CurrentUtc.UtcDateTime);
            if (first != await LabRunReader.FirstDate(db, bank, today, token)) return Conflict("Refresh the banking dates before starting.");
            var now = DateTimeOffset.UtcNow;
            db.StudioCampaigns.Add(new StudioCampaign { Id = id, BankId = bank, Kind = LabRunPlan.Kind,
                Title = saved.Title, PlanJson = saved.PlanJson, FirstDate = first, PlannedDays = plan.Days, CreatedAt = now });
            db.Add(new LabDecision { BankId = bank, Key = $"run-start:{id:N}", Step = "Run start", ItemId = id,
                Correlation = saved.Id, Actor = User.Identity!.Name ?? "Operations", Day = today, At = now,
                Before = p.State, After = "Running", Rail = LabRunPlan.Rail,
                Reason = $"{saved.Title}. {plan.Days} banking days from {first:yyyy-MM-dd}. Seed {plan.Seed}." });
            p.Rail = LabRunPlan.Rail;
            p.Scenario = plan.Mix;
            p.DailyCount = plan.Count;
            p.DailyValue = plan.Budget;
            p.Seed = plan.Seed;
            p.State = "Running";
            p.Started = now;
            p.Day = null;
            p.HumanSince = null;
            p.Continuous = true;
            p.Failures = 0;
            p.Owner = null;
            p.Lease = null;
            p.Due = now;
            p.Revision = Guid.NewGuid();
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return RedirectToAction(nameof(Details), new { id });
        });
    }

    [HttpGet]
    public async Task<IActionResult> Details(Guid id, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var campaign = await db.StudioCampaigns.AsNoTracking().SingleOrDefaultAsync(c => c.BankId == bank
            && c.Kind == LabRunPlan.Kind && c.Id == id, token);
        if (campaign == null) return NotFound();
        return View(await LabRunEvidence.Read(db, campaign, token));
    }
}
