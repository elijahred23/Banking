using Banking.Domain;
using Banking.Infrastructure;
using Banking.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

[Authorize(Roles = BankSecurity.Operations)]
public sealed class ReserveController(IDbContextFactory<BankingDbContext> factory) : Controller
{
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Configure(decimal? limit, bool enforceWindow, CancellationToken token)
    {
        if (!ModelState.IsValid || limit is null) return BadRequest("Enter a valid daylight limit.");
        await using var probe = await factory.CreateDbContextAsync(token);
        var bankId = await ActiveBank.ResolveAsync(HttpContext, probe, token);
        var saved = await probe.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(token);
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            var bank = await db.Banks.SingleAsync(x => x.Id == bankId, token);
            var position = new ReservePosition(bank.MasterAccountBalance, bank.FedwireCreditLimit, 0);
            if (!position.CanSetLimit(limit.Value)) return false;
            db.ReserveMandates.Add(new ReserveMandate
            {
                BankId = bankId, PreviousLimit = position.Limit, CreditLimit = limit.Value,
                Actor = User.Identity?.Name ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "Operations",
                EnforceWindow = enforceWindow
            });
            bank.FedwireCreditLimit = limit.Value;
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return true;
        });
        TempData["ReserveNotice"] = saved ? "Simulation settings saved." :
            "Limit must cover outstanding credit and have at most four decimal places.";
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Index(DateOnly? day, string? search, CancellationToken token)
    {
        var date = day ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (!ModelState.IsValid || date == DateOnly.MaxValue) return BadRequest("Invalid statement date.");
        var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = start.AddDays(1);
        await using var db = await factory.CreateDbContextAsync(token);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var id = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var bank = await db.Banks.SingleAsync(x => x.Id == id, token);
        var clock = await db.SimulationStates.Where(x => x.Name == "default").Select(x => x.CurrentUtc).SingleAsync(token);
        var changes = await db.ReserveMandates.Where(x => x.BankId == id)
            .OrderByDescending(x => x.CreatedUtc).Take(10).ToListAsync(token);
        // Only public routing fields leave the participant directory.
        var directory = await db.Banks.Where(x => x.CountryCode == "US" && x.FedParticipantId.Trim() != "")
            .OrderBy(x => x.Name).Select(x => new ReserveParticipant(x.Id, x.Name, x.RoutingNumber, x.FedParticipantId))
            .ToListAsync(token);
        var wires = db.WireTransfers.Where(x => x.BankId == id && x.Rail == PaymentRail.Fedwire);
        var demand = await wires.Where(x => x.Direction == WireDirection.Outgoing &&
            (x.Status == WireStatus.Created || x.Status == WireStatus.Validated || x.Status == WireStatus.ReadyForFed
                || x.Status == WireStatus.SentToFed || x.Status == WireStatus.PendingAtFed)
            && !db.FedSettlements.Any(s => s.CorrelationId == x.CorrelationId)).SumAsync(x => x.Amount, token);
        var journals = db.ReserveJournals.Where(x => x.DebitBankId == id || x.CreditBankId == id);
        var ledger = journals.Select(x => new
        {
            x.Id, x.PostedUtc, x.PaymentKey, x.Rail, x.Movement,
            Other = x.DebitBankId == id ? x.CreditBankId : x.DebitBankId,
            Delta = x.DebitBankId == id ? -x.Amount : x.Amount,
            Closing = x.DebitBankId == id ? x.DebitClosing : x.CreditClosing
        });
        var treasury = db.BalanceReceipts.Where(x => x.BankId == id && x.AccountCode == $"BANK:{id:N}"
            && x.Rail == PaymentRail.Ach && (x.Movement == "EFTPS" || x.Movement == "EFTPS return"))
            .Select(x => new
            {
                x.Id, PostedUtc = x.CreatedDate, x.PaymentKey, x.Rail, x.Movement,
                Other = Guid.Empty, x.Delta, Closing = x.After
            });
        ledger = ledger.Concat(treasury);
        var latest = await ledger.OrderByDescending(x => x.PostedUtc).Select(x => (decimal?)x.Closing).FirstOrDefaultAsync(token);
        var prior = await ledger.Where(x => x.PostedUtc < start).OrderByDescending(x => x.PostedUtc)
            .Select(x => (decimal?)x.Closing).FirstOrDefaultAsync(token);
        var rows = await ledger.Where(x => x.PostedUtc >= start && x.PostedUtc < end)
            .OrderBy(x => x.PostedUtc).Select(x => new
            {
                Item = x,
                Receipt = db.BalanceReceipts.Any(r => r.BankId == id && r.AccountCode == $"BANK:{id:N}"
                    && r.PaymentKey == x.PaymentKey && r.Rail == x.Rail && r.Movement == x.Movement
                    && r.Before == x.Closing - x.Delta && r.After == x.Closing && r.Delta == x.Delta),
                Accepted = db.FedSettlements.Any(s => s.CorrelationId == x.PaymentKey && s.StatusCode == "ACSC"),
                Booked = db.LedgerEntries.Any(l => l.WireTransfer.BankId == id && l.WireTransfer.Rail == PaymentRail.Fedwire
                    && l.WireTransfer.CorrelationId == x.PaymentKey && l.AccountCode == $"FEDMASTER:{id:N}"
                    && l.Debit - l.Credit == x.Delta)
            }).ToListAsync(token);
        var lines = new List<ReserveLine>();
        var opening = prior ?? (rows.Count > 0 ? rows[0].Item.Closing - rows[0].Item.Delta : (decimal?)null);
        // A current-day account with no history yet still has its opening cash.
        if (latest is null && date == DateOnly.FromDateTime(DateTime.UtcNow))
            opening = bank.MasterAccountBalance;
        var running = opening;
        foreach (var row in rows)
        {
            var x = row.Item;
            var result = running + x.Delta != x.Closing ? "Balance gap" : !row.Receipt ? "Receipt mismatch"
                : x.Rail != PaymentRail.Fedwire ? "Receipt matched"
                : !row.Accepted ? "Missing ACSC" : !row.Booked ? "Check bank posting" : "Matched";
            lines.Add(new(x.Id, x.PostedUtc, x.PaymentKey, x.Rail, x.Movement, x.Other, x.Delta, x.Closing, result));
            running = x.Closing;
        }
        var inquiry = from w in wires
                      join s in db.FedSettlements on w.CorrelationId equals s.CorrelationId into decisions
                      from s in decisions.DefaultIfEmpty()
                      select new { w, s };
        if (!string.IsNullOrWhiteSpace(search))
        {
            search = search.Trim();
            var key = Guid.TryParse(search, out var parsed) ? parsed : Guid.Empty;
            inquiry = inquiry.Where(x => x.w.CorrelationId == key || x.s.Imad == search || x.s.Omad == search);
        }
        var recent = await inquiry.OrderByDescending(x => x.w.CreatedDate).Take(100)
            .Select(x => new ReserveInquiry(x.w.Id, x.w.CorrelationId, x.w.Direction, x.w.Amount, x.w.Status,
                x.s.StatusCode ?? "—", x.s.Imad ?? "—", x.s.Omad ?? "—",
                journals.Any(j => j.PaymentKey == x.w.CorrelationId && j.Rail == PaymentRail.Fedwire
                    && j.Movement == "Settlement" && j.Amount == x.w.Amount
                    && j.DebitBankId == x.w.SenderBankId && j.CreditBankId == x.w.ReceiverBankId)))
            .ToListAsync(token);
        return View(new ReserveDashboard(bank.Name, date, clock, new(bank.MasterAccountBalance, bank.FedwireCreditLimit, demand),
            changes, directory, lines, recent, opening, running, latest, search));
    }
}
