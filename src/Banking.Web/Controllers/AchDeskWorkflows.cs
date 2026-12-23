using System.Security.Cryptography;
using System.Text;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

public sealed partial class AchDeskController
{
    [HttpPost, Authorize(Roles = BankSecurity.PaymentCreator)]
    [RequestSizeLimit(500000)]
    public async Task<IActionResult> Upload(Guid accountId, IFormFile file, CancellationToken token)
    {
        if (file == null || file.Length is 0 or > 250000) return BadRequest("Choose a file up to 250 KB.");
        using var reader = new StreamReader(file.OpenReadStream());
        var text = await reader.ReadToEndAsync(token);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n").TrimEnd('\n'))));
        return await Change(async (db, bank, now) =>
        {
            Require(await db.Accounts.AnyAsync(x => x.Customer.BankId == bank && x.Id == accountId
                && x.Status == AccountStatus.Open, token), "Select your bank's open account.");
            Require(!await db.AchUploads.AnyAsync(x => x.BankId == bank && x.Reference == key, token), "Duplicate upload. Original retained.");
            var upload = new AchUpload { BankId = bank, AccountId = accountId, At = now, Actor = Actor, Original = text, Reference = key };
            db.AchUploads.Add(upload);
            var routing = await db.Banks.Where(x => x.Id == bank).Select(x => x.RoutingNumber).SingleAsync(token);
            try
            {
                var rows = AchImport.Read(text, routing, DateOnly.FromDateTime(now.UtcDateTime));
                var banks = await db.Banks.Select(x => new { x.RoutingNumber, x.Id }).ToDictionaryAsync(x => x.RoutingNumber, x => x.Id, token);
                Require(rows.All(x => banks.ContainsKey(x.ReceivingRoutingNumber)), "Unknown receiving bank. Correct the file and resubmit.");
                foreach (var e in rows)
                {
                    e.OriginatingBankId = bank; e.OriginatingAccountId = accountId; e.CreatedBy = Actor;
                    e.ReceivingBankId = banks[e.ReceivingRoutingNumber]; e.Status = AchEntryStatus.PendingApproval;
                    db.AchEntries.Add(e);
                    db.AchLinks.Add(new() { BankId = bank, EntryId = e.Id, UploadId = upload.Id, Kind = "Import" });
                }
                upload.Result = $"{rows.Count} drafts created for independent approval.";
            }
            catch (FormatException ex) { upload.Result = "Rejected. " + ex.Message[..Math.Min(470, ex.Message.Length)]; }
            AchProcessing.Log(db, bank, null, "Upload", upload.Result, now, Actor);
            return upload.Result;
        }, token);
    }

    [HttpGet, Authorize(Roles = BankSecurity.PaymentCreator)]
    public async Task<IActionResult> Original(Guid id, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var row = await db.AchUploads.SingleOrDefaultAsync(x => x.Id == id && x.BankId == bank, token);
        return row == null ? NotFound() : File(Encoding.UTF8.GetBytes(row.Original), "text/plain", $"upload-{id:N}.txt");
    }

    [HttpPost, Authorize(Roles = BankSecurity.PaymentCreator)]
    public Task<IActionResult> Template(Guid id, string label, int everyDays, DateOnly nextDate, CancellationToken token) =>
        Change(async (db, bank, now) =>
        {
            Require(label.Length <= 80 && everyDays is >= 0 and <= 365 && nextDate >= DateOnly.FromDateTime(now.UtcDateTime)
                && nextDate.Year <= 2099, "Check label, date and interval.");
            Require(await db.AchEntries.AnyAsync(x => x.OriginatingBankId == bank && x.Id == id
                && x.Purpose != AchPaymentPurpose.TaxPaymentEftps && x.Amount > 0, token), "Invalid template source.");
            if (!AchBusinessCalendar.IsBankingDay(nextDate)) nextDate = AchBusinessCalendar.NextBankingDay(nextDate);
            db.AchPlans.Add(new() { BankId = bank, EntryId = id, Actor = Actor, Active = true, Label = label, EveryDays = everyDays, NextDate = nextDate });
            return "Recipient template saved. Scheduled runs require approval.";
        }, token);

    [HttpPost, Authorize(Roles = BankSecurity.PaymentCreator)]
    public Task<IActionResult> StopPlan(Guid id, CancellationToken token) => Change(async (db, bank, now) =>
    {
        var plan = await db.AchPlans.SingleOrDefaultAsync(x => x.BankId == bank && x.Id == id, token)
            ?? throw new FormatException("Template not found.");
        plan.Active = false;
        AchProcessing.Log(db, bank, plan.EntryId, "Stopped", plan.Label, now, Actor);
        return "Future runs stopped.";
    }, token);

    [HttpPost, Authorize(Roles = BankSecurity.PaymentCreator)]
    public Task<IActionResult> Draft(Guid id, string kind, string? reason, decimal? amount, string? routing, string? account,
        CancellationToken token) => Change(async (db, bank, now) =>
    {
        var e = await db.AchEntries.SingleOrDefaultAsync(x => x.Id == id && x.OriginatingBankId == bank, token)
            ?? throw new FormatException("Source not found.");
        Require(e.Purpose != AchPaymentPurpose.TaxPaymentEftps && e.Amount > 0, "Use an ordinary payment as the source.");
        var f = await db.AchFlows.SingleOrDefaultAsync(x => x.EntryId == id, token);
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var date = AchBusinessCalendar.IsBankingDay(day) ? day : AchBusinessCalendar.NextBankingDay(day);
        if (kind == "Reversal")
        {
            Require(reason is "Duplicate" or "Wrong amount" or "Wrong receiver" && f?.Stage == "Posted"
                && f.Settled.HasValue && e.SecCode is AchStandardEntryClass.Ppd or AchStandardEntryClass.Ccd or AchStandardEntryClass.Ctx
                && date <= AchOperatingPolicy.ReturnDeadline(AchSchedule.Day(f.Settled.Value), 5),
                "Select a qualifying error on a posted PPD, CCD or CTX item within five banking days.");
        }
        else if (kind == "Retry")
        {
            Require(e.ReturnCode is "R01" or "R09" && AchRules.IsDebit(e.TransactionCode) && f?.Stage == "Returned",
                "This lab retries returned insufficient or uncollected funds debits only.");
            var parent = await db.AchLinks.SingleOrDefaultAsync(x => x.BankId == bank && x.EntryId == id && x.Kind == "Retry", token);
            if (parent != null) Require(!await db.AchLinks.AnyAsync(x => x.BankId == bank && x.EntryId == parent.SourceId
                && x.Kind == "Retry", token), "Two retry attempts already initiated.");
        }
        else if (kind == "Repair") Require(e.Status == AchEntryStatus.Rejected, "Only rejected entries may be repaired.");
        else if (kind == "Micro") Require(amount is > 0 and < 1 && decimal.Round(amount.Value, 2) == amount, "Enter one to 99 cents.");
        else Require(kind is "Template" or "Prenote", "Select a valid action.");
        if (kind is "Reversal" or "Retry" or "Repair")
            Require(!await db.AchLinks.AnyAsync(x => x.BankId == bank && x.SourceId == id && x.Kind == kind, token),
                "A linked draft already exists.");
        var draft = AchDrafts.Copy(db, e, date, Actor, kind, kind is "Template" or "Micro" ? amount : null);
        if (kind == "Repair")
        {
            draft.ReceivingRoutingNumber = routing?.Trim() ?? e.ReceivingRoutingNumber;
            draft.ReceivingAccountNumber = account?.Trim() ?? e.ReceivingAccountNumber;
            draft.ReceivingBankId = await db.Banks.Where(x => x.RoutingNumber == draft.ReceivingRoutingNumber)
                .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(token);
            Require(draft.ReceivingBankId != null, "Unknown routing number.");
        }
        var error = AchRules.Validate(draft, date).FirstOrDefault();
        if (error != null) throw new FormatException(error.Message);
        AchProcessing.Log(db, bank, draft.Id, kind, $"Source {id} · {reason}", now, Actor);
        return $"{kind} draft created. See ACH entries for independent approval.";
    }, token);

    [HttpPost, Authorize(Roles = Reviewers)]
    public Task<IActionResult> Review(Guid id, string decision, string note, CancellationToken token) => Change(async (db, bank, now) =>
    {
        var row = await (from f in db.AchFlows
                         join e in db.AchEntries.Include(x => x.Batch) on f.EntryId equals e.Id
                         where e.Id == id && (e.OriginatingBankId == bank || e.ReceivingBankId == bank && f.Distributed != null)
                         select new { f, e }).SingleOrDefaultAsync(token) ?? throw new FormatException("Entry not available.");
        var (flow, entry) = (row.f, row.e);
        var origin = entry.OriginatingBankId == bank;
        Require(note.Length <= 240, "Limit the evidence to 240 characters.");
        if (flow.Stage == "Risk review" && origin)
        {
            Require(User.IsInRole(BankSecurity.ComplianceOfficer) && decision is "Release" or "Reject", "Compliance review required.");
            if (decision == "Release")
            {
                flow.Stage = "Reviewed"; flow.RiskCleared = true;
                db.OutboxMessages.Add(Outbox.Message(Queues.AchEntryCreated, new AchEntryCreated(id), bank));
            }
            else { flow.Stage = "Rejected"; entry.Status = AchEntryStatus.Rejected; }
        }
        else
        {
            Require(User.IsInRole(BankSecurity.Operations), "Operations role required.");
            if (flow.Stage == "Positive pay" && entry.ReceivingBankId == bank)
            {
                Require(decision is "Allow" or "Decline", "Choose a debit decision.");
                if (decision == "Allow") { flow.Stage = "Awaiting RDFI"; flow.ReleasedBy = Actor; }
                else AchReceivingService.RequestReturn(db, entry, flow, "R08");
            }
            else if (flow.Stage == "Posted" && entry.ReceivingBankId == bank)
            {
                Require(AchExceptions.Eligible(entry, decision) && flow.Settled.HasValue &&
                    AchSchedule.Day(now) <= AchExceptions.Deadline(AchSchedule.Day(flow.Settled.Value), decision),
                    "The return code or deadline is ineligible.");
                Require(!AchExceptions.WrittenStatement(decision) || note.StartsWith("WSUD ", StringComparison.OrdinalIgnoreCase)
                    && note.Length > 6, "Enter WSUD followed by a simulated written statement reference.");
                flow.ReturnCode = decision; flow.Stage = "Return review"; flow.ReleasedBy = Actor;
            }
            else if (flow.Stage == "Returned" && origin && decision == "Dishonor" && flow.Returned.HasValue
                && AchSchedule.Day(now) <= AchOperatingPolicy.ReturnDeadline(AchSchedule.Day(flow.Returned.Value), 5))
                flow.Stage = "Dishonored";
            else if (flow.Stage == "Dishonored" && entry.ReceivingBankId == bank && decision == "Contest")
            {
                var at = await db.AchActivities.Where(x => x.EntryId == id && x.BankId == bank && x.Kind == "Dishonor")
                    .Select(x => x.At).SingleAsync(token);
                Require(AchSchedule.Day(now) <= AchOperatingPolicy.ReturnDeadline(AchSchedule.Day(at), 2), "Contest deadline passed.");
                flow.Stage = "Contested";
            }
            else throw new FormatException("Decision outside this bank's eligible workflow.");
            if (decision is "Dishonor" or "Contest")
                AchProcessing.Log(db, origin ? entry.ReceivingBankId!.Value : entry.OriginatingBankId, id, decision, note, now, "Counterparty");
        }
        AchProcessing.Log(db, bank, id, decision, note, now, Actor);
        return "Review recorded.";
    }, token, id);

    [HttpPost, Authorize(Roles = BankSecurity.PaymentApprover)]
    public Task<IActionResult> ReturnDecision(Guid id, bool approve, CancellationToken token) => Change(async (db, bank, now) =>
    {
        var e = await db.AchEntries.Include(x => x.Batch).SingleOrDefaultAsync(x => x.Id == id && x.ReceivingBankId == bank, token)
            ?? throw new FormatException("Unknown incoming entry.");
        var f = await db.AchFlows.SingleOrDefaultAsync(x => x.EntryId == id, token) ?? throw new FormatException("No return pending.");
        Require(f.Stage == "Return review" && (f.ReleasedBy != Actor || User.HasAllPermissions()), "A separate approver is required.");
        if (approve)
        {
            Require(AchSchedule.Day(now) <= AchExceptions.Deadline(AchSchedule.Day(f.Settled!.Value), f.ReturnCode), "Deadline passed.");
            AchReceivingService.RequestReturn(db, e, f, f.ReturnCode);
        }
        else { f.Stage = "Posted"; f.ReturnCode = ""; }
        AchProcessing.Log(db, bank, id, "Return decision", approve ? "Approved" : "Declined", now, Actor);
        return "Return decision recorded.";
    }, token, id);
}
