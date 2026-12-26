using Banking.Domain;
using Banking.Infrastructure;
using Banking.Web;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Banking.Domain.Tests;

public sealed class LabAutomationTests
{
    private static BankingDbContext Database() => new(new DbContextOptionsBuilder<BankingDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Bank Bank(string number) => new()
    {
        Name = number, RoutingNumber = number, FedParticipantId = number, Bic = number,
        CountryCode = "US", TownName = "Boston", MasterAccountBalance = 50000,
        Customers = [new Customer { Name = number, Accounts = [new Account { AccountNumber = number, Balance = 5000 }] }]
    };

    [Fact]
    public async Task BankDayQueuesReportsAndReviewsOnce()
    {
        await using var db = Database();
        var a = Bank("101000019");
        var b = Bank("103000648");
        var date = new DateOnly(2026, 6, 9);
        var p = new LabProfile { BankId = a.Id, State = "Running", Maker = 2, Operations = 2,
            DailyCount = 1, Rail = "Mixed", Continuous = true };
        var loan = new FedFundsTrade { LenderBankId = b.Id, BorrowerBankId = a.Id,
            CreatedBy = LabPolicy.Maker, Status = FedFundsTradeStatus.Overdue };
        db.AddRange(a, b, p, loan,
            new FedFundsTrade { LenderBankId = a.Id, BorrowerBankId = b.Id,
                CreatedBy = LabPolicy.Maker, Status = FedFundsTradeStatus.Overdue },
            new LabDecision { BankId = a.Id, Day = date, Step = "Generate", Key = "first" });
        await db.SaveChangesAsync();
        async Task Tick()
        {
            await new LabTick(db, p, DateTimeOffset.UtcNow, date, default).Run();
            await db.SaveChangesAsync();
        }
        await Tick();
        await Tick();
        Assert.Equal(3, await db.BankReportRuns.CountAsync());
        Assert.All(db.BankReportTasks, task => Assert.False(task.Enabled));
        Assert.Equal(loan.Id.ToString(), Assert.Single(db.OperationsCases).Reference);
        Assert.Equal(3, await db.Set<LabDecision>().CountAsync(x => x.Step == "Report"));
        date = date.AddDays(1);
        await Tick();
        Assert.Equal(3, await db.BankReportRuns.CountAsync());
        var previous = await db.BankReportRuns.SingleAsync(x => x.Kind == BankReportKind.LiquidityForecast);
        previous.CompletedAt = DateTimeOffset.UtcNow;
        previous.Status = ReportRunStatus.Succeeded;
        await db.SaveChangesAsync();
        await Tick();
        Assert.Equal(4, await db.BankReportRuns.CountAsync());
        Assert.Equal(3, await db.BankReportTasks.CountAsync());
        Assert.Empty(db.LedgerEntries);
    }

    [Fact]
    public void ExceptionsRequireOptInAndPreserveFirstPayroll()
    {
        var day = new DateOnly(2026, 6, 9);
        Assert.Equal("Normal", LabPolicy.BankDayFixture("ACH", 2, day, true));
        Assert.Equal("Normal", LabPolicy.BankDayFixture("ACH", 5, day, false));
        Assert.NotEqual(LabPolicy.BankDayFixture("ACH", 5, day, true),
            LabPolicy.BankDayFixture("ACH", 5, day.AddDays(1), true));
        Assert.Equal("FalsePositive", LabPolicy.BankDayFixture("FedNow", 4, day, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MixedDayRotatesAndRecordsActualRail(bool payroll)
    {
        await using var db = Database();
        var a = Bank("101000019");
        var b = Bank("103000648");
        if (payroll)
        {
            a.Customers.Single().Accounts.Single().AccountNumber = TrafficPopulation.AccountNumber(a.RoutingNumber, 1);
            b.Customers.Single().Accounts.Single().AccountNumber = TrafficPopulation.AccountNumber(b.RoutingNumber, 4);
        }
        var p = new LabProfile { BankId = a.Id, State = "Running", Maker = 2, Approver = 2,
            Operations = 2, Network = 2, DailyCount = 3, DailyValue = 6000, Rail = "Mixed" };
        db.AddRange(a, b, p, new LabProfile { BankId = b.Id, State = "Running", Network = 2, Operations = 2 });
        await db.SaveChangesAsync();
        for (var n = 0; n < 3; n++)
        {
            await new LabTick(db, p, DateTimeOffset.UtcNow, new DateOnly(2026, 6, 9), default).Run();
            await db.SaveChangesAsync();
        }
        var rails = await db.Set<LabDecision>().Where(x => x.Step == "Generate").OrderBy(x => x.Key)
            .Select(x => x.Rail).ToArrayAsync();
        Assert.Equal(new[] { "Fedwire", "FedNow", payroll ? "ACH" : "Fedwire" }, rails);
        if (!payroll) return;
        var entry = Assert.Single(db.AchEntries);
        entry.Status = AchEntryStatus.NocReceived;
        p.State = "Draining";
        await db.SaveChangesAsync();
        for (var n = 0; n < 2; n++)
        {
            await new LabTick(db, p, DateTimeOffset.UtcNow, new DateOnly(2026, 6, 9), default).Run();
            await db.SaveChangesAsync();
        }
        Assert.Equal(entry.Id.ToString(), Assert.Single(db.OperationsCases).Reference);
        Assert.Equal(AchEntryStatus.NocReceived, entry.Status);
    }

    [Theory]
    [InlineData("Fedwire")]
    [InlineData("FedNow")]
    public async Task LaterTickRechecksAuthorityAndNeverRepeatsRelease(string rail)
    {
        await using var db = Database();
        var a = Bank("101000019");
        var b = Bank("021000021");
        var p = new LabProfile { BankId = a.Id, State = "Running", Maker = 2, Approver = 1,
            Operations = 2, Network = 2, DailyCount = 1, Rail = rail };
        db.AddRange(a, b, p, new LabProfile { BankId = b.Id, State = "Running", Network = 2, Operations = 2 });
        await db.SaveChangesAsync();
        async Task Tick()
        {
            await new LabTick(db, p, DateTimeOffset.UtcNow, new DateOnly(2026, 6, 9), default).Run();
            await db.SaveChangesAsync();
        }
        await Tick();
        var wire = Assert.Single(db.WireTransfers);
        Assert.Equal(rail, wire.Rail.ToString());
        Assert.Equal(WireStatus.PendingApproval, wire.Status);
        await Tick();
        await Tick();
        Assert.Single(db.Set<LabDecision>().Where(x => x.Step == "Suggest"));
        p.Approver = 0;
        await Tick();
        p.State = "Paused";
        p.Approver = 2;
        await Tick();
        Assert.Empty(db.OutboxMessages);
        p.State = "Draining";
        await Tick();
        await Tick();
        Assert.Single(db.OutboxMessages);
        Assert.Equal(LabPolicy.Approver, wire.ApprovedBy);
        Assert.Empty(db.LedgerEntries);
    }

    [Theory]
    [InlineData("FalsePositive", true)]
    [InlineData("Confirmed", false)]
    public async Task OnlyRecordedFixturesCanResolveScreening(string fixture, bool clear)
    {
        await using var db = Database();
        var a = Bank("101000019");
        var b = Bank("021000021");
        var p = new LabProfile { BankId = a.Id, State = "Draining", Compliance = 2 };
        db.AddRange(a, b, p);
        await db.SaveChangesAsync();
        var wire = WireTraffic.Create(a.Customers.Single().Accounts.Single(), b.Customers.Single().Accounts.Single(),
            DateTimeOffset.UtcNow, complianceReview: true);
        wire.CreatedBy = LabPolicy.Maker;
        wire.Status = WireStatus.PendingComplianceReview;
        wire.ComplianceReason = new WireComplianceService().Screen(wire, a, b).Reason;
        wire.ComplianceStatus = "ReviewRequired";
        var evidence = new LabDecision { BankId = a.Id, Actor = LabPolicy.Maker, Step = "Generate",
            ItemId = wire.Id, Reason = fixture };
        Assert.Null(LabPolicy.Screen(wire, evidence));
        evidence.Correlation = wire.CorrelationId;
        db.AddRange(wire, evidence);
        await db.SaveChangesAsync();
        for (var n = 0; n < 2; n++)
        {
            await new LabTick(db, p, DateTimeOffset.UtcNow, new DateOnly(2026, 6, 9), default).Run();
            await db.SaveChangesAsync();
        }
        Assert.Equal(clear ? WireStatus.Created : WireStatus.Rejected, wire.Status);
        Assert.Equal(clear ? 1 : 0, db.OutboxMessages.Count());
        Assert.Empty(db.LedgerEntries);
    }

    [Fact]
    public async Task AchPayrollNeedsIndependentReleaseAndRespectsManualOwnership()
    {
        await using var db = Database();
        var a = Bank("101000019");
        var b = Bank("103000648");
        a.Customers.Single().Accounts.Single().AccountNumber = TrafficPopulation.AccountNumber(a.RoutingNumber, 1);
        b.Customers.Single().Accounts.Single().AccountNumber = TrafficPopulation.AccountNumber(b.RoutingNumber, 4);
        var p = new LabProfile { BankId = a.Id, State = "Running", Maker = 2, Approver = 2,
            Rail = "ACH", DailyCount = 2, DailyValue = 5000, Network = 2, Operations = 2 };
        db.AddRange(a, b, p, new LabProfile { BankId = b.Id, State = "Running", Network = 2, Operations = 2 });
        await db.SaveChangesAsync();
        async Task Tick()
        {
            await new LabTick(db, p, DateTimeOffset.UtcNow, new DateOnly(2026, 6, 13), default).Run();
            await db.SaveChangesAsync();
        }
        await Tick();
        var first = Assert.Single(db.AchEntries);
        Assert.Equal(new DateOnly(2026, 6, 15), first.EffectiveEntryDate);
        db.Add(new LabDecision { BankId = a.Id, ItemId = first.Id, Step = "Takeover" });
        await db.SaveChangesAsync();
        await Tick();
        await Tick();
        Assert.Equal(AchEntryStatus.PendingApproval, first.Status);
        Assert.Single(db.OutboxMessages);
        Assert.Equal(LabPolicy.Approver, db.AchEntries.Single(x => x.Id != first.Id).ApprovedBy);
    }

    [Fact]
    public async Task ClockRequiresEveryGrantAndWaitsAfterAdvancing()
    {
        await using var db = Database();
        var now = new DateTimeOffset(2026, 6, 13, 12, 0, 0, TimeSpan.Zero);
        var clock = new SimulationState { Name = "default", CurrentUtc = now, UpdatedDate = now.AddMinutes(-2) };
        var a = Bank("101000019");
        var b = Bank("103000648");
        db.AddRange(a, b, clock);
        foreach (var bank in new[] { a, b })
            db.Add(new LabProfile { BankId = bank.Id, State = "Running", Continuous = true, Operations = 2 });
        await db.SaveChangesAsync();
        var profiles = await db.Set<LabProfile>().OrderBy(x => x.BankId).ToArrayAsync();
        profiles[0].ClockUntil = now.AddDays(4);
        await LabClock.TryAdvance(db, profiles[0], clock, now, default);
        Assert.Equal(now, clock.CurrentUtc);
        profiles[1].ClockUntil = now.AddDays(4);
        await LabClock.TryAdvance(db, profiles[0], clock, now, default);
        await LabClock.TryAdvance(db, profiles[0], clock, now.AddSeconds(5), default);
        Assert.Equal(DayOfWeek.Monday, clock.CurrentUtc.DayOfWeek);
    }

    [Fact]
    public async Task ExpiredLeaseCanBeReclaimedOnlyOnActiveProfile()
    {
        await using var db = Database();
        var now = DateTimeOffset.UtcNow;
        var p = new LabProfile { BankId = Guid.NewGuid(), State = "Running", Lease = now.AddSeconds(5) };
        db.Add(p);
        await db.SaveChangesAsync();
        Assert.Empty(LabLease.Due(db, now));
        Assert.Single(LabLease.Due(db, now.AddSeconds(6)));
        p.State = "Stopped";
        await db.SaveChangesAsync();
        Assert.Empty(LabLease.Due(db, now.AddSeconds(6)));
    }

    [Fact]
    public async Task ReplayIsBoundedAndPreservesOriginalEntry()
    {
        await using var db = Database();
        var bank = Guid.NewGuid();
        var p = new LabProfile { BankId = bank, State = "Running", Operations = 2, RetryLimit = 1 };
        var entry = new AchEntry { OriginatingBankId = bank, CreatedBy = LabPolicy.Maker, Status = AchEntryStatus.Entered };
        db.AddRange(p, entry, new LabDecision { BankId = bank, Step = "Generate", ItemId = entry.Id, Rail = "ACH" });
        var now = DateTimeOffset.UtcNow;
        var payload = Outbox.Message(Queues.AchEntryCreated, new AchEntryCreated(entry.Id), bank).Payload;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            db.Add(new DeadLetterMessage { BankId = bank, Error = "The operation has timed out.",
                FailedDate = now.AddMinutes(-5), Payload = payload, Queue = Queues.AchEntryCreated, MessageId = $"{attempt}" });
            await db.SaveChangesAsync();
            await LabRecovery.ReviewAsync(db, p, now, new DateOnly(2026, 6, 9), default);
            await db.SaveChangesAsync();
        }
        Assert.Equal(payload, Assert.Single(db.OutboxMessages).Payload);
        Assert.Single(db.OperationsCases);
    }

    [Fact]
    public void HumanOptInExcludesBacklogOtherBanksAndSelf()
    {
        var now = DateTimeOffset.UtcNow;
        var p = new LabProfile { BankId = Guid.NewGuid(), Started = now };
        var wire = new WireTransfer { SenderName = "A", ReceiverName = "B", BeneficiaryAccountNumber = "123",
            BankId = p.BankId, SenderBankId = p.BankId, Direction = WireDirection.Outgoing,
            CreatedBy = "human", CreatedDate = now };
        Assert.False(LabPolicy.Eligible(p, wire, false));
        p.HumanSince = now;
        Assert.True(LabPolicy.Eligible(p, wire, false));
        wire.CreatedDate = now.AddSeconds(-1);
        Assert.False(LabPolicy.Eligible(p, wire, false));
        wire.CreatedDate = now;
        wire.CreatedBy = LabPolicy.Approver;
        Assert.False(LabPolicy.Eligible(p, wire, false));
        wire.CreatedBy = "human";
        wire.BankId = Guid.NewGuid();
        Assert.False(LabPolicy.Eligible(p, wire, false));
        Assert.False(LabPolicy.Fits(p, p.DailyCount, 0, 1));
        Assert.False(LabPolicy.Fits(p, 0, p.DailyValue, 1));
    }
}
