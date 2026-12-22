using Banking.Domain;
using Banking.Infrastructure;
using Banking.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

[Authorize, AutoValidateAntiforgeryToken]
public sealed partial class AchDeskController(IDbContextFactory<BankingDbContext> factory) : Controller
{
    private const string Reviewers = BankSecurity.Operations + "," + BankSecurity.ComplianceOfficer;
    private string Actor => User.Identity!.Name!;

    [HttpGet, Authorize(Roles = Reviewers + "," + BankSecurity.PaymentCreator + "," + BankSecurity.PaymentApprover)]
    public async Task<IActionResult> Index(DateOnly? date, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var id = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.SingleAsync(x => x.Id == id, token);
        var now = await AchProcessing.Clock(db, token);
        var day = date ?? AchSchedule.Day(now);
        if (!ModelState.IsValid || day.Year is < 2000 or > 2099) return BadRequest();
        var from = AchSchedule.At(day, TimeOnly.MinValue);
        var until = AchSchedule.At(day.AddDays(1), TimeOnly.MinValue);
        var settings = await db.AchDeskSettings.SingleOrDefaultAsync(x => x.BankId == id, token) ?? new();
        var items = from f in db.AchFlows
                    join e in db.AchEntries on f.EntryId equals e.Id
                    where e.OriginatingBankId == id || e.ReceivingBankId == id && f.Distributed != null
                    select new { e, f };
        var all = await items.Where(x => x.f.Settled >= from && x.f.Settled < until ||
                x.f.Returned >= from && x.f.Returned < until || x.f.Accepted >= from && x.f.Accepted < until
                || x.f.Settled == null && x.f.Stage != "Rejected" || x.f.Stage == "Positive pay"
                || x.f.Stage == "Return review" || x.f.Stage == "Return scheduled" || x.f.Stage == "Awaiting RDFI"
                || x.f.Reason.Contains("Suspense") || x.f.Stage == "Return sent" || x.f.Stage == "Dishonored" || x.f.Stage == "Contested")
            .OrderByDescending(x => x.e.CreatedDate).Select(x => new AchDeskRow(x.e.Id, x.e.Batch!.AchFileId,
                x.e.CompanyId, x.e.ReceiverName, x.e.Amount, x.e.TraceNumber, x.e.OriginatingBankId == id,
                x.e.TransactionCode == AchTransactionCode.CheckingCredit || x.e.TransactionCode == AchTransactionCode.SavingsCredit,
                x.f, x.e.OriginatingBankId == x.e.ReceivingBankId)).ToListAsync(token);
        var groups = all.Where(x => x.Flow.GroupId != null && x.Flow.Settled >= from && x.Flow.Settled < until)
            .Select(x => (Key: x.Flow.GroupId!.Value, At: x.Flow.Settled!.Value, Return: false, Row: x))
            .Concat(all.Where(x => x.Flow.ReturnGroupId != null && x.Flow.Returned >= from && x.Flow.Returned < until)
                .Select(x => (Key: x.Flow.ReturnGroupId!.Value, At: x.Flow.Returned!.Value, Return: true, Row: x)))
            .GroupBy(x => x.Key).ToList();
        var keys = groups.Select(g => g.Key).ToList();
        var receipts = await db.BalanceReceipts.Where(x => x.BankId == id && x.Rail == PaymentRail.Ach
            && x.AccountCode == $"BANK:{id:N}" && keys.Contains(x.PaymentKey))
            .ToDictionaryAsync(x => x.PaymentKey, x => x.Delta, token);
        var entryIds = all.Select(x => x.Id).ToList();
        var ledger = await db.AchLedgerEntries.Where(x => x.BankId == id && entryIds.Contains(x.AchEntryId)
            && x.AccountCode == $"FEDMASTER:{id:N}").ToListAsync(token);
        var advice = groups.Select(g =>
        {
            var first = g.First();
            var ids = g.Select(x => x.Row.Id).ToHashSet();
            var booked = ledger.Where(x => ids.Contains(x.AchEntryId) &&
                x.Description == (first.Return ? "Return settlement" : "Forward settlement")).Sum(x => x.Debit - x.Credit);
            return new AchAdvice(g.Key, first.Return, first.At, g.Select(x => x.Row).ToList(),
                first.Row.OnUs ? 0 : receipts.TryGetValue(g.Key, out var value) ? value : null, booked);
        }).OrderByDescending(x => x.At).ToList();
        var accounts = await db.Accounts.Where(x => x.Customer.BankId == id && x.Status == AccountStatus.Open)
            .ToDictionaryAsync(x => x.Id, x => x.AccountNumber, token);
        var files = db.AchFiles.Where(x => x.OriginatingBankId == id);
        var settled = items.Where(x => x.f.Settled >= from && x.f.Settled < until);
        var ops = User.IsInRole(BankSecurity.Operations);
        var maker = User.IsInRole(BankSecurity.PaymentCreator);
        var samples = await db.AchEntries.Where(x => x.OriginatingBankId == id && x.Amount > 0 &&
            x.EffectiveEntryDate >= day.AddDays(-29) && x.EffectiveEntryDate <= day &&
            x.Status != AchEntryStatus.PendingApproval && x.Status != AchEntryStatus.Entered && x.Status != AchEntryStatus.Rejected)
            .Select(x => new { x.CompanyId, x.Amount, x.EffectiveEntryDate, x.TransactionCode, x.Status }).ToListAsync(token);
        var usage = samples.GroupBy(x => x.CompanyId, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g =>
            new CompanyUsage(g.Where(x => x.EffectiveEntryDate == day && AchRules.IsCredit(x.TransactionCode)).Sum(x => x.Amount),
                g.Where(x => x.EffectiveEntryDate == day && AchRules.IsDebit(x.TransactionCode)).Sum(x => x.Amount),
                g.Where(x => x.EffectiveEntryDate >= day.AddDays(-6)).Sum(x => x.Amount),
                all.Where(x => x.Origin && x.Company.Equals(g.Key, StringComparison.OrdinalIgnoreCase)
                    && x.Flow.Settled >= from && x.Flow.Settled < until).Sum(x => x.Flow.Fee),
                g.Count(), g.Count(x => x.Status == AchEntryStatus.Returned)), StringComparer.OrdinalIgnoreCase);
        var exposure = await db.AchEntries.Where(x => x.OriginatingBankId == id && (x.Status == AchEntryStatus.Batched ||
            x.Status == AchEntryStatus.Validated || x.Status == AchEntryStatus.SentToOperator) &&
            (x.TransactionCode == AchTransactionCode.CheckingCredit || x.TransactionCode == AchTransactionCode.SavingsCredit))
            .SumAsync(x => x.Amount, token);
        return View(new AchDeskModel(bank, now, day, settings, all, advice,
            ops ? await db.AchCompanies.Where(x => x.BankId == id).ToListAsync(token) : [],
            ops ? await db.AchControls.Where(x => x.BankId == id).OrderByDescending(x => x.Created).ToListAsync(token) : [],
            maker ? await db.AchPlans.Where(x => x.BankId == id).ToListAsync(token) : [],
            ops ? await db.AchActivities.Where(x => x.BankId == id).OrderByDescending(x => x.At).Take(50).ToListAsync(token) : [],
            maker ? await db.AchUploads.Where(x => x.BankId == id).OrderByDescending(x => x.At).Take(25)
                .Select(x => new AchUpload { Id = x.Id, Result = x.Result, At = x.At }).ToListAsync(token) : [],
            accounts, await files.CountAsync(x => x.Status != "Ready" && x.CreatedDate >= from && x.CreatedDate < until, token),
            await files.CountAsync(x => x.Status == "SentToOperator" || x.Status == "ACK pending" || x.Status == "Reject pending", token),
            await settled.CountAsync(x => x.e.OriginatingBankId == id, token),
            await settled.CountAsync(x => x.e.ReceivingBankId == id, token),
            await settled.CountAsync(x => x.e.Status == AchEntryStatus.NocReceived, token),
            await settled.CountAsync(x => x.f.Returned != null, token), await settled.CountAsync(token),
            all.Where(x => x.Flow.Accepted != null && x.Flow.Settled == null).Sum(x => x.Net)
                - all.Where(x => x.Flow.Stage == "Return scheduled").Sum(x => x.Net),
            await db.AchLedgerEntries.Where(x => x.BankId == id && x.AccountCode == "ACH_SUSPENSE")
                .SumAsync(x => x.Debit - x.Credit, token), usage, exposure));
    }

    private async Task<IActionResult> Change(Func<BankingDbContext, Guid, DateTimeOffset, Task<string>> action,
        CancellationToken token, Guid? entry = null)
    {
        try
        {
            if (!ModelState.IsValid) throw new FormatException("Check all required fields and number formats.");
            string message = "";
            await AchProcessing.Atomic(factory, async db =>
            {
                var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
                message = await action(db, bank, await AchProcessing.Clock(db, token));
            }, token);
            TempData["Notice"] = message;
        }
        catch (FormatException error) { TempData["Error"] = error.Message; }
        return entry.HasValue ? RedirectToAction("Details", "Ach", new { id = entry }) : RedirectToAction(nameof(Index));
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new FormatException(message);
    }

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public Task<IActionResult> Settings(bool timed, bool managed, CancellationToken token) => Change(async (db, bank, now) =>
    {
        var settings = await db.AchDeskSettings.SingleOrDefaultAsync(x => x.BankId == bank, token);
        if (settings == null) db.AchDeskSettings.Add(settings = new() { BankId = bank });
        settings.Timed = timed;
        settings.Managed = managed;
        AchProcessing.Log(db, bank, null, "Settings", $"Timed {timed}, managed companies {managed}", now, Actor);
        return "Settings saved for new processing decisions.";
    }, token);

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public Task<IActionResult> Company(string companyId, string name, Guid accountId, decimal dailyCredits,
        decimal dailyDebits, decimal perEntry, decimal rolling, decimal reviewAbove, decimal fee,
        string[] allowed, string? originator, string risk, bool sameDay, bool prefund, bool active,
        CancellationToken token) => Change(async (db, bank, now) =>
    {
        companyId = companyId.Trim().ToUpperInvariant();
        Require(companyId.Length is > 0 and <= 10 && name.Length is > 0 and <= 16 && (originator?.Length ?? 0) <= 120
            && risk is "Standard" or "High" && allowed.Length > 0 && allowed.All(x => x is "Ppd" or "Ccd" or "Ctx" or "Web" or "Tel")
            && new[] { dailyCredits, dailyDebits, perEntry, rolling, reviewAbove, fee }.All(x => x >= 0 && x < 1_000_000_000_000m
                && decimal.Round(x, 2) == x) && perEntry > 0 && rolling > 0, "Check company details, SEC classes and limits.");
        Require(await db.Accounts.AnyAsync(x => x.Id == accountId && x.Customer.BankId == bank && x.Status == AccountStatus.Open, token),
            "Choose an open settlement account at this bank.");
        var c = await db.AchCompanies.SingleOrDefaultAsync(x => x.BankId == bank && x.CompanyId == companyId, token);
        if (c == null) db.AchCompanies.Add(c = new() { BankId = bank, CompanyId = companyId });
        c.Name = name.Trim(); c.AccountId = accountId; c.Active = active; c.SameDay = sameDay; c.Prefund = prefund;
        c.DailyCredits = dailyCredits; c.DailyDebits = dailyDebits; c.PerEntry = perEntry; c.Rolling = rolling;
        c.ReviewAbove = reviewAbove; c.Fee = fee; c.Risk = risk; c.Allowed = string.Join(',', allowed.Distinct());
        c.Originator = originator?.Trim() ?? "";
        AchProcessing.Log(db, bank, null, "Company", $"{companyId} · active {active} · {c.Allowed} · rolling {rolling}", now, Actor);
        return "Company profile saved.";
    }, token);

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public Task<IActionResult> Control(Guid accountId, string companyId, string kind, string? routing, string? target,
        decimal limit, DateOnly starts, DateOnly expires, string evidence, CancellationToken token) => Change(async (db, bank, now) =>
    {
        Require(await db.Accounts.AnyAsync(x => x.Id == accountId && x.Customer.BankId == bank, token), "Invalid account.");
        var authorization = kind is "Recurring" or "One time" or "Verified";
        Require(authorization || kind is "Stop" or "Allow" or "Block" or "Review", "Unknown rule.");
        Require(companyId.Length <= 10 && evidence.Length <= 240 && starts <= expires && limit is >= 0 and <= 99999999.99m
            && (!authorization || companyId != "*" && AbaRoutingNumberValidator.IsValid(routing ?? "")
                && target?.Length is > 0 and <= 17), "Check the date range, limit and recipient details.");
        db.AchControls.Add(new()
        {
            BankId = bank,
            AccountId = accountId,
            CompanyId = companyId.Trim().ToUpperInvariant(),
            Kind = kind,
            Routing = authorization ? routing! : "",
            Target = authorization ? target! : "",
            Limit = limit,
            Starts = starts,
            Expires = expires,
            Actor = Actor,
            Created = now,
            Active = true,
            Evidence = evidence.Trim()
        });
        AchProcessing.Log(db, bank, null, "Control", $"{kind} for {companyId}", now, Actor);
        return "Account rule recorded.";
    }, token);

    [HttpPost, Authorize(Roles = BankSecurity.Operations)]
    public Task<IActionResult> Revoke(Guid id, CancellationToken token) => Change(async (db, bank, now) =>
    {
        var rule = await db.AchControls.SingleOrDefaultAsync(x => x.BankId == bank && x.Id == id, token)
            ?? throw new FormatException("Rule not found.");
        rule.Active = false;
        AchProcessing.Log(db, bank, null, "Revoked", $"{rule.Kind} · {rule.Id}", now, Actor);
        return "Control revoked. Evidence retained.";
    }, token);
}
