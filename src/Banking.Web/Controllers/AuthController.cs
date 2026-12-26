using System.Security.Claims;
using Banking.Infrastructure;
using Banking.Web.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

public sealed class AuthController(IConfiguration configuration,
    IDbContextFactory<BankingDbContext> dbFactory) : Controller
{
    [AllowAnonymous, HttpGet]
    public async Task<IActionResult> Login(string? returnUrl = null, CancellationToken token = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(token);
        return View(await PopulateAsync(new LoginViewModel { ReturnUrl = returnUrl }, db, token));
    }

    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(LoginViewModel model, string password,
        CancellationToken token)
    {
        var expectedPassword = configuration["LabUser:Password"] ?? "fedwire-lab";
        var roleKey = model.Role?.Trim().ToLowerInvariant() ?? "";
        var roles = BankSecurity.ResolveRoles(roleKey);
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bank = await db.Banks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == model.BankId, token);
        if (roles is null || bank is null
            || !string.Equals(password, expectedPassword, StringComparison.Ordinal))
        {
            ModelState.AddModelError("", "Invalid lab credentials.");
            return View(await PopulateAsync(model, db, token));
        }
        var principal = CreatePrincipal(roleKey, roles, bank.Id, bank.Name, bank.RoutingNumber);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        return LocalRedirect(Url.IsLocalUrl(model.ReturnUrl) ? model.ReturnUrl! : roleKey == "network" ? "/Network" : "/");
    }

    [Authorize, HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Switch(Guid bankId, string? role, string? returnUrl = null,
        CancellationToken token = default, Guid? sourceBankId = null, string? section = null)
    {
        var roleKey = role?.Trim().ToLowerInvariant() ?? "";
        var roles = BankSecurity.ResolveRoles(roleKey);
        await using var db = await dbFactory.CreateDbContextAsync(token);
        var bank = await db.Banks.AsNoTracking().SingleOrDefaultAsync(x => x.Id == bankId, token);
        if (roles is null || bank is null)
        {
            TempData["Error"] = "The selected lab bank or user is no longer available.";
            return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl! : "/");
        }

        var principal = CreatePrincipal(roleKey, roles, bank.Id, bank.Name, bank.RoutingNumber);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        TempData["Notice"] = $"Switched to {RoleLabel(roleKey)} at {bank.Name}.";
        return SwitchDestination(User.BankId(), sourceBankId, bank.Id, section, roleKey, returnUrl);
    }

    internal IActionResult SwitchDestination(Guid currentBankId, Guid? sourceBankId, Guid targetBankId,
        string? section, string roleKey, string? returnUrl)
    {
        // The cookie may have changed in another tab since the form was rendered.
        if (targetBankId != currentBankId || sourceBankId != targetBankId)
            return RedirectToAction("Index", BankSwitchSection(section, roleKey));

        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl! : "/");
    }

    private static string BankSwitchSection(string? section, string roleKey) => section switch
    {
        "Wires" or "Ach" or "Check" or "Statements" or "Correspondent" or "FedFunds"
            or "Learning" or "StudioCampaigns" => section,
        "AchDesk" when roleKey != "network" => section,
        "Network" when roleKey is "network" or "all" => section,
        "Reports" or "Operations" or "PaymentDesk" or "Reserve" or "Simulator" or "AchSimulator"
            when roleKey is "operations" or "all" => section,
        _ => roleKey == "network" ? "Network" : "Home"
    };

    [Authorize, HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync();
        return RedirectToAction(nameof(Login));
    }

    [Authorize, HttpGet("/auth/access-denied")]
    public IActionResult AccessDenied(string? returnUrl = null)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        ViewData["ReturnUrl"] = returnUrl;
        return View();
    }

    private static async Task<LoginViewModel> PopulateAsync(LoginViewModel model,
        BankingDbContext db, CancellationToken token)
    {
        var banks = await db.Banks.AsNoTracking().OrderBy(x => x.Name).ToListAsync(token);
        if (model.BankId == Guid.Empty)
            model.BankId = banks.FirstOrDefault(x => x.RoutingNumber == "101000019")?.Id
                ?? banks.First().Id;
        model.Banks = banks.Select(x => new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem(
            $"{x.Name} · {x.RoutingNumber}", x.Id.ToString())).ToList();
        return model;
    }

    private static string RoleLabel(string roleKey) => roleKey switch
    {
        "all" => "All permissions",
        "maker" => "Maker",
        "approver" => "Approver",
        "compliance" => "Compliance",
        "operations" => "Operations",
        "network" => "Network operator",
        _ => roleKey
    };

    private static ClaimsPrincipal CreatePrincipal(string roleKey, IEnumerable<string> roles,
        Guid bankId, string bankName, string routingNumber)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, $"{roleKey}@{routingNumber}"),
            new(BankSecurity.BankIdClaim, bankId.ToString()),
            new("bank_name", bankName)
        };
        if (roleKey == "all")
            claims.Add(new Claim(BankSecurity.AllPermissionsClaim, "true"));
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims,
            CookieAuthenticationDefaults.AuthenticationScheme));
    }
}
