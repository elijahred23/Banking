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

    private static async Task<(LabProfile Local, LabProfile Peer)> ExercisePair(BankingDbContext db,
        string rail, string scenario, string peerScenario)
    {
        var local = Bank("101000019");
        var peer = Bank(rail == "SwiftCbprPlus" ? "000000001" : "103000648");
        if (rail == "SwiftCbprPlus") peer.CountryCode = "DE";
        foreach (var b in new[] { local, peer })
            b.Customers.Single().Accounts.Single().AccountNumber = LabBeneficiary.Primary(b.RoutingNumber)!.Account;
        LabProfile Profile(Bank b, string choice) => new() { BankId = b.Id, State = "Running", Rail = rail,
            Scenario = choice, DailyCount = 1, DailyValue = 10, Network = 2, Operations = 2, Approver = 2, Maker = 2 };
        var a = Profile(local, scenario);
        var other = Profile(peer, peerScenario);
        db.AddRange(local, peer, a, other);
        await db.SaveChangesAsync();
        return (a, other);
    }

    private static async Task ExerciseTick(BankingDbContext db, LabProfile profile, int seconds)
    {
        var time = new DateTimeOffset(2026, 6, 9, 13, 0, 0, TimeSpan.Zero).AddSeconds(seconds);
        await new LabTick(db, profile, time, new(2026, 6, 9), default, labClock: time).Run();
        await db.SaveChangesAsync();
    }

    [Fact]
    public void CampaignChoicesRepeatAcrossDatesWithoutReusingRunKeys()
    {
        var receiver = Guid.NewGuid();
        var plan = new LabRunPlan(42, 3, 6, 6000m, "Exceptions", [receiver]);
        var first = new LabRun(Guid.NewGuid(), plan, plan.Dates(new DateOnly(2026, 6, 12)));
        var second = new LabRun(Guid.NewGuid(), plan, plan.Dates(new DateOnly(2026, 6, 23)));
        Assert.Equal(new DateOnly(2026, 6, 15), first.Dates[1]);
        Assert.False(plan.Valid(receiver));
        Assert.True(plan.Valid(Guid.NewGuid()));
        Assert.Equal(first.Plan.Slot(1, 2), second.Plan.Slot(1, 2));
        Assert.Equal("Returned", first.Plan.Slot(0, 2).Expected);
        Assert.Equal("NocReceived", first.Plan.Slot(1, 2).Expected);
        Assert.NotEqual(first.SlotKey(1, 2), second.SlotKey(1, 2));
    }

    [Fact]
    public async Task CampaignRespectsRevocationAndDrainsAtItsHorizon()
    {
        await using var db = Database();
        var (a, b) = await ExercisePair(db, LabRunPlan.Rail, "Wires", "Wires");
        var plan = new LabRunPlan(42, 1, 1, 250m, "Wires", [b.BankId]);
        a.Started = DateTimeOffset.UtcNow;
        a.DailyValue = plan.Budget;
        a.Continuous = true;
        var campaign = new StudioCampaign { BankId = a.BankId, Kind = LabRunPlan.Kind, CreatedAt = a.Started.Value,
            PlanJson = System.Text.Json.JsonSerializer.Serialize(plan), FirstDate = new(2026, 6, 9), PlannedDays = 1 };
        db.Add(campaign);
        await db.SaveChangesAsync();
        await ExerciseTick(db, a, 0);
        Assert.Empty(db.WireTransfers);
        a.Compliance = LabPolicy.Automatic;
        await db.SaveChangesAsync();
        await ExerciseTick(db, a, 1);
        var payment = Assert.Single(db.WireTransfers);
        Assert.Equal(b.BankId, payment.ReceiverBankId);
        Assert.Equal(LabRun.From(campaign).SlotKey(0, 0), db.Set<LabDecision>().Single(d => d.Step == "Generate").Key);
        await ExerciseTick(db, a, 2);
        await ExerciseTick(db, a, 3);
        Assert.Equal("Draining", a.State);
        Assert.Single(db.WireTransfers);
        Assert.Single(db.Set<LabDecision>().Where(d => d.Step == "Run ended"));
        Assert.Single(db.OutboxMessages.Where(x => x.Queue == Queues.WireCreated));
        Assert.Null(a.ClockUntil);
    }

    [Theory]
    [InlineData("Accept")]
    [InlineData("Decline")]
    [InlineData("Expire")]
    public async Task RequestsSeparateDecisionAndPaymentRelease(string response)
    {
        await using var db = Database();
        var (a, b) = await ExercisePair(db, "Request", "Normal", response);
        await ExerciseTick(db, a, 0);
        await ExerciseTick(db, a, 1);
        var request = Assert.Single(db.MessageExchanges);
        Assert.Contains(request.Messages, m => m.MessageType == "pain.013");
        await ExerciseTick(db, b, 2);
        if (response == "Expire")
        {
            Assert.Equal(MessageExchangeStatus.Submitted, request.Status);
            await ExerciseTick(db, b, 301);
        }
        Assert.Single(request.Messages.Where(x => x.MessageType == "pain.014"));
        Assert.Empty(db.OutboxMessages);
        if (response == "Accept")
        {
            var payment = Assert.Single(db.WireTransfers);
            Assert.Equal(WireStatus.PendingApproval, payment.Status);
            Assert.Equal(b.BankId, payment.BankId);
            Assert.Equal(MessageExchangeStatus.Responded, request.Status);
            await ExerciseTick(db, b, 4);
            await ExerciseTick(db, b, 5);
            Assert.Equal(LabPolicy.Approver, payment.ApprovedBy);
            Assert.NotEqual(payment.CreatedBy, payment.ApprovedBy);
            Assert.Single(db.OutboxMessages);
            Assert.Single(db.WireTransfers);
        }
        else
        {
            Assert.Equal(MessageExchangeStatus.Rejected, request.Status);
            Assert.Empty(db.WireTransfers);
        }
    }

    [Fact]
    public async Task DebtorDoesNotAnswerHumanOrTakenOverRequests()
    {
        await using var db = Database();
        var (a, b) = await ExercisePair(db, "Request", "Normal", "Accept");
        await ExerciseTick(db, a, 0);
        var enrolled = Assert.Single(db.MessageExchanges);
        db.Add(new LabDecision { BankId = b.BankId, Step = "Takeover", Key = $"take:{enrolled.Id}", ItemId = enrolled.Id });
        db.Add(new MessageExchange { BankId = a.BankId, CounterpartyBankId = b.BankId, Amount = 10, Subject = "Human",
            Details = "Manual request", Type = MessageExchangeType.RequestForPayment, Status = MessageExchangeStatus.Submitted,
            Rail = PaymentRail.Fedwire });
        await db.SaveChangesAsync();
        await ExerciseTick(db, b, 1);
        await ExerciseTick(db, b, 360);
        Assert.All(db.MessageExchanges, x => Assert.Equal(MessageExchangeStatus.Submitted, x.Status));
        Assert.Empty(db.WireTransfers);
        Assert.Empty(db.OutboxMessages);
    }

    [Fact]
    public async Task DebtorMustRemainEnrolledAndAuthorizedBeforeRelease()
    {
        await using var db = Database();
        var (a, b) = await ExercisePair(db, "Request", "Normal", "Accept");
        await ExerciseTick(db, a, 0);
        await ExerciseTick(db, b, 1);
        var payment = Assert.Single(db.WireTransfers);
        a.State = "Paused";
        await db.SaveChangesAsync();
        await ExerciseTick(db, b, 2);
        Assert.Equal(WireStatus.PendingApproval, payment.Status);
        a.State = "Running";
        b.Approver = LabPolicy.Manual;
        await db.SaveChangesAsync();
        await ExerciseTick(db, b, 3);
        Assert.Equal(WireStatus.PendingApproval, payment.Status);
        Assert.Empty(db.OutboxMessages);
    }

    [Theory]
    [InlineData("Normal", CheckProcessingScenario.Standard)]
    [InlineData("Duplicate", CheckProcessingScenario.DuplicatePresentment)]
    [InlineData("Return", CheckProcessingScenario.PayingBankReturns)]
    public async Task CheckExerciseCapturesOnceWithIndependentApproval(string choice, CheckProcessingScenario expected)
    {
        await using var db = Database();
        var (a, b) = await ExercisePair(db, "Check", choice, "Normal");
        await ExerciseTick(db, a, 0);
        Assert.Empty(db.CheckDeposits);
        a.Approver = LabPolicy.Manual;
        await ExerciseTick(db, a, 1);
        Assert.Empty(db.CheckDeposits);
        a.Approver = LabPolicy.Automatic;
        await ExerciseTick(db, a, 2);
        await ExerciseTick(db, a, 3);
        var check = Assert.Single(db.CheckDeposits);
        Assert.Equal(expected, check.Scenario);
        Assert.Equal(b.BankId, check.PayingBankId);
        Assert.Equal(2, check.Images.Count);
        Assert.Equal(10m, check.DepositingAccount.ProvisionalCreditBalance);
        Assert.Equal(5000m, check.DepositingAccount.Balance);
        Assert.Equal(Queues.CheckDepositCreated, Assert.Single(db.OutboxMessages).Queue);
    }

    [Fact]
    public async Task SwiftExerciseRechecksRouteBeforeApproval()
    {
        await using var db = Database();
        var (a, b) = await ExercisePair(db, "SwiftCbprPlus", "Reject", "Normal");
        await ExerciseTick(db, a, 0);
        Assert.Empty(db.WireTransfers);
        var edge = new CorrespondentRelationship { FromBankId = a.BankId, ToBankId = b.BankId, CurrencyCode = "USD",
            Rail = CorrespondentRails.Swift, RelationshipType = "Direct" };
        db.Add(edge);
        await db.SaveChangesAsync();
        await ExerciseTick(db, a, 1);
        var payment = Assert.Single(db.WireTransfers);
        Assert.Equal(PaymentRail.SwiftCbprPlus, payment.Rail);
        Assert.Equal(ProcessingScenario.FedRejects, payment.Scenario);
        edge.IsActive = false;
        await db.SaveChangesAsync();
        await ExerciseTick(db, a, 2);
        Assert.Empty(db.OutboxMessages);
        edge.IsActive = true;
        await db.SaveChangesAsync();
        await ExerciseTick(db, a, 3);
        Assert.Equal(Queues.WireCreated, Assert.Single(db.OutboxMessages).Queue);
    }

    [Theory]
    [InlineData("Cancel", "camt.056")]
    [InlineData("Investigate", "camt.110")]
    public async Task DraftsAreCorrelatedAndNeverReverseAccounting(string scenario, string message)
    {
        await using var db = Database();
        var (a, _) = await ExercisePair(db, "Cases", scenario, scenario);
        await ExerciseTick(db, a, 0);
        var payment = Assert.Single(db.WireTransfers);
        payment.Status = WireStatus.Settled;
        await db.SaveChangesAsync();
        await ExerciseTick(db, a, 1);
        await ExerciseTick(db, a, 2800);
        var draft = Assert.Single(db.OperationsCases.Where(c => c.CaseType == "LabReply"));
        Assert.Single(db.OperationsCases.Where(c => c.CaseType == "AutomationDelay"));
        Assert.Contains(message, draft.Summary);
        Assert.Contains(payment.CorrelationId.ToString(), draft.Summary);
        Assert.Equal(OperationsCaseSeverity.High, draft.Severity);
        Assert.Equal(WireStatus.Settled, payment.Status);
        Assert.Empty(db.LedgerEntries);
        Assert.Empty(db.OutboxMessages);
    }

    [Fact]
    public async Task MissingResponseIsProposedOnceEscalatedAndRecoveredWithoutReplay()
    {
        await using var db = Database();
        var bank = Guid.NewGuid();
        var clock = DateTimeOffset.Parse("2026-06-09T09:00:00Z");
        var start = clock.AddDays(50);
        var settings = new LabTriageSettings { ProcessingMinutes = 15, ResponseMinutes = 2, ReviewMinutes = 5 };
        var p = new LabProfile { BankId = bank, State = "Running", Operations = LabPolicy.Suggest };
        var w = new WireTransfer { BankId = bank, CreatedBy = LabPolicy.Maker, SenderName = "A", ReceiverName = "B",
            BeneficiaryAccountNumber = "123", Status = WireStatus.SentToFed };
        db.AddRange(w, new LabDecision { BankId = bank, Step = "Generate", ItemId = w.Id, Correlation = w.CorrelationId,
            Rail = "Fedwire", Key = "test", Day = new(2026, 6, 9) });
        await db.SaveChangesAsync();
        async Task Tick(int minutes)
        {
            db.ChangeTracker.Clear();
            await LabRecovery.TriageAsync(db, p, start.AddMinutes(minutes), clock, settings, default);
            await db.SaveChangesAsync();
        }
        await Tick(0);
        await Tick(1);
        Assert.Empty(db.Set<LabDecision>().Where(d => d.Step == "Suggest delay"));
        await Tick(2);
        await Tick(3);
        Assert.Single(db.Set<LabDecision>().Where(d => d.Step == "Suggest delay"));
        Assert.Empty(db.OperationsCases);
        p.Operations = LabPolicy.Automatic;
        p.State = "Draining";
        await Tick(4);
        await Tick(5);
        var first = Assert.Single(db.OperationsCases);
        Assert.Contains("Missing response", first.Summary);
        Assert.Equal(start.AddMinutes(9), first.DueDate);
        first.AssignedTo = "Reviewer";
        first.Notes = "Human evidence";
        await db.SaveChangesAsync();
        await Tick(9);
        await Tick(10);
        Assert.Equal(OperationsCaseSeverity.High, db.OperationsCases.Single().Severity);
        Assert.Single(db.Set<LabDecision>().Where(d => d.Step == "Overdue"));
        (await db.WireTransfers.SingleAsync()).Status = WireStatus.Rejected;
        await db.SaveChangesAsync();
        await Tick(11);
        await Tick(12);
        var reviewed = Assert.Single(db.OperationsCases);
        Assert.Equal(OperationsCaseStatus.Open, reviewed.Status);
        Assert.Equal("Reviewer", reviewed.AssignedTo);
        Assert.Contains("Human evidence", reviewed.Notes);
        Assert.Contains("Rejected", reviewed.Notes);
        Assert.Single(db.Set<LabDecision>().Where(d => d.Step == "Recovery"));
        Assert.Empty(db.OutboxMessages);
        Assert.Single(db.WireTransfers);
    }

    [Fact]
    public async Task AchTriageHonorsSimulationScheduleTakeoverAndBankScope()
    {
        await using var db = Database();
        var bank = Guid.NewGuid();
        var p = new LabProfile { BankId = bank, State = "Running", Operations = LabPolicy.Automatic };
        var clock = DateTimeOffset.Parse("2026-06-09T09:00:00Z");
        var now = clock.AddDays(30);
        var due = clock.AddHours(4);
        var entry = new AchEntry { OriginatingBankId = bank, CreatedBy = LabPolicy.Maker, Status = AchEntryStatus.SentToOperator };
        var flow = new AchFlow { EntryId = entry.Id, Stage = "Distributed", Accepted = clock, SettlementDue = due };
        var foreign = new AchEntry { OriginatingBankId = Guid.NewGuid(), CreatedBy = LabPolicy.Maker, Status = AchEntryStatus.Entered };
        db.AddRange(entry, flow, foreign);
        foreach (var id in new[] { entry.Id, foreign.Id })
            db.Add(new LabDecision { BankId = bank, Key = id.ToString(), Step = "Generate", Rail = "ACH", ItemId = id });
        await db.SaveChangesAsync();
        async Task Tick(int minutes, DateTimeOffset simulated)
        {
            await LabRecovery.TriageAsync(db, p, now.AddMinutes(minutes), simulated, new(), default);
            await db.SaveChangesAsync();
        }
        await Tick(0, clock);
        await Tick(60, clock);
        await Tick(61, due);
        await Tick(75, due);
        Assert.Empty(db.OperationsCases);
        p.Operations = LabPolicy.Manual;
        await Tick(76, due);
        Assert.Empty(db.OperationsCases);
        p.Operations = LabPolicy.Automatic;
        await Tick(77, due);
        var item = Assert.Single(db.OperationsCases);
        Assert.Equal(entry.Id.ToString(), item.Reference);
        item.Status = OperationsCaseStatus.Resolved;
        await db.SaveChangesAsync();
        await Tick(78, due);
        Assert.Single(db.OperationsCases);
        db.Add(new LabDecision { BankId = bank, Step = "Takeover", ItemId = entry.Id, Key = "take" });
        entry.Status = AchEntryStatus.Settled;
        flow.Stage = "Awaiting RDFI";
        await db.SaveChangesAsync();
        await Tick(79, due);
        await Tick(180, due);
        Assert.Single(db.OperationsCases);
        Assert.Empty(db.Set<LabDecision>().Where(d => d.Step == "Recovery"));
        Assert.Empty(db.OutboxMessages);
    }

    [Fact]
    public void ProgressSeparatesSettlementPostingAndFutureWork()
    {
        var wire = new WireTransfer { SenderName = "A", ReceiverName = "B", BeneficiaryAccountNumber = "123",
            Status = WireStatus.Settled };
        Assert.True(DayPayment.Wire(wire, true, true, true, false).Blocked);
        Assert.True(DayPayment.Wire(wire, true, false, true, true).Blocked);
        Assert.False(DayPayment.Wire(wire, true, true, true, true).Blocked);
        var today = new DateOnly(2026, 6, 9);
        var ach = new AchEntry { EffectiveEntryDate = today.AddDays(1), Status = AchEntryStatus.Batched };
        ach.TransactionCode = AchTransactionCode.CheckingCredit;
        ach.Amount = 125;
        Assert.Equal(125m, DayPayment.Ach(ach, null, today).ExpectedHold);
        Assert.Contains("2026-06-10", DayPayment.Ach(ach, null, today).Explanation);
        ach.Status = AchEntryStatus.Posted;
        Assert.Equal(0m, DayPayment.Ach(ach, null, today).ExpectedHold);
        Assert.True(DayPayment.Ach(ach, null, today).Blocked);
        var flow = new AchFlow { Accepted = DateTimeOffset.UtcNow, Settled = DateTimeOffset.UtcNow, Posted = DateTimeOffset.UtcNow };
        Assert.False(DayPayment.Ach(ach, flow, today).Blocked);
    }

    [Fact]
    public async Task FollowUpSurvivesRolloverAndWaitsForPostingAndCaseResolution()
    {
        await using var db = Database();
        var a = Bank("101000019");
        var b = Bank("103000648");
        var day = new DateOnly(2026, 6, 9);
        var now = DateTimeOffset.UtcNow;
        var profile = new LabProfile { BankId = a.Id, State = "Draining", Operations = 2, Rail = "Mixed" };
        var wire = new WireTransfer { BankId = a.Id, SenderBankId = a.Id, ReceiverBankId = b.Id, SenderName = "A",
            ReceiverName = "B", BeneficiaryAccountNumber = "123", Status = WireStatus.SentToFed };
        db.AddRange(a, b, profile, wire,
            new LabDecision { BankId = a.Id, Day = day, Step = "Generate", ItemId = wire.Id, Rail = "Fedwire", Key = "generated" },
            new LabDecision { BankId = a.Id, Day = day, Step = "Close due", Key = "budget:20260609" });
        await db.SaveChangesAsync();
        async Task Tick()
        {
            db.ChangeTracker.Clear();
            now = now.AddMinutes(2);
            var tick = new LabTick(db, await db.Set<LabProfile>().SingleAsync(), now, day.AddDays(1), default);
            if (await tick.CheckBooks()) await tick.Run();
            await db.SaveChangesAsync();
        }
        var busy = await BankReportJobService.QueueBankDayAsync(db, a.Id, BankReportKind.EndOfDayClose, now, default);
        await db.SaveChangesAsync();
        await Tick();
        Assert.Single(db.BankReportRuns);
        var prior = db.BankReportRuns.Single(x => x.Id == busy!.Id);
        prior.CompletedAt = now;
        prior.Status = ReportRunStatus.Succeeded;
        await db.SaveChangesAsync();
        await Tick();
        var budget = db.BankReportRuns.Single(r => r.Id != prior.Id);
        budget.Status = ReportRunStatus.Succeeded;
        budget.CompletedAt = now;
        budget.ReportJson = "original";
        await db.SaveChangesAsync();
        await Tick();
        Assert.Equal(2, db.BankReportRuns.Count());
        Assert.Empty((await BankDayReader.ReadAsync(db, b.Id, day, day, default)).Items);
        var outgoing = await db.WireTransfers.SingleAsync();
        outgoing.Status = WireStatus.Settled;
        var journal = Guid.NewGuid();
        db.AddRange(new WireEvent { WireTransferId = wire.Id, EventType = "AcceptedByFed", Description = "accepted" },
            new FedSettlement { CorrelationId = wire.CorrelationId, StatusCode = "ACSC", Imad = "1", Omad = "2" },
            new LedgerEntry { WireTransferId = wire.Id, JournalId = journal, AccountCode = "1", AccountName = "A", Description = "Debit", Debit = 10 },
            new LedgerEntry { WireTransferId = wire.Id, JournalId = journal, AccountCode = "2", AccountName = "B", Description = "Credit", Credit = 10 });
        await db.SaveChangesAsync();
        await Tick();
        Assert.Equal(2, db.BankReportRuns.Count());
        db.AddRange(new WireTransfer { BankId = b.Id, Direction = WireDirection.Incoming, SenderBankId = a.Id,
            ReceiverBankId = b.Id, CorrelationId = wire.CorrelationId, Status = WireStatus.Completed, SenderName = "A",
            ReceiverName = "B", BeneficiaryAccountNumber = "123" },
            new OperationsCase { BankId = a.Id, Reference = wire.Id.ToString(), Rail = "Fedwire", CaseType = "Review", Summary = "Review" });
        await db.SaveChangesAsync();
        await Tick();
        Assert.Equal(2, db.BankReportRuns.Count());
        (await db.OperationsCases.SingleAsync()).Status = OperationsCaseStatus.Resolved;
        await db.SaveChangesAsync();
        await Tick();
        await Tick();
        Assert.Equal(3, db.BankReportRuns.Count());
        Assert.Equal(day, db.Set<LabDecision>().Single(x => x.Step == "Follow-up").Day);
        Assert.Equal("original", db.BankReportRuns.Single(x => x.Id == budget.Id).ReportJson);
    }

    [Fact]
    public async Task ResidualHoldQuarantinesRejectedDay()
    {
        await using var db = Database();
        var a = Bank("101000019");
        a.Customers.Single().Accounts.Single().HeldBalance = 1;
        var p = new LabProfile { BankId = a.Id, Operations = 2, State = "Draining", Rail = "Mixed" };
        db.AddRange(a, p, new WireTransfer { BankId = a.Id, Status = WireStatus.Rejected,
            SenderName = "A", ReceiverName = "B", BeneficiaryAccountNumber = "123" });
        await db.SaveChangesAsync();
        Assert.False(await new LabTick(db, p, DateTimeOffset.UtcNow, new(2026, 6, 9), default).CheckBooks());
        Assert.Equal("Quarantined", p.State);
        Assert.Empty(db.BankReportRuns);
    }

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
