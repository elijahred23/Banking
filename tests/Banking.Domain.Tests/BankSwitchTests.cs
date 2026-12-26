using Banking.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Xunit;

public class BankSwitchTests
{
    [Theory]
    [InlineData("Wires", "maker", "Wires")]
    [InlineData("Statements", "operations", "Statements")]
    [InlineData("Reports", "operations", "Reports")]
    [InlineData("Reports", "maker", "Home")]
    [InlineData("AchDesk", "network", "Network")]
    [InlineData(null, "all", "Home")]
    [InlineData("Unknown", "all", "Home")]
    public void BankChangeDiscardsRecordAndQuery(string? section, string role, string expected)
    {
        var controller = new AuthController(null!, null!);
        var oldBank = Guid.NewGuid();
        var newBank = Guid.NewGuid();
        foreach (var cookieBank in new[] { oldBank, newBank })
        {
            var result = controller.SwitchDestination(cookieBank, oldBank, newBank, section, role,
                $"/{section}/Details/{Guid.NewGuid()}?accountId={Guid.NewGuid()}");
            var redirect = Assert.IsType<RedirectToActionResult>(result);
            Assert.Equal(expected, redirect.ControllerName);
            Assert.Equal("Index", redirect.ActionName);
            Assert.True(redirect.RouteValues is null || redirect.RouteValues.Count == 0);
        }
    }
}
