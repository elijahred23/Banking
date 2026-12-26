using Banking.Domain;
using Banking.Infrastructure;
using Banking.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

[Authorize(Roles = BankSecurity.PaymentCreator)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PaymentAdvisorController(IDbContextFactory<BankingDbContext> factory,
    SimulationStateService simulation) : Controller
{
    [HttpGet]
    public Task<IActionResult> Index(CancellationToken token) => Show(new(), false, token);

    [HttpPost, ValidateAntiForgeryToken]
    public Task<IActionResult> Index(PaymentAdvisorModel model, CancellationToken token) => Show(model, true, token);

    private async Task<IActionResult> Show(PaymentAdvisorModel model, bool compare, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var id = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var sender = await db.Banks.AsNoTracking().SingleAsync(b => b.Id == id, token);
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Customer)
            .Where(a => a.Customer.BankId == id).OrderBy(a => a.Customer.Name).ToListAsync(token);
        var banks = await db.Banks.AsNoTracking().Where(b => b.Id != id && b.CountryCode == "US")
            .OrderBy(b => b.Name).ToListAsync(token);
        model.Accounts = accounts.Select(a => new SelectListItem(
            $"{a.Customer.Name} · {a.AccountNumber} · ${a.AvailableBalance:N2} available", a.Id.ToString())).ToList();
        model.Destinations = banks.Select(b => new SelectListItem($"{b.Name} · {b.RoutingNumber}", b.Id.ToString())).ToList();
        model.Now = (await simulation.GetAsync(token)).CurrentUtc;
        if (sender.CountryCode != "US" || banks.Count == 0 || accounts.Count == 0)
            ModelState.AddModelError("", "This comparison requires a US sending bank with an account and another US bank.");
        if (!compare) return View("Index", model);

        var account = accounts.Find(a => a.Id == model.AccountId);
        var receiver = banks.Find(b => b.Id == model.DestinationId);
        if (account is null || receiver is null) ModelState.AddModelError("", "Select a listed account and receiving bank.");
        if (decimal.Round(model.Amount, 2) != model.Amount) ModelState.AddModelError(nameof(model.Amount), "Use whole cents.");
        if (!ModelState.IsValid || account is null || receiver is null) return View("Index", model);

        var enforce = await db.ReserveMandates.Where(x => x.BankId == id)
            .OrderByDescending(x => x.CreatedUtc).Select(x => x.EnforceWindow).FirstOrDefaultAsync(token);
        var exposure = await db.AchEntries.Where(x => x.OriginatingBankId == id
                && (x.TransactionCode == AchTransactionCode.CheckingCredit || x.TransactionCode == AchTransactionCode.SavingsCredit)
                && (x.Status == AchEntryStatus.Validated || x.Status == AchEntryStatus.Batched || x.Status == AchEntryStatus.SentToOperator))
            .SumAsync(x => (decimal?)x.Amount, token) ?? 0;
        List<AchCompany>? companies = null;
        if (await db.AchDeskSettings.AnyAsync(x => x.BankId == id && x.Managed, token))
        {
            var profiles = await db.AchCompanies.AsNoTracking()
                .Where(c => c.BankId == id && c.AccountId == account.Id).ToListAsync(token);
            companies = profiles.Where(c => c.Originator == "" ||
                string.Equals(c.Originator, User.Identity?.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        model.Advice = PaymentAdvisor.Compare(sender, receiver, account, model.Amount, model.Now,
            model.Minutes is int minutes ? model.Now.AddMinutes(minutes) : null, model.Preference, exposure, enforce, companies);
        return View("Index", model);
    }
}
