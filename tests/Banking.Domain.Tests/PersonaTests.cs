using System.Reflection;
using System.Security.Claims;
using Banking.Web;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Banking.Domain.Tests;

public class PersonaTests
{
    [Fact]
    public void All_permissions_includes_every_role_required_by_web_endpoints()
    {
        var roles = BankSecurity.ResolveRoles("all")!;
        var required = typeof(BankSecurity).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<AuthorizeAttribute>()
                .Concat(type.GetMethods().SelectMany(method => method.GetCustomAttributes<AuthorizeAttribute>())))
            .SelectMany(attribute => attribute.Roles?.Split(',') ?? [])
            .Select(role => role.Trim()).Distinct().ToArray();
        Assert.Contains(BankSecurity.NetworkOperator, required);
        Assert.All(required, role => Assert.Contains(role, roles));
        Assert.Null(BankSecurity.ResolveRoles("unknown"));
    }

    [Theory]
    [InlineData("maker", BankSecurity.PaymentCreator)]
    [InlineData("approver", BankSecurity.PaymentApprover)]
    [InlineData("operations", BankSecurity.Operations)]
    [InlineData("compliance", BankSecurity.ComplianceOfficer)]
    [InlineData("network", BankSecurity.NetworkOperator)]
    public void Single_personas_keep_only_their_role(string persona, string role)
    {
        Assert.Equal(role, Assert.Single(BankSecurity.ResolveRoles(persona)!));
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
        Assert.False(BankSecurity.RefreshAllPermissions(user));
        Assert.False(user.HasAllPermissions());
    }

    [Fact]
    public void Existing_all_permissions_ticket_is_upgraded_once_and_preserves_bank()
    {
        var bank = Guid.NewGuid();
        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim(BankSecurity.BankIdClaim, bank.ToString()));
        foreach (var role in BankSecurity.ResolveRoles("all")!.Except([BankSecurity.NetworkOperator]))
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        var user = new ClaimsPrincipal(identity);
        Assert.False(BankSecurity.RefreshAllPermissions(user));
        identity.AddClaim(new Claim(BankSecurity.AllPermissionsClaim, "true"));
        Assert.True(BankSecurity.RefreshAllPermissions(user));
        Assert.True(user.HasAllPermissions());
        Assert.True(user.IsInRole(BankSecurity.NetworkOperator));
        Assert.False(BankSecurity.RefreshAllPermissions(user));
        Assert.Equal(bank, user.BankId());
    }
}
