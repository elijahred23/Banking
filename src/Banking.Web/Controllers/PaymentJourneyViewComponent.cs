using Banking.Infrastructure;
using Banking.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

public sealed class PaymentJourneyViewComponent(IDbContextFactory<BankingDbContext> factory) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync(PaymentJourney journey)
    {
        var token = HttpContext.RequestAborted;
        await using var db = await factory.CreateDbContextAsync(token);
        var id = await ActiveBank.ResolveAsync(HttpContext, db, token);
        if (id != journey.Bank.Id) return Content("");
        journey.Receipts = await db.BalanceReceipts.AsNoTracking()
            .Where(r => r.BankId == id && r.PaymentKey == journey.Key && r.Rail == journey.Rail)
            .OrderBy(r => r.CreatedDate).ToListAsync(token);
        return View(journey);
    }
}
