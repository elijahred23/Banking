using System;
using System.Threading.Tasks;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Banking.Domain.Tests;

public sealed class TreasuryReaderTests
{
    [Fact]
    public async Task ForecastScopesPaymentsAndExcludesAlreadySettledWires()
    {
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        await using var db = new BankingDbContext(options);
        var now = new DateTimeOffset(2026, 6, 9, 12, 0, 0, TimeSpan.Zero);
        db.SimulationStates.Add(new SimulationState { Name = "default", CurrentUtc = now });
        var bank = new Bank { Name = "A", RoutingNumber = "021000021", FedParticipantId = "1",
            Bic = "LABBUS33", CountryCode = "US", TownName = "Boston", MasterAccountBalance = 1000 };
        db.Banks.Add(bank);
        var other = Guid.NewGuid();
        WireTransfer Wire(Guid owner, WireStatus status) => new()
        {
            BankId = owner, SenderBankId = owner, ReceiverBankId = Guid.NewGuid(), SenderName = "A",
            ReceiverName = "B", BeneficiaryAccountNumber = "123", Direction = WireDirection.Outgoing,
            Rail = PaymentRail.FedNow, Amount = 300, Status = status
        };
        var settled = Wire(bank.Id, WireStatus.SentToFed);
        db.WireTransfers.AddRange(settled, Wire(other, WireStatus.Created), Wire(bank.Id, WireStatus.PendingApproval));
        db.FedSettlements.Add(new FedSettlement { CorrelationId = settled.CorrelationId, StatusCode = "ACSC", Imad = "1", Omad = "2" });
        var entry = new AchEntry { OriginatingBankId = other, ReceivingBankId = bank.Id,
            TransactionCode = AchTransactionCode.CheckingCredit, Amount = 400, Status = AchEntryStatus.SentToOperator };
        db.AchEntries.Add(entry);
        var flow = new AchFlow { EntryId = entry.Id, Stage = "Accepted", SettlementDue = now.AddHours(2) };
        db.AchFlows.Add(flow);
        await db.SaveChangesAsync();
        var snapshot = await TreasuryReader.ReadAsync(db, bank.Id, default);
        Assert.Empty(snapshot.Movements);
        Assert.Single(snapshot.Candidates);
        flow.Stage = "Distributed";
        flow.Distributed = now;
        await db.SaveChangesAsync();
        var next = await TreasuryReader.ReadAsync(db, bank.Id, default);
        Assert.Equal(400m, Assert.Single(next.Movements).Delta);
    }
}
