using Banking.Domain;
using Banking.Infrastructure;
using Banking.Web.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Banking.Web.Controllers;

[Authorize(Roles = BankSecurity.Operations)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TreasuryController(IDbContextFactory<BankingDbContext> factory,
    IOptions<FedFundsOptions> options) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var id = await ActiveBank.ResolveAsync(HttpContext, db, ct);
        var saved = HttpContext.Session.GetString($"treasury:{id:N}");
        var inputs = saved == null ? new TreasuryInputs { Rate = options.Value.ReferenceRate }
            : JsonSerializer.Deserialize<TreasuryInputs>(saved)!;
        return await Dashboard(db, id, inputs, ct);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Simulate([Bind(Prefix = "Inputs")] TreasuryInputs inputs, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var id = await ActiveBank.ResolveAsync(HttpContext, db, ct);
        if (decimal.Round(inputs.Target, 4) != inputs.Target || decimal.Round(inputs.Principal, 4) != inputs.Principal)
            ModelState.AddModelError("", "Use at most four decimal places for amounts.");
        if (!ModelState.IsValid)
            return await Dashboard(db, id, new TreasuryInputs { Rate = options.Value.ReferenceRate }, ct);
        HttpContext.Session.SetString($"treasury:{id:N}", JsonSerializer.Serialize(inputs));
        return RedirectToAction(nameof(Index));
    }

    private async Task<IActionResult> Dashboard(BankingDbContext db, Guid id, TreasuryInputs inputs, CancellationToken ct)
    {
        var s = await TreasuryReader.ReadAsync(db, id, ct);
        var forecast = TreasuryForecast.Project(s.Now, s.Cash, inputs.Target, s.Movements);
        var today = DateOnly.FromDateTime(s.Now.UtcDateTime);
        var holidays = options.Value.Holidays;
        var value = FedFundsPolicy.IsBusinessDay(today, holidays) ? today : FedFundsPolicy.NextBusinessDay(today, holidays);
        var maturity = FedFundsPolicy.NextBusinessDay(value, holidays);
        var mandate = await db.ReserveMandates.Where(m => m.BankId == id).OrderByDescending(m => m.CreatedUtc)
            .Select(m => m.EnforceWindow).FirstOrDefaultAsync(ct);
        var open = today == value && (!mandate || FedwireOperatingPolicy.IsTeachingWindow(s.Now,
            WireTransferType.FinancialInstitutionCreditTransfer));
        var change = !open ? 0 : inputs.Side == FedFundsQuoteSide.Borrow ? inputs.Principal : -inputs.Principal;
        var scenario = TreasuryForecast.Project(s.Now, s.Cash + change, inputs.Target,
            s.Movements.Where(m => !inputs.Stress || m.Delta < 0));
        decimal Cost(decimal amount) => amount == 0 ? 0 :
            FedFundsInterestCalculator.Calculate(amount, inputs.Rate, value, maturity);
        return View("Index", new TreasuryDashboard(inputs, s, forecast, scenario, value, maturity,
            Cost(inputs.Principal), Cost(forecast.Shortfall), open, scenario.Plan(s.Candidates, inputs.Priority).ToArray()));
    }
}
