using System;
using System.Linq;
using Banking.Domain;
using Banking.Web.Models;
using Xunit;

namespace Banking.Domain.Tests;

public class PaymentJourneyTests
{
    private readonly Bank bank = new()
    {
        CountryCode = "US", FedParticipantId = "123", Name = "Lab", RoutingNumber = "021000021",
        Bic = "LABBUS33", TownName = "Boston"
    };

    [Fact]
    public void DeliveryDoesNotImplyAcceptanceOrPosting()
    {
        var wire = new WireTransfer
        {
            Bank = bank, Direction = WireDirection.Outgoing, Status = WireStatus.SentToFed,
            SenderName = "A", ReceiverName = "B", BeneficiaryAccountNumber = "1",
            ComplianceStatus = "Cleared"
        };
        var sent = new WireEvent { EventType = "SentToFed", Description = "Delivered" };
        var journey = PaymentJourney.Wire(new(wire, null, [], [new(sent, "Transport", null)],
            [], [], [], false, false, null, TimeSpan.Zero, [], null!));
        string State(string name) => journey.Steps.Single(s => s.Name == name).State;
        Assert.Equal("Complete", State("Network delivery"));
        Assert.Equal("Pending", State("Business acceptance"));
        Assert.Equal("Unconfirmed", State("Final settlement"));
        Assert.Equal("Unconfirmed", State("Accounting posted"));
    }

    [Fact]
    public void ReceiverCannotInspectOriginatingFile()
    {
        var entry = new AchEntry { OriginatingBankId = Guid.NewGuid(), ReceivingBankId = bank.Id };
        var file = new AchFile { OriginatingBankId = entry.OriginatingBankId, RawNachaPayload = "other entries" };
        var journey = PaymentJourney.Ach(new(bank, entry, null, file, [], [], [], [], [],
            new(0, 0, 0), null!, new AchFlow { Accepted = DateTimeOffset.UtcNow }));
        Assert.Empty(journey.Messages);
        Assert.Equal("Pending", journey.Steps.Single(s => s.Name == "Distribution").State);
    }

    [Fact]
    public void ReturnedCheckDoesNotShowSettlement()
    {
        var deposit = new CheckDeposit
        {
            DepositoryBank = bank, DepositoryBankId = bank.Id, DepositorName = "A",
            PayingRoutingNumber = "021000021", PayingAccountNumber = "1", RawMicrLine = "1",
            CheckNumber = "123", Status = CheckDepositStatus.Returned,
            Events = [new() { EventType = "Returned", Description = "Stop payment" }]
        };
        var journey = PaymentJourney.Check(new(bank, deposit));
        Assert.Equal("Returned", journey.Steps.Single(s => s.Name == "Check returned").State);
        Assert.Equal("Stopped", journey.Steps.Single(s => s.Name == "Final settlement").State);
    }
}
