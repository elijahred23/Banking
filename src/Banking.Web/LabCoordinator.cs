using System.Data;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Banking.Domain.LabPolicy;

namespace Banking.Web;

internal sealed class LabCoordinator(IServiceScopeFactory scopes, ILogger<LabCoordinator> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<BankingDbContext>>();
                await using var probe = await factory.CreateDbContextAsync(token);
                var banks = await LabLease.Due(probe, DateTimeOffset.UtcNow).Select(x => x.BankId).ToArrayAsync(token);
                foreach (var bank in banks)
                {
                    var owner = Guid.NewGuid();
                    try
                    {
                        if (!await LabLease.ClaimAsync(probe, bank, owner, token)) continue;
                        await probe.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                        {
                            await using var db = await factory.CreateDbContextAsync(token);
                            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                            var p = await db.Set<LabProfile>().SingleAsync(x => x.BankId == bank, token);
                            var now = DateTimeOffset.UtcNow;
                            if (p.Owner != owner || p.Lease <= now || p.State is not ("Running" or "Draining")) return;
                            var clock = await db.SimulationStates.SingleAsync(x => x.Name == "default", token);
                            var date = DateOnly.FromDateTime(clock.CurrentUtc.UtcDateTime);
                            var tick = new LabTick(db, p, now, date, token, scope.ServiceProvider.GetRequiredService<FedFundsTradeService>());
                            if (await tick.CheckBooks()) await tick.Run();
                            if (p.ClockUntil > clock.CurrentUtc && p.State == "Running")
                                await LabClock.TryAdvance(db, p, clock, now, token);
                            p.Revision = Guid.NewGuid();
                            p.Failures = 0;
                            p.Owner = null;
                            p.Lease = null;
                            p.Due = now.AddSeconds(p.Seconds);
                            await db.SaveChangesAsync(token);
                            await tx.CommitAsync(token);
                        });
                    }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        log.LogError(ex, "Lab tick failed for {Bank}", bank);
                        await using var failed = await factory.CreateDbContextAsync(token);
                        var profile = await failed.Set<LabProfile>().SingleOrDefaultAsync(x => x.BankId == bank && x.Owner == owner, token);
                        if (profile == null) continue;
                        var retry = ex is TimeoutException or Microsoft.Data.SqlClient.SqlException { Number: 1205 or -2 };
                        var attempt = ++profile.Failures;
                        var before = profile.State;
                        if (!retry || attempt > profile.RetryLimit) profile.State = "Quarantined";
                        var at = DateTimeOffset.UtcNow;
                        profile.Due = at.AddSeconds(5 * Math.Pow(2, attempt));
                        profile.Revision = Guid.NewGuid();
                        profile.Owner = null;
                        profile.Lease = null;
                        failed.Add(new LabDecision { BankId = bank, Actor = Operations, Key = $"failure:{owner}",
                            Step = profile.State == "Quarantined" ? "Quarantine" : "Retry", Attempt = attempt,
                            Before = before, After = profile.State, At = at, Day = profile.Day ?? DateOnly.FromDateTime(at.UtcDateTime),
                            Rail = profile.Rail, Reason = $"{ex.GetType().Name}. Inspect coordinator logs before restarting." });
                        await failed.SaveChangesAsync(token);
                    }
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                log.LogError(ex, "Unable to poll lab profiles");
            }
        }
    }
}

internal sealed class LabTick(BankingDbContext db, LabProfile p, DateTimeOffset now, DateOnly date, CancellationToken token,
    FedFundsTradeService? treasury = null)
{
    private readonly Guid bank = p.BankId;
    private IQueryable<LabDecision> History => db.Set<LabDecision>().Where(x => x.BankId == bank);

    private async Task<bool> Record(string step, string actor, string reason, string key, Guid? id = null,
        Guid? correlation = null, string before = "", string after = "", decimal amount = 0, string rail = "Fedwire")
    {
        if (await History.AnyAsync(x => x.Key == key, token)) return false;
        db.Add(new LabDecision { BankId = bank, Key = key, Actor = actor, Step = step, Reason = reason,
            At = now, Day = date, ItemId = id, Correlation = correlation, Before = before, After = after,
            Amount = amount, Rail = rail });
        return true;
    }

    public async Task<bool> CheckBooks()
    {
        if (p.Operations != Automatic || await History.AnyAsync(x => x.Step == "Reconcile"
            && x.After == "Balanced" && x.At > now.AddMinutes(-1), token)) return true;
        var result = await PaymentReconciliationService.ReconcileAsync(db, bank, token);
        var missing = result.SettledWiresWithoutJournals + result.SettledAchWithoutJournals;
        var mismatch = result.UnbalancedJournals + result.HoldMismatches + missing > 0;
        var reason = $"Unbalanced journals {result.UnbalancedJournals}, hold mismatches {result.HoldMismatches}, missing journals {missing}, pending outbox {result.PendingOutboxMessages}, dead letters {result.DeadLetterMessages}.";
        if (mismatch)
        {
            var finding = result.Findings.FirstOrDefault();
            var reference = finding?.ItemId.ToString() ?? bank.ToString();
            if (!await db.OperationsCases.AnyAsync(x => x.BankId == bank && x.Reference == reference
                && x.CaseType == "AutomationAccounting" && x.Status != OperationsCaseStatus.Resolved, token))
                db.OperationsCases.Add(new OperationsCase { BankId = bank, Rail = p.Rail, Reference = reference,
                    Summary = reason, CaseType = "AutomationAccounting", Notes = finding?.Explanation,
                    Severity = OperationsCaseSeverity.Critical, DueDate = now.AddHours(1) });
            p.State = "Quarantined";
        }
        await Record("Reconcile", Operations, reason, $"books:{now.UtcTicks}", after: mismatch ? "Quarantined" : "Balanced", rail: p.Rail);
        return !mismatch;
    }

    public async Task Run()
    {
        if (p.State is not ("Running" or "Draining")) return;
        var conflicts = Array.Empty<Guid>();
        if (p.Network != Manual)
        {
            var check = await LabRoster.ReconcileAsync(db, p.Network == Automatic, token);
            conflicts = check.Conflicts.ToArray();
            var action = p.Network == Automatic ? "Provisioned" : "Propose provisioning";
            await Record(p.Network == Suggest ? "Suggest roster" : "Roster", "lab:v1:network",
                $"{action} {check.Missing} missing seed participants. Excluded {conflicts.Length} conflicting identities.",
                $"network:{date:yyyyMMdd}:{p.Network}:{check.Missing}:{conflicts.Length}", rail: "Shared");
        }
        var owned = History.Where(x => x.Step == "Takeover").Select(x => x.ItemId);
        if (p.Operations != Manual)
            await LabRecovery.ReviewAsync(db, p, now, date, token);
        var generated = History.Where(x => x.Step == "Generate");
        var roster = db.Set<LabProfile>().Where(x => !conflicts.Contains(x.BankId) && x.Network == Automatic && x.Operations == Automatic
            && (x.State == "Running" || x.State == "Draining")).Select(x => x.BankId);
        var wires = db.WireTransfers.Where(x => x.BankId == bank && (x.Rail == PaymentRail.Fedwire || x.Rail == PaymentRail.FedNow));
        var items = await wires.Where(x => !owned.Contains(x.Id) &&
            (x.Direction == WireDirection.Incoming || x.CreatedBy == Maker || p.HumanSince != null && x.CreatedDate >= p.HumanSince) &&
            (x.Status == WireStatus.PendingApproval || x.Status == WireStatus.PendingComplianceReview
             || x.Status == WireStatus.Received)).ToListAsync(token);
        var releases = History.Where(x => x.Day == date && x.Step == "Release");
        var count = await releases.CountAsync(token);
        var value = await releases.SumAsync(x => x.Amount, token);
        foreach (var wire in items.OrderBy(x => x.CreatedDate))
        {
            var id = wire.Id;
            var correlation = wire.CorrelationId;
            var before = wire.Status.ToString();
            if (wire.Direction == WireDirection.Incoming)
            {
                if (wire.Rail != PaymentRail.Fedwire || p.Operations == Manual || wire.Status != WireStatus.Received ||
                    !await db.Set<LabDecision>().AnyAsync(x => x.BankId == wire.SenderBankId
                        && x.Step == "Generate" && x.Correlation == correlation && x.Rail == "Fedwire", token)) continue;
                if (p.Operations == Suggest)
                    await Record("Suggest", Operations, "Check settlement and post beneficiary", $"post?:{id}", id, correlation);
                else if (!await History.AnyAsync(x => x.Key == $"post:{id}", token))
                {
                    var error = await IncomingWirePostingService.PrepareAsync(db, bank, id, Operations, token);
                    await Record(error == null ? "Post" : "Investigate", Operations, error ?? "Final settlement verified",
                        $"post:{id}", id, correlation, before, wire.Status.ToString());
                    if (error != null) Investigate(wire, error);
                }
                continue;
            }
            if (wire.CreatedBy != Maker && p.State != "Running") continue;
            var creation = await generated.SingleOrDefaultAsync(x => x.ItemId == id, token);
            if (!Eligible(p, wire, creation != null)) continue;
            if (wire.Status == WireStatus.PendingComplianceReview && p.Compliance != Manual)
            {
                var clear = Screen(wire, creation);
                var reason = clear == null ? "Unrecognized screening evidence. Officer review required."
                    : clear.Value ? "False positive fixture v1" : "Confirmed match fixture v1";
                if (p.Compliance == Suggest)
                    await Record("Suggest", Compliance, reason, $"screen?:{id}", id, correlation, rail: wire.Rail.ToString());
                else if (clear == null)
                {
                    if (await Record("Investigate", Compliance, reason, $"unknown:{id}", id, correlation))
                        Investigate(wire, reason);
                }
                else
                {
                    LabWireCommands.Compliance(db, bank, wire, Compliance, clear.Value, reason);
                    await Record("Screen", Compliance, reason, $"screen:{id}", id, correlation, before, wire.Status.ToString(), rail: wire.Rail.ToString());
                }
            }
            if (wire.Status == WireStatus.PendingApproval && (p.Approver == Manual || p.Network != Automatic))
                await Record("Wait", Approver, "Manual approval or network authorization required", $"manual:{id}", id, correlation, rail: wire.Rail.ToString());
            if (p.Network != Automatic || conflicts.Contains(bank) || wire.Status != WireStatus.PendingApproval || p.Approver == Manual
                || p.Rail != "Fedwire" && creation == null) continue;
            var source = await db.Accounts.Include(x => x.Customer).ThenInclude(x => x.Bank)
                .SingleOrDefaultAsync(x => x.Id == wire.FromAccountId && x.Customer.BankId == bank, token);
            var receiver = await db.Banks.SingleOrDefaultAsync(x => x.Id == wire.ReceiverBankId, token);
            if (receiver == null || !CanReceive(receiver, wire.Rail) || source == null || !AccountAvailabilityPolicy.CanDebit(source, wire.Amount)
                || !CanSend(source.Customer.Bank, wire.Amount, wire.Rail)
                || wire.Amount > 250 || !Fits(p, count, value, wire.Amount)
                || !await roster.ContainsAsync(wire.ReceiverBankId, token)
                || !await db.Accounts.AnyAsync(x => x.Customer.BankId == wire.ReceiverBankId &&
                    x.AccountNumber == wire.BeneficiaryAccountNumber && x.Status == AccountStatus.Open, token))
            {
                await Record("Wait", Approver, "Check participant, account, liquidity or release limits", $"wait:{date:yyyyMMdd}:{id}", id, correlation, rail: wire.Rail.ToString());
                continue;
            }
            if (p.Approver == Suggest)
            {
                await Record("Suggest", Approver, "Release wire", $"release?:{id}", id, correlation, rail: wire.Rail.ToString());
                continue;
            }
            LabWireCommands.Approval(db, bank, wire, Approver, true, "Independent review");
            await Record("Release", Approver, "Account, route and budget checked", $"release:{id}", id, correlation,
                before, wire.Status.ToString(), wire.Amount, wire.Rail.ToString());
            count++;
            value += wire.Amount;
        }

        if (p.Network == Automatic && !conflicts.Contains(bank) && p.Approver != Manual)
        {
            var exposure = await db.AchEntries.Where(x => x.OriginatingBankId == bank &&
                (x.Status == AchEntryStatus.Entered || x.Status == AchEntryStatus.Validated ||
                 x.Status == AchEntryStatus.Batched || x.Status == AchEntryStatus.SentToOperator) &&
                (x.TransactionCode == AchTransactionCode.CheckingCredit || x.TransactionCode == AchTransactionCode.SavingsCredit))
                .SumAsync(x => x.Amount, token);
            var entries = await db.AchEntries.Include(x => x.OriginatingAccount).Include(x => x.OriginatingBank)
                .Where(x => x.OriginatingBankId == bank && x.CreatedBy == Maker && !owned.Contains(x.Id)
                    && x.Status == AchEntryStatus.PendingApproval && generated.Any(g => g.ItemId == x.Id)).ToListAsync(token);
            foreach (var entry in entries)
            {
                var id = entry.Id;
                if (!Fits(p, count, value, entry.Amount) || !AccountAvailabilityPolicy.CanDebit(entry.OriginatingAccount, entry.Amount)
                    || exposure + entry.Amount > entry.OriginatingBank.AchExposureLimit || AchRules.Validate(entry, date).Count != 0
                    || entry.ReceivingBankId is not Guid receiver || !await roster.ContainsAsync(receiver, token))
                {
                    await Record("Wait", Approver, "Check ACH date, route, exposure and funds", $"wait:{date:yyyyMMdd}:{id}", id, rail: "ACH");
                    continue;
                }
                if (p.Approver == Suggest)
                {
                    await Record("Suggest", Approver, "Release ACH", $"release?:{id}", id, rail: "ACH");
                    continue;
                }
                exposure += entry.Amount;
                entry.ApprovedBy = Approver;
                entry.ApprovedDate = now;
                entry.Status = AchEntryStatus.Entered;
                db.OutboxMessages.Add(Outbox.Message(Queues.AchEntryCreated, new AchEntryCreated(id), bank));
                await Record("Release", Approver, "Independent ACH review", $"release:{id}", id, id,
                    "PendingApproval", "Entered", entry.Amount, "ACH");
                count++;
                value += entry.Amount;
            }
        }

        if (p.Rail == "Mixed" && p.Operations == Automatic && !conflicts.Contains(bank))
            await ReviewBankDayExceptions();
        if (p.State != "Running" || p.Maker == Manual) return;
        if (p.Day != date)
        {
            if (p.Day != null && (!p.Continuous || p.Day > date)) { p.State = "Draining"; return; }
            p.Day = date;
        }
        if (p.Continuous && !AchBusinessCalendar.IsBankingDay(date))
        {
            await Record("Wait", Maker, "Next banking date required", $"calendar:{date:yyyyMMdd}", rail: p.Rail);
            return;
        }
        if (p.Rail == "Mixed" && !await db.Banks.AnyAsync(x => x.Id == bank && x.CountryCode == "US", token))
        {
            await Record("Phase", Operations, "Observer only. Domestic payment rails unavailable.",
                $"phase:{date:yyyyMMdd}:3", rail: "Shared");
            return;
        }
        var reporting = p.Rail == "Mixed" && p.Operations == Automatic && !conflicts.Contains(bank);
        if (reporting) await QueueReport(BankReportKind.LiquidityForecast);
        await TreasuryDay(conflicts);
        var today = generated.Where(x => x.Day == date);
        var slot = await today.CountAsync(token);
        var used = await today.SumAsync(x => x.Amount, token);
        if (slot >= p.DailyCount || used >= p.DailyValue)
        {
            if (p.Operations == Automatic)
            {
                await Record("Phase", Operations, StudioDayPolicy.Phases[3].Title, $"phase:{date:yyyyMMdd}:3", rail: p.Rail);
                await Summarize(today);
                if (reporting)
                {
                    await QueueReport(BankReportKind.SettlementReconciliation);
                    await QueueReport(BankReportKind.EndOfDayClose);
                }
            }
            if (!p.Continuous) p.State = "Draining";
            return;
        }
        var phase = Math.Min(2, slot * 3 / p.DailyCount);
        if (p.Operations == Automatic)
            await Record("Phase", Operations, StudioDayPolicy.Phases[phase].Title, $"phase:{date:yyyyMMdd}:{phase}", rail: p.Rail);
        var key = $"slot:{date:yyyyMMdd}:{slot}";
        async Task Wait(string reason) => await Record("Wait", Maker, reason, key + ":" + reason, rail: p.Rail);
        if (p.Network != Automatic || !await roster.AnyAsync(x => x != bank, token))
        {
            await Wait("Awaiting network and receiving operations grants on another running bank");
            return;
        }
        var pending = await wires.CountAsync(x => (x.CreatedBy == Maker || x.CreatedBy == WireTraffic.Maker)
            && x.Status != WireStatus.Settled && x.Status != WireStatus.Rejected && x.Status != WireStatus.Returned, token);
        pending += await db.AchEntries.CountAsync(x => x.OriginatingBankId == bank && x.CreatedBy == Maker
            && x.Status != AchEntryStatus.Posted && x.Status != AchEntryStatus.Returned
            && x.Status != AchEntryStatus.NocReceived && x.Status != AchEntryStatus.Rejected, token);
        if (pending >= p.Pending) { await Wait("Pending limit reached"); return; }
        if (p.Operations != Automatic || conflicts.Contains(bank))
        {
            await Wait("Check local identity and operations participation");
            return;
        }
        var accounts = await db.Accounts.Include(x => x.Customer).ThenInclude(x => x.Bank)
            .Where(x => roster.Contains(x.Customer.BankId) && x.Customer.Bank.CountryCode == "US" && x.Status == AccountStatus.Open)
            .OrderBy(x => x.Id).ToListAsync(token);
        var rail = p.Rail == "Mixed" ? BankDayRail(slot) : p.Rail;
        if (p.Rail == "Mixed" && rail == "ACH" &&
            (!accounts.Any(x => x.Customer.BankId == bank &&
                x.AccountNumber == TrafficPopulation.AccountNumber(x.Customer.Bank.RoutingNumber, 1))
            || !accounts.Any(x => x.Customer.BankId != bank && TrafficPopulation.IsPersonChecking(x))))
        {
            await Record("Route", Maker, "No seeded payroll pair. Using Fedwire for this slot.",
                key + ":payroll", rail: "ACH");
            rail = "Fedwire";
        }
        var ach = rail == "ACH";
        var wireRail = rail == "FedNow" ? PaymentRail.FedNow : PaymentRail.Fedwire;
        var sources = accounts.Where(x => x.Customer.BankId == bank && (ach
            ? x.AccountNumber == TrafficPopulation.AccountNumber(x.Customer.Bank.RoutingNumber, 1)
            : WireTraffic.Amount(x) >= 1 && CanSend(x.Customer.Bank, WireTraffic.Amount(x), wireRail))).ToList();
        var targets = accounts.Where(x => x.Customer.BankId != bank && (ach ? TrafficPopulation.IsPersonChecking(x) : CanReceive(x.Customer.Bank, wireRail))).ToList();
        if (sources.Count == 0 || targets.Count == 0) { await Wait("No eligible funded route"); return; }
        var random = new Random(unchecked(p.Seed + date.DayNumber * 31 + slot));
        var from = sources[random.Next(sources.Count)];
        var to = targets[random.Next(targets.Count)];
        var fixture = p.Rail == "Mixed"
            ? BankDayFixture(rail, slot, date, p.Scenario == "Exceptions")
            : Fixture(p.Scenario, slot);
        if (p.Maker == Suggest)
        {
            await Record("Suggest", Maker, ach ? "Submit payroll" : $"Submit {fixture}", key + "?", rail: p.Rail);
            return;
        }
        if (ach)
        {
            var entry = AchTraffic.CreateRun(from, [to], AchTrafficMode.Payroll, date, now, random).SingleOrDefault();
            if (entry == null || !Fits(p, slot, used, entry.Amount)) { await Wait("Payroll funding or daily budget insufficient"); return; }
            entry.CreatedBy = Maker;
            entry.Scenario = fixture switch { "Return" => AchProcessingScenario.AccountClosed,
                "Correction" => AchProcessingScenario.NocCorrectedAccount, "FileReject" => AchProcessingScenario.MalformedFile,
                _ => AchProcessingScenario.Standard };
            db.Add(entry);
            await Record("Generate", Maker, entry.Scenario.ToString(), key, entry.Id, entry.Id, "", "PendingApproval", entry.Amount, "ACH");
        }
        else
        {
            var incident = StudioDayPolicy.Incident("Wire", fixture);
            var scenario = incident?.WireScenario is StudioWireScenario fault
                ? StudioPolicy.Scenario(fault) : ProcessingScenario.PendingThenAccepted;
            var wire = WireTraffic.Create(from, to, now, random, rail: wireRail, scenario: scenario,
                complianceReview: fixture is "Confirmed" or "FalsePositive");
            if (!Fits(p, slot, used, wire.Amount)) { await Wait("Daily value limit reached"); return; }
            wire.CreatedBy = Maker;
            wire.CustomerReference = $"LAB{wire.Id:N}";
            LabWireCommands.Submit(db, bank, wire, from, from.Customer.Bank, to.Customer.Bank);
            await Record("Generate", Maker, fixture, key, wire.Id, wire.CorrelationId, "", "PendingApproval", wire.Amount, rail);
        }
    }

    private async Task QueueReport(BankReportKind kind)
    {
        var key = $"report:{date:yyyyMMdd}:{kind}";
        if (await History.AnyAsync(x => x.Key == key, token)) return;
        var run = await BankReportJobService.QueueBankDayAsync(db, bank, kind, now, token);
        if (run == null)
        {
            await Record("Wait", Operations, $"Previous {kind} report still active.", key + ":busy", rail: "Reports");
            return;
        }
        await Record("Report", Operations, $"{run.TaskName} requested for lab date {date:yyyy-MM-dd}.",
            key, run.Id, after: "Queued", rail: "Reports");
    }

    private async Task ReviewBankDayExceptions()
    {
        var enrolled = History.Where(x => x.Step == "Generate" && x.Rail == "ACH").Select(x => x.ItemId);
        var excluded = History.Where(x => x.Step == "Takeover" || x.Step == "ACH review").Select(x => x.ItemId);
        var entries = await db.AchEntries.Where(x => x.OriginatingBankId == bank && x.CreatedBy == Maker
            && enrolled.Contains(x.Id) && !excluded.Contains(x.Id)
            && (x.Status == AchEntryStatus.Returned || x.Status == AchEntryStatus.NocReceived
                || x.Status == AchEntryStatus.Rejected)).Select(x => new { x.Id, x.Status }).Take(20).ToListAsync(token);
        foreach (var entry in entries)
            await OpenReview("ACH", entry.Id, entry.Status.ToString(),
                entry.Status == AchEntryStatus.NocReceived ? "Verify the correction before using new account details."
                    : "Review the reason and posting history before resubmission.");

        var loans = await db.FedFundsTrades.Where(t => t.CreatedBy == Maker &&
            (t.LenderBankId == bank && t.Status == FedFundsTradeStatus.FundingException
            || t.BorrowerBankId == bank && t.Status == FedFundsTradeStatus.Overdue)
            && !History.Any(x => x.ItemId == t.Id && x.Step == "FedFunds review"))
            .Select(t => new { t.Id, t.Status }).Take(20).ToListAsync(token);
        foreach (var loan in loans)
            await OpenReview("FedFunds", loan.Id, loan.Status.ToString(),
                "Check available liquidity and the failed obligation before retrying.");
    }

    private async Task OpenReview(string rail, Guid id, string status, string action)
    {
        var summary = $"{status}. {action}";
        if (!await Record($"{rail} review", Operations, summary, $"review:{rail}:{id}", id,
            after: status, rail: rail)) return;
        db.OperationsCases.Add(new OperationsCase
        {
            BankId = bank, Rail = rail, Reference = id.ToString(), CaseType = "BankDayReview",
            Severity = rail == "FedFunds" ? OperationsCaseSeverity.High : OperationsCaseSeverity.Medium,
            Summary = summary, DueDate = now.AddHours(1)
        });
    }

    internal async Task TreasuryDay(Guid[] conflicts)
    {
        if (!BankDayEnabled(p) || conflicts.Contains(bank) || treasury == null) return;
        var key = $"overnight:{date:yyyyMMdd}";
        if (await History.AnyAsync(x => x.Key == key, token)) return;
        var clock = await db.SimulationStates.SingleAsync(x => x.Name == "default", token);
        var profiles = await db.Set<LabProfile>().Where(x => x.Rail == "Mixed").ToListAsync(token);
        var participants = profiles.Where(BankDayEnabled).Select(x => x.BankId).Except(conflicts).ToArray();
        var desks = await db.Banks.Where(x => participants.Contains(x.Id) && x.CountryCode == "US"
            && x.FedParticipantId.Trim() != "").OrderBy(x => x.RoutingNumber).ToListAsync(token);
        var lender = desks.FirstOrDefault(x => treasury.DeskRoutes.Contains(x.RoutingNumber));
        if (lender == null || desks.All(x => x.Id != bank) || desks.Count < 2)
        {
            await Record("Wait", Maker, "Need two US participants including an enabled desk such as Central Oklahoma Bank.", key + ":peers", rail: "FedFunds");
            return;
        }

        // A stable lender keeps the exercise from creating circular borrowing.
        if (bank == lender.Id)
        {
            foreach (var peer in desks.Where(x => x.Id != bank))
            {
                if (await db.FedFundsCreditLines.AnyAsync(x => x.LenderBankId == bank && x.BorrowerBankId == peer.Id, token))
                    continue;
                db.FedFundsCreditLines.Add(new FedFundsCreditLine { LenderBankId = bank, BorrowerBankId = peer.Id,
                    ApprovedLimit = FedFundsMarket.Minimum, IsActive = true });
                await Record("Credit line", Approver, $"Opened a simulated overnight line for {peer.Name}.",
                    $"line:{peer.Id}", amount: FedFundsMarket.Minimum, rail: "FedFunds");
            }
            return;
        }
        var offer = (await treasury.OffersAsync(db, bank, FedFundsMarket.Minimum, clock.CurrentUtc, token))
            .SingleOrDefault(x => x.Borrow && x.BankId == lender.Id);
        if (offer is not { Eligible: true })
        {
            var reason = offer?.Blocker ?? "Lender desk disabled";
            await Record("Wait", Maker, $"{lender.Name} - {reason}", key + ":" + reason, rail: "FedFunds");
            return;
        }
        var id = await treasury.SubmitLabBorrowingAsync(db, bank, offer, token);
        await Record("Borrow", Maker, $"Overnight from {lender.Name} at {offer.Rate}% pending desk review.",
            key, id, after: "PendingApprovals", amount: FedFundsMarket.Minimum, rail: "FedFunds");
        await Record("Approve loan", Approver, "Local approval only. Funding requires desk review and settlement.",
            key + ":approval", id, rail: "FedFunds");
    }

    private async Task Summarize(IQueryable<LabDecision> today)
    {
        foreach (var rail in await today.Select(x => x.Rail).Distinct().ToListAsync(token))
        {
            var ids = today.Where(x => x.Rail == rail).Select(x => x.ItemId);
            var statuses = rail == "ACH"
                ? (await db.AchEntries.Where(x => x.OriginatingBankId == bank && ids.Contains(x.Id))
                    .Select(x => x.Status).ToListAsync(token)).Select(x => x.ToString()).ToList()
                : (await db.WireTransfers.Where(x => x.BankId == bank && ids.Contains(x.Id))
                    .Select(x => x.Status).ToListAsync(token)).Select(x => x.ToString()).ToList();
            var released = await History.CountAsync(x => x.Step == "Release" && ids.Contains(x.ItemId), token);
            var unresolved = statuses.Count(x => x is not ("Rejected" or "Posted" or "Returned" or "Settled" or "NocReceived"));
            var retried = await History.CountAsync(x => x.Step == "Replay" && ids.Contains(x.ItemId), token);
            var reason = $"Retried {retried}, generated {statuses.Count}, approved {released}, unresolved {unresolved}. " +
                string.Join(", ", statuses.GroupBy(x => x).OrderBy(x => x.Key).Select(x => $"{x.Key} {x.Count()}"));
            await Record("Close snapshot", Operations, reason, $"close:{date:yyyyMMdd}:{rail}", rail: rail);
        }
    }

    private void Investigate(WireTransfer wire, string reason) => db.OperationsCases.Add(new OperationsCase
    {
        BankId = bank, Rail = wire.Rail.ToString(), CaseType = "AutomationReview", Reference = wire.Id.ToString(),
        Summary = reason, DueDate = now.AddHours(1)
    });
}
