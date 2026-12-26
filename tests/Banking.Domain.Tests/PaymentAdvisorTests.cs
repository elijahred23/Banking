using Banking.Domain;
using Xunit;

namespace Banking.Domain.Tests;

public class PaymentAdvisorTests
{
    private static Bank Participant() => new()
    {
        CountryCode = "US", FedParticipantId = "123", Name = "Lab", RoutingNumber = "021000021",
        Bic = "LABBUS33", TownName = "Boston", MasterAccountBalance = 5000
    };

    private readonly Bank sender = Participant();
    private readonly Bank receiver = Participant();
    private readonly Account account = new() { AccountNumber = "1", Balance = 5000 };
    private readonly DateTimeOffset now = new(2026, 6, 9, 13, 0, 0, TimeSpan.Zero);

    private RoutingAdvice Compare(RoutingPreference preference = RoutingPreference.Balanced,
        int? minutes = null, decimal exposure = 0) =>
        PaymentAdvisor.Compare(sender, receiver, account, 5000, now,
            minutes is int m ? now.AddMinutes(m) : null, preference, exposure, true);

    [Theory]
    [InlineData(RoutingPreference.Balanced, "FedNow")]
    [InlineData(RoutingPreference.Cheapest, "Standard ACH")]
    [InlineData(RoutingPreference.PaperOnly, "Check")]
    public void PreferenceChangesWinner(RoutingPreference preference, string rail) =>
        Assert.Equal(rail, Compare(preference).Winner?.Rail);

    [Fact]
    public void OfflineReceiverAndDeadlineNarrowChoices()
    {
        receiver.FedNowOnline = false;
        Assert.Equal("Fedwire", Compare(minutes: 10).Winner?.Rail);
        Assert.Null(Compare(minutes: 9).Winner);
        Assert.Equal("Same Day ACH", Compare(RoutingPreference.Cheapest, 600).Winner?.Rail);
    }

    [Fact]
    public void ManagedCompanyCanRestrictSameDay()
    {
        var company = new AchCompany { Active = true, AccountId = account.Id, PerEntry = 5000, DailyCredits = 5000 };
        var result = PaymentAdvisor.Compare(sender, receiver, account, 5000, now, null,
            RoutingPreference.Cheapest, 0, true, [company]);
        Assert.Equal("Standard ACH", result.Winner?.Rail);
        Assert.False(result.Options.Single(x => x.Rail == "Same Day ACH").Eligible);
    }

    [Fact]
    public void CreditAppliesOnlyToWire()
    {
        sender.MasterAccountBalance = 0;
        sender.FedwireCreditLimit = 5000;
        Assert.Equal("Fedwire", Compare(RoutingPreference.ElectronicOnly, exposure: sender.AchExposureLimit).Winner?.Rail);
        account.HeldBalance = 1;
        Assert.All(Compare().Options, x => Assert.False(x.Eligible));
    }
}
