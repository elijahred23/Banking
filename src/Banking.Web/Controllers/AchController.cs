using Banking.Domain;
using Banking.Infrastructure;
using Banking.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

[Authorize]
public sealed class AchController(IDbContextFactory<BankingDbContext> dbFactory,
    SimulationStateService simulation, NachaFileParser parser) : Controller
{
    public async Task<IActionResult> Index(CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == bankId, token);
        var entries = await db.AchEntries.Where(x => x.OriginatingBankId == bankId
                || x.ReceivingBankId == bankId && (x.Status == AchEntryStatus.SentToOperator && db.AchFlows.Any(f => f.EntryId == x.Id && f.Distributed != null)
                    || x.Status == AchEntryStatus.Settled || x.Status == AchEntryStatus.Posted
                    || x.Status == AchEntryStatus.Returned || x.Status == AchEntryStatus.NocReceived))
            .OrderByDescending(x => x.CreatedDate).AsNoTracking().ToListAsync(token);
        return View(new AchIndexViewModel(bank, entries));
    }

    [HttpGet]
    public async Task<IActionResult> Instructions(CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == bankId, token);

        var sourceAccounts = await db.Accounts
            .Where(x => x.Customer.BankId == bankId)
            .OrderBy(x => x.Customer.Name)
            .Select(x => new AchInstructionAccountViewModel(
                x.Customer.Name, x.AccountNumber, x.Balance - x.HeldBalance))
            .AsNoTracking()
            .ToListAsync(token);

        var destinations = await db.Banks.Where(x => x.Id != bankId && x.CountryCode == bank.CountryCode)
            .OrderBy(x => x.Name).Select(x => new AchInstructionDestinationViewModel(
                x.Name, "Supplied by receiver", "Enter receiver instructions", x.RoutingNumber))
            .AsNoTracking().ToListAsync(token);

        return View(new AchInstructionsViewModel(bank, sourceAccounts, destinations));
    }

    [HttpGet, Authorize(Roles = BankSecurity.PaymentCreator)]
    public async Task<IActionResult> Create(CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        return View(await PopulateAsync(new CreateAchViewModel { EffectiveEntryDate = await FirstDate(db, token) }, bankId, db, token));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = BankSecurity.PaymentCreator)]
    public async Task<IActionResult> RandomFill(AchPaymentPurpose purpose, CancellationToken token)
    {
        if (!ModelState.IsValid || !AchEntryProfile.Standard().Any(x => x.Purpose == purpose))
            return BadRequest("Select payroll, vendor payment or consumer debit.");

        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var country = await db.Banks.Where(x => x.Id == bankId).Select(x => x.CountryCode).SingleAsync(token);
        var routes = await db.Banks.Where(x => x.Id != bankId && x.CountryCode == country)
            .Select(x => x.RoutingNumber).ToListAsync(token);
        var receivers = routes.Where(AbaRoutingNumberValidator.IsValid)
            .SelectMany(route => LabBeneficiary.Published(route)
                .Where(x => x.Name.Length <= 22 && x.Account.Length <= 17)
                .Select(x => new { Route = route, x.Name, x.Account })).ToList();
        if (receivers.Count == 0) return BadRequest("No published ACH receivers are available for this bank.");

        var accounts = await db.Accounts.Where(x => x.Customer.BankId == bankId && x.Status == AccountStatus.Open)
            .Select(x => new { x.Id, Available = x.Balance - x.HeldBalance }).ToListAsync(token);
        var companies = await db.AchCompanies.AsNoTracking().Where(x => x.BankId == bankId).ToListAsync(token);
        var managed = await db.AchDeskSettings.AnyAsync(x => x.BankId == bankId && x.Managed, token);
        var profiles = AchEntryProfile.Standard().Where(x => x.Purpose == purpose).ToList();
        var choices = (from company in companies
                       where company.Active && (company.Originator == "" ||
                           string.Equals(company.Originator, User.Identity?.Name, StringComparison.OrdinalIgnoreCase))
                       join account in accounts on company.AccountId equals account.Id
                       from profile in profiles
                       where company.Allowed.Split(',').Contains(profile.Sec.ToString(), StringComparer.OrdinalIgnoreCase)
                       let limit = profile.SampleLimitCents(account.Available, company)
                       where limit > 0
                       select (account.Id, company.Name, company.CompanyId, Profile: profile, Limit: limit)).ToList();
        if (!managed && choices.Count == 0)
        {
            var id = $"LAB{Guid.NewGuid():N}"[..10].ToUpperInvariant();
            choices.AddRange(from account in accounts
                             from profile in profiles
                             let limit = profile.SampleLimitCents(account.Available, null)
                             where limit > 0
                             select (account.Id, "LAB PAYMENTS", id, profile, limit));
        }
        if (choices.Count == 0)
            return BadRequest("No eligible account and company for this purpose. Check available funds and company permissions.");

        var choice = choices[Random.Shared.Next(choices.Count)];
        var receiver = receivers[Random.Shared.Next(receivers.Count)];
        var cents = Random.Shared.Next(1, choice.Limit + 1);
        return Json(new
        {
            OriginatingAccountId = choice.Id, CompanyName = choice.Name, choice.CompanyId,
            SecCode = (int)choice.Profile.Sec, TransactionCode = (int)choice.Profile.Code,
            ReceiverName = receiver.Name, ReceivingRoutingNumber = receiver.Route,
            ReceivingAccountNumber = receiver.Account,
            Amount = (cents / 100m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
            EffectiveEntryDate = await FirstDate(db, token),
            EntryDescription = purpose switch
            {
                AchPaymentPurpose.Payroll => "PAYROLL",
                AchPaymentPurpose.VendorPayment => "VENDOR",
                _ => "PAYMENT"
            },
            Addenda05 = $"Lab payment {Guid.NewGuid():N}"[..20]
        });
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = BankSecurity.PaymentCreator)]
    public async Task<IActionResult> Create(CreateAchViewModel model, CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var account = await db.Accounts.Include(x => x.Customer)
            .SingleOrDefaultAsync(x => x.Id == model.OriginatingAccountId && x.Customer.BankId == bankId, token);
        if (account is null) ModelState.AddModelError(nameof(model.OriginatingAccountId), "Select an account owned by the active bank.");
        if (model.Purpose == AchPaymentPurpose.TaxPaymentEftps)
            ModelState.AddModelError(nameof(model.Purpose), "Use the EFTPS-style form for tax payments.");
        if (account is not null)
        {
            var candidate = Candidate(model, account, bankId);
            foreach (var error in AchRules.Validate(candidate, await FirstDate(db, token)))
                ModelState.AddModelError(error.Field, error.Message);
            if (AchRules.IsCredit(model.TransactionCode) && account.AvailableBalance < model.Amount)
                ModelState.AddModelError(nameof(model.Amount), "The originating account has insufficient available funds.");
        }
        if (!ModelState.IsValid) return View(await PopulateAsync(model, bankId, db, token));
        var entryId = await CreateEntryAsync(db, account!, bankId, model.CompanyName, model.CompanyId, model.SecCode,
            model.ReceiverName, model.ReceivingRoutingNumber, model.ReceivingAccountNumber,
            model.TransactionCode, model.Amount, model.EntryDescription, model.EffectiveEntryDate,
            model.Addenda05, model.Purpose, model.CaseType, token);
        return RedirectToAction(nameof(Details), new { id = entryId });
    }

    public async Task<IActionResult> Batches(CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == bankId, token);
        var batches = await db.AchBatches.Include(x => x.Entries).Where(x => x.OriginatingBankId == bankId)
            .OrderByDescending(x => x.EffectiveEntryDate).AsNoTracking().ToListAsync(token);
        return View(new AchBatchIndexViewModel(bank, batches));
    }

    public async Task<IActionResult> Files(CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == bankId, token);
        var files = await db.AchFiles.Include(x => x.Batches).ThenInclude(x => x.Entries)
            .Where(x => x.OriginatingBankId == bankId).OrderByDescending(x => x.CreatedDate).AsNoTracking().ToListAsync(token);
        return View(new AchFileIndexViewModel(bank, files));
    }

    public async Task<IActionResult> Returns(CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == bankId, token);
        var returns = await db.AchReturns.Include(x => x.Entry).Where(x => x.Entry.OriginatingBankId == bankId)
            .OrderByDescending(x => x.ReceivedDate).AsNoTracking().ToListAsync(token);
        var nocs = await db.AchNotificationsOfChange.Include(x => x.Entry).Where(x => x.Entry.OriginatingBankId == bankId)
            .OrderByDescending(x => x.ReceivedDate).AsNoTracking().ToListAsync(token);
        return View(new AchExceptionIndexViewModel(bank, returns, nocs));
    }

    public async Task<IActionResult> Details(Guid id, CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var entry = await db.AchEntries.Include(x => x.OriginatingAccount).ThenInclude(x => x.Customer)
            .Include(x => x.Batch).ThenInclude(x => x!.File)
            .AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && (x.OriginatingBankId == bankId
                || x.ReceivingBankId == bankId && (x.Status == AchEntryStatus.SentToOperator && db.AchFlows.Any(f => f.EntryId == x.Id && f.Distributed != null)
                    || x.Status == AchEntryStatus.Settled || x.Status == AchEntryStatus.Posted
                    || x.Status == AchEntryStatus.Returned || x.Status == AchEntryStatus.NocReceived)), token);
        if (entry is null) return NotFound();
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == bankId, token);
        var returns = await db.AchReturns.Where(x => x.AchEntryId == id).OrderBy(x => x.ReceivedDate)
            .AsNoTracking().ToListAsync(token);
        var nocs = await db.AchNotificationsOfChange.Where(x => x.AchEntryId == id).OrderBy(x => x.ReceivedDate)
            .AsNoTracking().ToListAsync(token);
        var journal = await db.AchLedgerEntries.Where(x => x.AchEntryId == id && (x.BankId == bankId || x.BankId == null && entry.OriginatingBankId == bankId)).OrderBy(x => x.CreatedDate)
            .AsNoTracking().ToListAsync(token);
        var receiver = entry.ReceivingBankId != bankId ? null : await db.Accounts.Include(x => x.Customer)
            .AsNoTracking().FirstOrDefaultAsync(x => x.Customer.BankId == entry.ReceivingBankId
                && x.AccountNumber == entry.ReceivingAccountNumber, token);
        var balances = new List<AchBalanceViewModel>();
        if (entry.OriginatingBankId == bankId)
            balances.Add(new($"Originator · {entry.OriginatingAccount.Customer.Name}", entry.OriginatingAccount.Balance,
                entry.OriginatingAccount.HeldBalance, entry.OriginatingAccount.AvailableBalance));
        var flow = await db.AchFlows.AsNoTracking().SingleOrDefaultAsync(x => x.EntryId == id, token);
        var activity = await db.AchActivities.AsNoTracking().Where(x => x.BankId == bankId && x.EntryId == id)
            .OrderBy(x => x.At).ToListAsync(token);
        if (receiver is not null) balances.Add(new($"Receiver · {receiver.Customer.Name}", receiver.Balance,
            receiver.HeldBalance, receiver.AvailableBalance));
        var currentExposure = await db.AchEntries.Where(x => x.OriginatingBankId == bankId
                && x.Id != entry.Id && (x.Status == AchEntryStatus.Validated || x.Status == AchEntryStatus.Batched
                    || x.Status == AchEntryStatus.SentToOperator)
                && (x.TransactionCode == AchTransactionCode.CheckingCredit
                    || x.TransactionCode == AchTransactionCode.SavingsCredit))
            .SumAsync(x => x.Amount, token);
        var proposed = currentExposure + (AchRules.IsCredit(entry.TransactionCode)
            && entry.Status == AchEntryStatus.PendingApproval ? entry.Amount : 0m);
        var exposure = new AchExposureViewModel(currentExposure, proposed,
            bank.AchExposureLimit);
        return View(new AchDetailsViewModel(bank, entry, entry.Batch, entry.Batch?.File,
            returns, nocs, journal, BuildLifecycle(entry, returns, nocs, journal), balances,
            exposure, AchLearningPolicy.DecisionFor(entry), flow, activity));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = BankSecurity.PaymentApprover)]
    public async Task<IActionResult> DecideApproval(Guid id, bool approve, string? reason,
        CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var entry = await db.AchEntries.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id
            && x.OriginatingBankId == bankId, token);
        if (entry is null) return NotFound();
        if (entry.Status != AchEntryStatus.PendingApproval)
        {
            TempData["Error"] = "This ACH entry is no longer waiting for approval.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var approvedBy = User.Identity?.Name;
        if (!AchRules.IsIndependentApprover(entry.CreatedBy, approvedBy))
        {
            TempData["Error"] = "Switch to a different approver at this bank. The entry is still pending approval.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? "Approver declined the ACH entry." : reason.Trim();
        var decisionReason = approve ? null : normalizedReason[..Math.Min(500, normalizedReason.Length)];
        var approvedDate = DateTimeOffset.UtcNow;
        var nextStatus = approve ? AchEntryStatus.Entered : AchEntryStatus.Rejected;
        var strategy = db.Database.CreateExecutionStrategy();
        var applied = await strategy.ExecuteAsync(async () =>
        {
            await using var writeDb = await dbFactory.CreateDbContextAsync(token);
            await using var transaction = await writeDb.Database.BeginTransactionAsync(token);
            var updated = await writeDb.AchEntries.Where(x => x.Id == id
                    && x.OriginatingBankId == bankId && x.Status == AchEntryStatus.PendingApproval)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.ApprovedBy, approvedBy)
                    .SetProperty(x => x.ApprovedDate, approvedDate)
                    .SetProperty(x => x.ApprovalDecisionReason, decisionReason)
                    .SetProperty(x => x.Status, nextStatus), token);
            if (updated != 1)
            {
                // A retry after an ambiguous commit observes its own completed decision.
                return await writeDb.AchEntries.AsNoTracking().AnyAsync(x => x.Id == id
                    && x.OriginatingBankId == bankId && x.Status == nextStatus
                    && x.ApprovedBy == approvedBy && x.ApprovedDate == approvedDate, token);
            }
            if (approve) writeDb.OutboxMessages.Add(Outbox.Message(Queues.AchEntryCreated,
                new AchEntryCreated(entry.Id), bankId));
            await writeDb.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return true;
        });
        if (!applied)
        {
            TempData["Error"] = "Another approver already answered this ACH entry.";
            return RedirectToAction(nameof(Details), new { id });
        }
        TempData["Notice"] = approve
            ? "ACH entry approved and durably queued for ODFI validation. Approval did not move funds."
            : "ACH entry rejected before validation, batching, transport, or settlement; no funds moved.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet]
    public async Task<IActionResult> Explorer(Guid? id, CancellationToken token, Guid? batchId = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var model = await LoadNachaAsync(db, bankId, id, batchId, token);
        if (model is null) return NotFound();
        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> DownloadNacha(Guid? id, Guid? batchId, CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        if (id is null && batchId is null) return BadRequest("Choose a saved file or a draft batch.");
        var model = await LoadNachaAsync(db, bankId, id, batchId, token);
        if (model is null) return NotFound();
        var name = model.DraftBatchId is Guid draft
            ? $"NACHA-DRAFT-{draft:N}.ach" : $"NACHA-{model.FileId:N}.ach";
        Response.Headers.CacheControl = "no-store";
        return File(System.Text.Encoding.UTF8.GetBytes(model.Payload), "text/plain; charset=utf-8", name);
    }

    private static async Task<AchNachaSandboxViewModel?> LoadNachaAsync(BankingDbContext db, Guid bankId,
        Guid? id, Guid? batchId, CancellationToken token)
    {
        if (id is not null && batchId is not null) return null;
        if (batchId is Guid draftId)
        {
            var batch = await db.AchBatches.AsNoTracking().Include(x => x.Entries).Include(x => x.OriginatingBank)
                .SingleOrDefaultAsync(x => x.Id == draftId && x.OriginatingBankId == bankId, token);
            if (batch is null || batch.Entries.Count == 0) return null;
            // A saved file always wins once the cutoff has run: inspection must show the exact transmitted payload.
            if (batch.AchFileId is Guid saved) id = saved;
            else
            {
                var payload = new NachaDraftPreview(new NachaFileWriter()).Create(batch.OriginatingBank, batch, DateTimeOffset.UtcNow);
                return new AchNachaSandboxViewModel { DraftBatchId = batch.Id, Payload = payload,
                    FileStatus = "Draft — not submitted", EffectiveEntryDate = batch.EffectiveEntryDate,
                    Records = NachaRecordAnnotator.Annotate(payload) };
            }
        }
        var file = id is null
            ? await db.AchFiles.AsNoTracking().Where(x => x.OriginatingBankId == bankId)
                .OrderByDescending(x => x.CreatedDate).FirstOrDefaultAsync(token)
            : await db.AchFiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.OriginatingBankId == bankId, token);
        if (id is not null && file is null) return null;
        if (file is null && id is null)
        {
            var waiting = await db.AchBatches.AsNoTracking().Where(x => x.OriginatingBankId == bankId
                    && x.AchFileId == null && x.Entries.Any())
                .OrderByDescending(x => x.EffectiveEntryDate).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token);
            if (waiting is not null) return await LoadNachaAsync(db, bankId, null, waiting, token);
        }
        var savedPayload = file?.RawNachaPayload ?? "";
        return new AchNachaSandboxViewModel { FileId = file?.Id, Payload = savedPayload, FileStatus = file?.Status,
            Records = NachaRecordAnnotator.Annotate(savedPayload) };
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Explorer(AchNachaSandboxViewModel model, CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        if (model.FileId is not null)
        {
            var savedFile = await db.AchFiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == model.FileId
                && x.OriginatingBankId == bankId, token);
            if (savedFile is null) return NotFound();
            model.FileStatus = savedFile.Status;
        }
        if (model.DraftBatchId is Guid draftId)
        {
            var batch = await db.AchBatches.AsNoTracking().SingleOrDefaultAsync(x => x.Id == draftId && x.OriginatingBankId == bankId, token);
            if (batch is null) return NotFound();
            model.FileId = null;
            model.EffectiveEntryDate = batch.EffectiveEntryDate;
            model.FileStatus = "Edited draft copy — not submitted";
        }
        model.Result = parser.Validate(model.Payload);
        model.Records = NachaRecordAnnotator.Annotate(model.Payload);
        model.PredictionCorrect = string.Equals(model.Prediction, model.Result.IsValid ? "Accepted" : "Rejected",
            StringComparison.OrdinalIgnoreCase);
        return View(model);
    }

    public async Task<IActionResult> Windows(CancellationToken token)
    {
        var now = await simulation.UtcNowAsync(token);
        var windows = AchOperatingPolicy.For(now);
        var today = AchSchedule.Day(now);
        var time = TimeOnly.FromDateTime(AchSchedule.Local(now).DateTime);
        var next = AchBusinessCalendar.IsBankingDay(today) ? windows.FirstOrDefault(x => x.Cutoff > time) : null;
        var nextDate = next?.SettlementDate ?? AchBusinessCalendar.NextBankingDay(today);
        var action = next is null
            ? $"All teaching cutoffs have passed or today is not a banking day. Move the item to {nextDate:yyyy-MM-dd}."
            : $"Next eligible window: {next.Name} at {next.Cutoff} ET ({next.Cutoff - time:hh\\:mm} remaining). Expected settlement date: {next.SettlementDate:yyyy-MM-dd}.";
        return View(new AchWindowsViewModel(now, windows, action, nextDate));
    }

    [Authorize(Roles = BankSecurity.Operations)]
    public async Task<IActionResult> Operations(Guid? answeredId, string? decision, CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.AsNoTracking().SingleAsync(x => x.Id == bankId, token);
        var entries = await db.AchEntries.Where(x => x.OriginatingBankId == bankId
                && (x.Scenario != AchProcessingScenario.Standard || x.Status == AchEntryStatus.Returned
                    || x.Status == AchEntryStatus.NocReceived || x.Status == AchEntryStatus.Rejected))
            .OrderByDescending(x => x.CreatedDate).Take(30).AsNoTracking().ToListAsync(token);
        var cases = entries.Select(x =>
        {
            var expected = AchLearningPolicy.DecisionFor(x);
            var selected = answeredId == x.Id ? decision : null;
            return new AchOperationsCaseViewModel(x, CaseEvidence(x), expected, selected,
                selected is null ? null : string.Equals(selected, expected.Layer, StringComparison.Ordinal));
        }).ToList();
        return View(new AchOperationsViewModel(bank, cases));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = BankSecurity.Operations)]
    public async Task<IActionResult> Replay(Guid id, CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var exists = await db.AchEntries.AnyAsync(x => x.Id == id && x.OriginatingBankId == bankId, token);
        if (!exists) return NotFound();
        db.OutboxMessages.Add(Outbox.Message(Queues.AchEntryCreated, new AchEntryCreated(id), bankId));
        await db.SaveChangesAsync(token);
        TempData["Notice"] = "A duplicate ACH validation delivery was durably queued. The consumer must preserve the current state and must not create another batch, hold, settlement, or journal.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpGet, Authorize(Roles = BankSecurity.PaymentCreator)]
    public async Task<IActionResult> Eftps(CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        return View(await PopulateEftpsAsync(new CreateEftpsViewModel { SettlementDate = await FirstDate(db, token) }, bankId, db, token));
    }

    [HttpPost, ValidateAntiForgeryToken, Authorize(Roles = BankSecurity.PaymentCreator)]
    public async Task<IActionResult> Eftps(CreateEftpsViewModel model, CancellationToken token)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var account = await db.Accounts.Include(x => x.Customer)
            .SingleOrDefaultAsync(x => x.Id == model.OriginatingAccountId && x.Customer.BankId == bankId, token);
        if (account is null) ModelState.AddModelError(nameof(model.OriginatingAccountId), "Select an account owned by the active bank.");
        if (model.SettlementDate < await FirstDate(db, token))
            ModelState.AddModelError(nameof(model.SettlementDate), "The settlement date cannot be in the past.");
        else if (!AchBusinessCalendar.IsBankingDay(model.SettlementDate))
            ModelState.AddModelError(nameof(model.SettlementDate), "The settlement date must be a Federal Reserve banking day.");
        string? addenda = null;
        if (ModelState.IsValid)
        {
            try { addenda = EftpsTaxPaymentAddendaBuilder.Build(new EftpsTaxPayment {
                TaxpayerIdentificationNumber = model.TaxpayerIdentificationNumber,
                TaxTypeCode = model.TaxTypeCode, TaxPeriodEndDate = model.TaxPeriodEndDate, Amount = model.Amount }); }
            catch (ArgumentException ex) { ModelState.AddModelError(string.Empty, ex.Message); }
        }
        if (!ModelState.IsValid) return View(await PopulateEftpsAsync(model, bankId, db, token));
        var entryId = await CreateEntryAsync(db, account!, bankId, model.CompanyName, model.CompanyId, AchStandardEntryClass.Ccd,
            "US TREASURY EFTPS", "091036164", "234010000", AchTransactionCode.CheckingCredit,
            model.Amount, "TAXPAYMENT", model.SettlementDate, addenda, AchPaymentPurpose.TaxPaymentEftps,
            model.CaseType, token);
        return RedirectToAction(nameof(Details), new { id = entryId });
    }

    private static IReadOnlyList<AchLifecycleStepViewModel> BuildLifecycle(AchEntry entry,
        IReadOnlyList<AchReturn> returns, IReadOnlyList<AchNotificationOfChange> nocs,
        IReadOnlyList<AchLedgerEntry> journal)
    {
        var approved = entry.ApprovedDate is not null;
        var approvalRejected = entry.Status == AchEntryStatus.Rejected
            && !string.IsNullOrWhiteSpace(entry.ApprovalDecisionReason);
        var validated = !approvalRejected && entry.Status is not (AchEntryStatus.PendingApproval or AchEntryStatus.Entered);
        var batched = entry.AchBatchId is not null;
        var file = entry.Batch?.File;
        var operatorComplete = file?.Status is "Accepted" or "Rejected" or "Settled"
            || entry.Status is AchEntryStatus.Settled or AchEntryStatus.Posted or AchEntryStatus.Returned or AchEntryStatus.NocReceived;
        var settlement = entry.Status is AchEntryStatus.Settled or AchEntryStatus.Posted
            or AchEntryStatus.Returned or AchEntryStatus.NocReceived;
        var exceptionDate = returns.Select(x => (DateTimeOffset?)x.ReceivedDate)
            .Concat(nocs.Select(x => (DateTimeOffset?)x.ReceivedDate)).OrderBy(x => x).FirstOrDefault();
        return
        [
            new("Captured", "Maker", $"Created by {entry.CreatedBy ?? "legacy workflow"}.",
                "No money moves and no hold is placed.", entry.CreatedDate, true),
            new("Authorized", "Approver", approved
                    ? $"Decision by {entry.ApprovedBy}." : "Independent approval is still required.",
                "Approval authorizes processing but does not settle the entry.", entry.ApprovedDate, approved),
            new("ODFI validation", "ACH service", validated
                    ? $"Observed status: {entry.Status}." : "Waiting for validation after approval.",
                AchRules.IsCredit(entry.TransactionCode) ? "A valid credit places an originator hold." : "No originator credit hold is required for a debit.",
                entry.Batch?.Entries.FirstOrDefault(x => x.Id == entry.Id)?.CreatedDate, validated),
            new("Batched", "ACH service", batched
                    ? $"Grouped into batch {entry.Batch!.Id.ToString()[..8]} by company, SEC code, and effective date." : "No batch assignment yet.",
                "Batching groups instructions; it does not itself move value.", entry.Batch?.File?.CreatedDate, batched),
            new("File delivered", "ODFI / ACH operator", file is null
                    ? "No NACHA file yet." : $"File {file.Id.ToString()[..8]} status: {file.Status}.",
                "Transport delivery remains distinct from operator acceptance.", file?.CreatedDate, file is not null),
            new("Operator outcome", "ACH operator", operatorComplete
                    ? $"Entry status: {entry.Status}." : "No final operator evidence yet.",
                settlement ? "Settlement became eligible only after acceptance." : "No settlement evidence is present.",
                journal.FirstOrDefault()?.CreatedDate, operatorComplete),
            new("RDFI outcome", "RDFI", returns.Count > 0 ? $"Return {returns[0].ReturnCode} received."
                    : nocs.Count > 0 ? $"NOC {nocs[0].ChangeCode} received." : "No post-settlement exception observed.",
                returns.Count > 0 ? "The return reverses value." : nocs.Count > 0
                    ? "The NOC communicates corrected data and does not reverse value." : "No later value effect.",
                exceptionDate, returns.Count > 0 || nocs.Count > 0 || settlement),
            new("Accounting", "Posting service", journal.Count == 0 ? "No value journal present."
                    : $"{journal.Select(x => x.JournalId).Distinct().Count()} journal(s); debits {journal.Sum(x => x.Debit):C}, credits {journal.Sum(x => x.Credit):C}.",
                journal.Count > 0 && journal.Sum(x => x.Debit) == journal.Sum(x => x.Credit)
                    ? "Observed journal lines balance." : "No balanced posting has been observed yet.",
                journal.LastOrDefault()?.CreatedDate, journal.Count > 0)
        ];
    }

    private static string CaseEvidence(AchEntry entry) => entry.Status switch
    {
        AchEntryStatus.PendingApproval => "The instruction exists, but no hold, batch, file, or settlement is present.",
        AchEntryStatus.Rejected when entry.AchBatchId is not null => "A file was created, then processing stopped without settlement.",
        AchEntryStatus.Returned => $"The original entry has return code {entry.ReturnCode ?? "pending"} after operator processing.",
        AchEntryStatus.NocReceived => "The RDFI supplied corrected receiving information after processing.",
        _ => $"Current status is {entry.Status}; trace number is {entry.TraceNumber ?? "not assigned"}."
    };

    private async Task<Guid> CreateEntryAsync(BankingDbContext db, Account account, Guid bankId,
        string companyName, string companyId, AchStandardEntryClass sec, string receiverName,
        string routing, string receiverAccount, AchTransactionCode code, decimal amount,
        string description, DateOnly effectiveDate, string? addenda, AchPaymentPurpose purpose,
        AchLearningCaseType caseType, CancellationToken token)
    {
        var receivingBankId = await db.Banks.Where(x => x.RoutingNumber == routing).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token);
        var entry = new AchEntry { OriginatingBankId = bankId, ReceivingBankId = receivingBankId,
            OriginatingAccountId = account.Id, CompanyName = companyName.Trim(), CompanyId = companyId.Trim(),
            SecCode = sec, ReceiverName = receiverName.Trim(), ReceivingRoutingNumber = routing.Trim(),
            ReceivingAccountNumber = receiverAccount.Trim(), TransactionCode = code, Amount = amount,
            EntryDescription = description.Trim(), EffectiveEntryDate = effectiveDate, Addenda05 = addenda?.Trim(),
            Purpose = purpose, Status = AchEntryStatus.PendingApproval, CreatedBy = User.Identity!.Name };
        entry.Scenario = AchLearningPolicy.SelectScenario(caseType, entry.Id);
        db.AchEntries.Add(entry);
        await db.SaveChangesAsync(token);
        await LearningRunLinker.AttachAsync(HttpContext, db, bankId, "ACH", entry.Id, token);
        TempData["Notice"] = $"ACH entry {entry.Id.ToString()[..8]} created. A different payment approver must release it; the exercise outcome remains hidden until evidence appears.";
        return entry.Id;
    }

    private static AchEntry Candidate(CreateAchViewModel model, Account account, Guid bankId) => new()
    {
        OriginatingBankId = bankId, OriginatingAccountId = account.Id, CompanyName = model.CompanyName,
        CompanyId = model.CompanyId, SecCode = model.SecCode, ReceiverName = model.ReceiverName,
        ReceivingRoutingNumber = model.ReceivingRoutingNumber, ReceivingAccountNumber = model.ReceivingAccountNumber,
        TransactionCode = model.TransactionCode, Amount = model.Amount, EntryDescription = model.EntryDescription,
        EffectiveEntryDate = model.EffectiveEntryDate, Addenda05 = model.Addenda05, Purpose = model.Purpose
    };

    private static async Task<CreateAchViewModel> PopulateAsync(CreateAchViewModel model, Guid bankId,
        BankingDbContext db, CancellationToken token)
    {
        var data = await FormDataAsync(bankId, db, token);
        model.Accounts = AccountItems(data.Accounts);
        model.Choices = StandardChoices(data);
        return model;
    }

    private static async Task<CreateEftpsViewModel> PopulateEftpsAsync(CreateEftpsViewModel model, Guid bankId,
        BankingDbContext db, CancellationToken token)
    {
        var data = await FormDataAsync(bankId, db, token);
        model.Accounts = AccountItems(data.Accounts);
        model.Choices = EftpsChoices(data);
        return model;
    }

    private static async Task<DateOnly> FirstDate(BankingDbContext db, CancellationToken token)
    {
        var simulatedToday = DateOnly.FromDateTime((await AchProcessing.Clock(db, token)).UtcDateTime);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (simulatedToday > today) today = simulatedToday;
        return AchBusinessCalendar.IsBankingDay(today) ? today : AchBusinessCalendar.NextBankingDay(today);
    }

    private static async Task<AchFormData> FormDataAsync(Guid bankId, BankingDbContext db, CancellationToken token)
    {
        var country = await db.Banks.Where(x => x.Id == bankId).Select(x => x.CountryCode).SingleAsync(token);
        var accounts = await db.Accounts.Where(x => x.Customer.BankId == bankId)
            .OrderBy(x => x.Customer.Name).ThenBy(x => x.AccountNumber)
            .Select(x => new AchAccountChoice(x.Id, x.Customer.Name, x.AccountNumber, x.Balance - x.HeldBalance))
            .AsNoTracking().ToListAsync(token);
        var receivers = await db.AchEntries.Where(x => x.OriginatingBankId == bankId)
            .OrderByDescending(x => x.CreatedDate).Take(50)
            .Select(x => new AchReceiverChoice("Previously instructed participant", x.ReceiverName,
                x.ReceivingRoutingNumber, x.ReceivingAccountNumber))
            .AsNoTracking().ToListAsync(token);
        var history = await db.AchEntries.Where(x => x.OriginatingBankId == bankId)
            .OrderByDescending(x => x.CreatedDate).Take(50)
            .Select(x => new AchHistoryChoice(x.CompanyName, x.CompanyId, x.EntryDescription, x.Addenda05))
            .AsNoTracking().ToListAsync(token);
        var profiles = await db.AchCompanies.Where(x => x.BankId == bankId && x.Active)
            .Select(x => new AchHistoryChoice(x.Name,x.CompanyId,"PAYMENT",null)).ToListAsync(token);
        var participants = await db.Banks.Where(x => x.Id != bankId && x.CountryCode == country)
            .Select(x => new { x.Name, x.RoutingNumber }).ToListAsync(token);
        foreach (var b in participants)
            receivers.AddRange(LabBeneficiary.Published(b.RoutingNumber).Where(x => x.Account.Length <= 17)
                .Select(x => new AchReceiverChoice(b.Name,x.Name,b.RoutingNumber,x.Account)));
        return new(accounts, receivers.DistinctBy(x => (x.RoutingNumber,x.AccountNumber)).ToList(),
            profiles.Concat(history).ToList(),await FirstDate(db,token));
    }

    private static List<SelectListItem> AccountItems(IEnumerable<AchAccountChoice> accounts) => accounts
        .Select(x => new SelectListItem($"{x.CustomerName} · {x.AccountNumber} · available {x.AvailableBalance:C}", x.Id.ToString()))
        .ToList();

    private static Dictionary<string, AchFieldChoices> StandardChoices(AchFormData data)
    {
        var accountOptions = data.Accounts.Select(x => Option($"{x.CustomerName} · {x.AccountNumber}",
            $"{x.AvailableBalance:C} available", (nameof(CreateAchViewModel.OriginatingAccountId), x.Id.ToString()))).ToList();
        var receiverOptions = data.Receivers.Select(x => Option($"{x.CustomerName} · {x.BankName}",
            $"ABA {x.RoutingNumber} · account {x.AccountNumber}",
            (nameof(CreateAchViewModel.ReceiverName), x.CustomerName),
            (nameof(CreateAchViewModel.ReceivingRoutingNumber), x.RoutingNumber),
            (nameof(CreateAchViewModel.ReceivingAccountNumber), x.AccountNumber))).ToList();
        var companyOptions = data.History.Select(x => new { x.CompanyName, x.CompanyId }).Distinct()
            .Select(x => Option(x.CompanyName, $"Company ID {x.CompanyId}",
                (nameof(CreateAchViewModel.CompanyName), x.CompanyName),
                (nameof(CreateAchViewModel.CompanyId), x.CompanyId))).ToList();
        if (companyOptions.Count == 0)
            companyOptions.AddRange(data.Accounts.Select(x => Option(x.CustomerName, "Customer name from this bank",
                (nameof(CreateAchViewModel.CompanyName), x.CustomerName[..Math.Min(16, x.CustomerName.Length)]))));

        var entryProfiles = StandardEntryProfiles();
        return new()
        {
            [nameof(CreateAchViewModel.OriginatingAccountId)] = Choices("Funded accounts", "Only accounts owned by the active bank are allowed.", accountOptions),
            [nameof(CreateAchViewModel.CompanyName)] = Choices("Company profiles", "Choose a previous profile to fill both company fields, or enter up to 16 characters.", companyOptions),
            [nameof(CreateAchViewModel.CompanyId)] = Choices("Company IDs", "Previous ACH profiles are listed. A new ID may contain up to 10 characters.", companyOptions),
            [nameof(CreateAchViewModel.Purpose)] = Choices("Valid ACH entry profiles", "Selecting a profile fills purpose, SEC code, and transaction code together.", entryProfiles),
            [nameof(CreateAchViewModel.SecCode)] = Choices("Valid ACH entry profiles", "Selecting a profile fills purpose, SEC code, and transaction code together.", entryProfiles),
            [nameof(CreateAchViewModel.TransactionCode)] = Choices("Valid ACH entry profiles", "Selecting a profile fills purpose, SEC code, and transaction code together.", entryProfiles),
            [nameof(CreateAchViewModel.ReceiverName)] = Choices("Database receivers", "Selecting a receiver fills all three receiving fields.", receiverOptions),
            [nameof(CreateAchViewModel.ReceivingRoutingNumber)] = Choices("Database receivers", "Only valid ABA routing numbers are listed; selecting one fills the receiver.", receiverOptions),
            [nameof(CreateAchViewModel.ReceivingAccountNumber)] = Choices("Database receivers", "Selecting an account fills the receiver and routing number.", receiverOptions),
            [nameof(CreateAchViewModel.Amount)] = Choices("Available account balances", "Enter $0.01 through $999,999,999.99. Credits cannot exceed the selected account's available balance.",
                data.Accounts.Where(x => x.AvailableBalance > 0).Select(x => Option($"{Math.Min(100m, x.AvailableBalance):C} from {x.CustomerName}",
                    $"{x.AvailableBalance:C} available", (nameof(CreateAchViewModel.OriginatingAccountId), x.Id.ToString()),
                    (nameof(CreateAchViewModel.Amount), Math.Min(100m, x.AvailableBalance).ToString("0.00")))).ToList()),
            [nameof(CreateAchViewModel.EffectiveEntryDate)] = DateChoices(data.Date, nameof(CreateAchViewModel.EffectiveEntryDate), "Banking-day effective dates"),
            [nameof(CreateAchViewModel.EntryDescription)] = Choices("Entry descriptions", "Use 1 to 10 characters.",
                TextOptions(data.History.Select(x => x.EntryDescription).Concat(["PAYROLL", "VENDOR", "PAYMENT"]), nameof(CreateAchViewModel.EntryDescription))),
            [nameof(CreateAchViewModel.CaseType)] = EnumChoices<AchLearningCaseType>(nameof(CreateAchViewModel.CaseType), "Exercise modes", "Blind modes choose a deterministic hidden condition. Predict the operational outcome from the resulting evidence."),
            [nameof(CreateAchViewModel.Addenda05)] = Choices("Addenda values", "Optional free-form payment information, up to 80 characters.",
                TextOptions(data.History.Select(x => x.Addenda05).Where(x => !string.IsNullOrWhiteSpace(x))!, nameof(CreateAchViewModel.Addenda05)))
        };
    }

    private static Dictionary<string, AchFieldChoices> EftpsChoices(AchFormData data)
    {
        var accountOptions = data.Accounts.Select(x => Option($"{x.CustomerName} · {x.AccountNumber}",
            $"{x.AvailableBalance:C} available", (nameof(CreateEftpsViewModel.OriginatingAccountId), x.Id.ToString()))).ToList();
        var companyOptions = data.History.Select(x => new { x.CompanyName, x.CompanyId }).Distinct()
            .Select(x => Option(x.CompanyName, $"Company ID {x.CompanyId}",
                (nameof(CreateEftpsViewModel.CompanyName), x.CompanyName), (nameof(CreateEftpsViewModel.CompanyId), x.CompanyId))).ToList();
        if (companyOptions.Count == 0)
            companyOptions.AddRange(data.Accounts.Select(x => Option(x.CustomerName, "Customer name from this bank",
                (nameof(CreateEftpsViewModel.CompanyName), x.CustomerName[..Math.Min(16, x.CustomerName.Length)]))));
        var periodOptions = Enumerable.Range(0, 4).Select(offset => data.Date.AddMonths(-3 * offset))
            .Select(x => new DateOnly(x.Year, ((x.Month - 1) / 3 + 1) * 3, 1))
            .Select(x => x.AddMonths(1).AddDays(-1))
            .Select(x => Option(x.ToString("yyyy-MM-dd"), "Calendar quarter end",
                (nameof(CreateEftpsViewModel.TaxPeriodEndDate), x.ToString("yyMMdd")))).ToList();
        return new()
        {
            [nameof(CreateEftpsViewModel.OriginatingAccountId)] = Choices("Funded accounts", "Only accounts owned by the active bank are allowed.", accountOptions),
            [nameof(CreateEftpsViewModel.CompanyName)] = Choices("Company profiles", "Choose a previous profile to fill both company fields, or enter up to 16 characters.", companyOptions),
            [nameof(CreateEftpsViewModel.CompanyId)] = Choices("Company IDs", "Previous ACH profiles are listed. A new ID may contain up to 10 characters.", companyOptions),
            [nameof(CreateEftpsViewModel.TaxpayerIdentificationNumber)] = Choices("Taxpayer ID format", "Enter a simulated 9-digit EIN or SSN without punctuation.", [Option("123456789", "Simulated example", (nameof(CreateEftpsViewModel.TaxpayerIdentificationNumber), "123456789"))]),
            [nameof(CreateEftpsViewModel.TaxTypeCode)] = Choices("Common tax type codes", "Select a simulated EFTPS tax form code.",
                [Option("94105", "Form 941 employment tax", (nameof(CreateEftpsViewModel.TaxTypeCode), "94105")), Option("11206", "Form 1120 corporate income tax", (nameof(CreateEftpsViewModel.TaxTypeCode), "11206")), Option("10406", "Form 1040 estimated tax", (nameof(CreateEftpsViewModel.TaxTypeCode), "10406"))]),
            [nameof(CreateEftpsViewModel.TaxPeriodEndDate)] = Choices("Recent tax periods", "The submitted value uses YYMMDD format.", periodOptions),
            [nameof(CreateEftpsViewModel.Amount)] = Choices("Available account balances", "Enter $0.01 through $999,999,999.99 without exceeding the selected account's available balance.",
                data.Accounts.Where(x => x.AvailableBalance > 0).Select(x => Option($"{Math.Min(100m, x.AvailableBalance):C} from {x.CustomerName}",
                    $"{x.AvailableBalance:C} available", (nameof(CreateEftpsViewModel.OriginatingAccountId), x.Id.ToString()),
                    (nameof(CreateEftpsViewModel.Amount), Math.Min(100m, x.AvailableBalance).ToString("0.00")))).ToList()),
            [nameof(CreateEftpsViewModel.SettlementDate)] = DateChoices(data.Date, nameof(CreateEftpsViewModel.SettlementDate), "Banking-day settlement dates"),
            [nameof(CreateEftpsViewModel.CaseType)] = EnumChoices<AchLearningCaseType>(nameof(CreateEftpsViewModel.CaseType), "Exercise modes", "Blind modes choose a deterministic hidden condition. Predict the outcome from the resulting evidence.")
        };
    }

    private static AchFieldChoices DateChoices(DateOnly today, string field, string title)
    {
        var date = today.AddDays(-1);
        var options = new List<AchValueOption>();
        while (options.Count < 5)
        {
            date = AchBusinessCalendar.NextBankingDay(date);
            options.Add(Option(date.ToString("dddd, MMMM d"), date.ToString("yyyy-MM-dd"), (field, date.ToString("yyyy-MM-dd"))));
        }
        return Choices(title, "Only Federal Reserve banking days are accepted.", options);
    }

    private static AchFieldChoices EnumChoices<T>(string field, string title, string guidance) where T : struct, Enum =>
        Choices(title, guidance, Enum.GetValues<T>().Select(x => Option(x.ToString(), null,
            (field, Convert.ToInt32(x).ToString()))).ToList());

    private static List<AchValueOption> StandardEntryProfiles()
    {
        return AchEntryProfile.Standard().Select(profile =>
        {
            var credit = AchRules.IsCredit(profile.Code);
            var savings = profile.Code is AchTransactionCode.SavingsCredit or AchTransactionCode.SavingsDebit;
            return Option($"{profile.Purpose} · {profile.Sec.ToString().ToUpperInvariant()} · {(savings ? "savings" : "checking")} {(credit ? "credit" : "debit")}",
                credit ? "Sends funds to the receiver" : "Collects funds from the receiver",
                (nameof(CreateAchViewModel.Purpose), ((int)profile.Purpose).ToString()),
                (nameof(CreateAchViewModel.SecCode), ((int)profile.Sec).ToString()),
                (nameof(CreateAchViewModel.TransactionCode), ((int)profile.Code).ToString()));
        }).ToList();
    }

    private static List<AchValueOption> TextOptions(IEnumerable<string?> values, string field) => values
        .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
        .Take(10).Select(x => Option(x, null, (field, x))).ToList();

    private static AchFieldChoices Choices(string title, string guidance, IReadOnlyList<AchValueOption> options) =>
        new(title, guidance, options);

    private static AchValueOption Option(string label, string? detail, params (string Field, string Value)[] values) =>
        new(label, detail, values.ToDictionary(x => x.Field, x => x.Value));

    private sealed record AchFormData(IReadOnlyList<AchAccountChoice> Accounts,
        IReadOnlyList<AchReceiverChoice> Receivers, IReadOnlyList<AchHistoryChoice> History, DateOnly Date);
    private sealed record AchAccountChoice(Guid Id, string CustomerName, string AccountNumber, decimal AvailableBalance);
    private sealed record AchReceiverChoice(string BankName, string CustomerName, string RoutingNumber, string AccountNumber);
    private sealed record AchHistoryChoice(string CompanyName, string CompanyId, string EntryDescription, string? Addenda05);
}
