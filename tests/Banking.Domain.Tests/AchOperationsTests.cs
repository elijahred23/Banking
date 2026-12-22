using System.Security.Claims;
using Banking.Web.Controllers;
using Banking.Web.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Banking.Domain.Tests;

public class AchOperationsTests
{
    [Theory]
    [InlineData("2026-10-26T14:29Z", "Morning", "2026-10-26T17:00Z")]
    [InlineData("2026-10-26T14:31Z", "Afternoon", "2026-10-26T21:00Z")]
    [InlineData("2026-12-21T20:30Z", "Evening", "2026-12-21T23:00Z")]
    [InlineData("2026-12-24T23:00Z", "Standard", "2026-12-28T13:30Z")]
    [InlineData("2026-12-26T13:00Z", "Standard", "2026-12-28T13:30Z")]
    public void Schedule_respects_eastern_time_and_holidays(string instant, string name, string time)
    {
        var now = DateTimeOffset.Parse(instant);
        var choice = AchSchedule.Select(now, AchSchedule.Day(now), 25, true);
        Assert.Equal(name, choice.Window);
        Assert.Equal(DateTimeOffset.Parse(time), choice.Settlement);
        Assert.True(choice.Distribution < choice.Settlement);
    }

    [Fact]
    public void Limits_effective_date_and_company_eligibility_apply_independently()
    {
        var day = new DateOnly(2027, 9, 16);
        var now = AchSchedule.At(day, new(9, 0));
        Assert.Equal("Morning", AchSchedule.Select(now, day, 1000000, true).Window);
        Assert.Equal("Standard", AchSchedule.Select(now, day, 1000000.01m, true).Window);
        Assert.Equal("Standard", AchSchedule.Select(now, day, 1, false).Window);
        Assert.Equal("Standard", AchSchedule.Select(now, day.AddDays(1), 1, true).Window);
        Assert.Equal("Morning", AchSchedule.Select(now.AddDays(1), day.AddDays(1), 10000000, true).Window);
    }

    [Fact]
    public void Import_and_exception_files_preserve_routing_and_trace()
    {
        var day = new DateOnly(2026, 10, 26);
        const string csv = "Company,CompanyId,Name,Routing,Account,Amount,Date\nAcme,ACME,Mary,103000648,00123,12.25,2026-10-26";
        var e = Assert.Single(AchImport.Read(csv, "101000019", day));
        Assert.Equal("00123", e.ReceivingAccountNumber);
        e.TraceNumber = "101000010000001";
        var payload = new NachaFileWriter().Write(new AchFile
        {
            ImmediateOriginRoutingNumber = "101000019",
            ImmediateDestinationRoutingNumber = "091000080",
            Batches = [new AchBatch { CompanyId=e.CompanyId,CompanyName=e.CompanyName,
                BatchNumber=1,SecCode=e.SecCode,EffectiveEntryDate=day,Entries=[e] }]
        });
        Assert.Equal(e.Amount, Assert.Single(AchImport.Read(payload, "101000019", day)).Amount);
        Assert.Throws<FormatException>(() => AchImport.Read(payload, "103000648", day));
        Assert.Throws<FormatException>(() => AchImport.Read(csv + "\ninvalid", "101000019", day));
        foreach (var code in new[] { "R03", "C01" })
        {
            var records = AchDeliveryFile.Exception(e, "101000019", code, code == "C01" ? "9988" : null,
                DateTimeOffset.UtcNow).Split(Environment.NewLine);
            Assert.All(records, x => Assert.Equal(94, x.Length));
            Assert.StartsWith((code == "C01" ? "798" : "799") + code + e.TraceNumber, records[3]);
        }
    }

    [Fact]
    public async Task Managed_debits_require_evidence_and_recheck_limits_after_review()
    {
        await using var db = new BankingDbContext(new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var bank = Guid.NewGuid();
        var account = new Account { AccountNumber = "ABC", Balance = 100 };
        var company = new AchCompany
        {
            BankId = bank,
            CompanyId = "DEMO",
            Name = "Demo",
            AccountId = account.Id,
            Active = true,
            Allowed = "Web",
            PerEntry = 500,
            DailyDebits = 500,
            Rolling = 500,
            ReviewAbove = 80,
            Fee = 1
        };
        db.AchCompanies.Add(company);
        var e = new AchEntry
        {
            OriginatingBankId = bank,
            OriginatingAccount = account,
            OriginatingAccountId = account.Id,
            CompanyId = "DEMO",
            CompanyName = "Demo",
            TransactionCode = AchTransactionCode.CheckingDebit,
            SecCode = AchStandardEntryClass.Web,
            Amount = 50,
            ReceivingAccountNumber = "1234",
            ReceivingRoutingNumber = "103000648",
            EffectiveEntryDate = new(2026, 10, 26)
        };
        await db.SaveChangesAsync();
        var flow = new AchFlow { EntryId = e.Id };
        Assert.Contains("authorization", await AchProcessing.Screen(db, e, flow, default));
        AchControl Rule(string kind) => new()
        {
            BankId = bank,
            CompanyId = "DEMO",
            AccountId = account.Id,
            Kind = kind,
            Routing = e.ReceivingRoutingNumber,
            Target = e.ReceivingAccountNumber,
            Active = true,
            Starts = e.EffectiveEntryDate,
            Expires = e.EffectiveEntryDate,
            Limit = 100
        };
        var rule = Rule("One time");
        db.AchControls.Add(rule);
        await db.SaveChangesAsync();
        Assert.Contains("verification", await AchProcessing.Screen(db, e, flow, default));
        db.AchControls.Add(Rule("Verified"));
        await db.SaveChangesAsync();
        Assert.Null(await AchProcessing.Screen(db, e, flow, default));
        Assert.Equal("Risk review", flow.Stage);
        Assert.Null(rule.UsedBy);
        flow.RiskCleared = true;
        company.DailyDebits = 40;
        Assert.Contains("exposure", await AchProcessing.Screen(db, e, flow, default));
        company.DailyDebits = 100;
        Assert.Null(await AchProcessing.Screen(db, e, flow, default));
        Assert.Equal(e.Id, rule.UsedBy);
        rule.Active = false;
        await db.SaveChangesAsync();
        Assert.Contains("authorization", await AchProcessing.Screen(db, e, flow, default));
    }

    [Fact, Trait("Category", "ExternalIntegration")]
    public async Task Scheduled_processing_keeps_acceptance_distribution_settlement_posting_and_returns_separate()
    {
        if (Environment.GetEnvironmentVariable("BANKING_RUN_EXTERNAL_INTEGRATION") != "1") return;
        var name = $"BankingAchWindowTest_{Guid.NewGuid():N}";
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = $"Server=localhost,11433;Database={name};User Id=sa;Password=YourStrong!Passw0rd;TrustServerCertificate=True"
        }).Build();
        await using var services = new ServiceCollection().AddLogging().AddBankingInfrastructure(config).BuildServiceProvider();
        var factory = services.GetRequiredService<IDbContextFactory<BankingDbContext>>();
        await using var db = factory.CreateDbContext();
        try
        {
            await services.InitializeDatabaseAsync(seed: true);
            var date = new DateOnly(2026, 10, 26);
            async Task SetTime(int hour)
            {
                db.ChangeTracker.Clear();
                (await db.SimulationStates.SingleAsync()).CurrentUtc = AchSchedule.At(date, new(hour, 0));
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
            }
            await SetTime(9);
            var origin = await db.Accounts.Include(x => x.Customer).SingleAsync(x => x.AccountNumber == "123456");
            var receiver = await db.Accounts.Include(x => x.Customer).SingleAsync(x => x.AccountNumber == "654321");
            var id = origin.Customer.BankId;
            var opening = origin.Balance;
            var credit = receiver.Balance;
            db.AchDeskSettings.Add(new() { BankId = id, Timed = true });
            var entries = new[] { "654321", "00000000" }.Select(account => new AchEntry
            {
                OriginatingBankId = id,
                ReceivingBankId = receiver.Customer.BankId,
                OriginatingAccountId = origin.Id,
                CompanyName = "Acme",
                CompanyId = "ACME",
                SecCode = AchStandardEntryClass.Ppd,
                TransactionCode = AchTransactionCode.CheckingCredit,
                Amount = 25,
                EffectiveEntryDate = date,
                ReceivingRoutingNumber = "103000648",
                ReceivingAccountNumber = account,
                ReceiverName = "Mary",
                CreatedBy = "maker",
                ApprovedBy = "approver",
                ApprovedDate = DateTimeOffset.UtcNow,
                Status = AchEntryStatus.Entered
            }).ToList();
            db.AchEntries.AddRange(entries);
            await db.SaveChangesAsync();
            var batch = new AchBatchProcessor(new NachaFileWriter());
            foreach (var e in entries)
            {
                await batch.PrepareAsync(db, id, e.Id, date, default);
                await db.SaveChangesAsync();
            }
            await batch.CloseAsync(db, id, date, default);
            await db.SaveChangesAsync();
            var file = await db.AchFiles.SingleAsync();
            file.Status = "SentToOperator";
            foreach (var e in entries) e.Status = AchEntryStatus.SentToOperator;
            await db.SaveChangesAsync();
            var op = new AchOperator(factory, new NachaFileParser());
            var rdfi = new AchReceivingService(factory);
            var envelope = new AchFileEnvelope(file.Id, id, file.RawNachaPayload);
            await op.Receive(envelope, default);
            await op.Receive(envelope, default);
            var ack = JsonSerializer.Deserialize<AchOperatorResult>((await db.OutboxMessages.SingleAsync(x => x.Queue == Queues.AchInbound)).Payload)!;
            Assert.True(ack.Accepted);
            await op.Acknowledge(ack, default);
            await op.Advance(default);
            Assert.Equal(2, await db.AchFlows.CountAsync(x => x.Stage == "Accepted"));
            Assert.Empty(await db.AchLedgerEntries.ToListAsync());
            AchDeskController Desk(Guid bank) => new(factory)
            {
                ControllerContext = new()
                {
                    HttpContext = new DefaultHttpContext
                    {
                        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("bank_id",bank.ToString()),
                        new Claim(ClaimTypes.Role,"Operations")], "test"))
                    }
                }
            };
            Assert.IsType<NotFoundResult>(await Desk(receiver.Customer.BankId).Distribution(file.Id, default));
            await SetTime(12);
            await op.Advance(default);
            Assert.Equal(2, await db.AchFlows.CountAsync(x => x.Stage == "Distributed"));
            Assert.Empty(await db.ReserveJournals.ToListAsync());
            var delivery = Assert.IsType<FileContentResult>(await Desk(receiver.Customer.BankId).Distribution(file.Id, default));
            Assert.True(new NachaFileParser().Validate(System.Text.Encoding.UTF8.GetString(delivery.FileContents)).IsValid);
            Assert.IsType<NotFoundResult>(await Desk(id).Distribution(file.Id, default));
            await SetTime(13);
            await op.Advance(default);
            await op.Advance(default);
            Assert.Equal(50, (await db.ReserveJournals.SingleAsync()).Amount);
            Assert.Equal(credit, await db.Accounts.Where(x => x.Id == receiver.Id).Select(x => x.Balance).SingleAsync());
            await rdfi.Process(default);
            await rdfi.Process(default);
            var ret = JsonSerializer.Deserialize<AchReturnFile>((await db.OutboxMessages.SingleAsync(x => x.Queue == Queues.AchReturnInbound)).Payload)!;
            await rdfi.ReceiveReturn(ret, default);
            await rdfi.ReceiveReturn(ret, default);
            await SetTime(17);
            await op.Advance(default);
            await op.Advance(default);
            Assert.Equal("R03", (await db.AchReturns.SingleAsync()).ReturnCode);
            foreach (var bank in new[] { id, receiver.Customer.BankId })
            {
                var view = Assert.IsType<ViewResult>(await Desk(bank).Index(date, default));
                var report = Assert.IsType<AchDeskModel>(view.Model);
                Assert.Equal(2, report.Advice.Count);
                Assert.All(report.Advice, x => Assert.True(x.Matched));
                Assert.Equal(bank == id ? -25m : 25m, report.Advice.Sum(x => x.Net));
            }
            Assert.Equal(2, await db.ReserveJournals.CountAsync());
            Assert.Equal(credit + 25, (await db.Accounts.FindAsync(receiver.Id))!.Balance);
            var account = (await db.Accounts.FindAsync(origin.Id))!;
            Assert.Equal(opening - 25, account.Balance);
            Assert.Equal(0, account.HeldBalance);
            Assert.All((await db.AchLedgerEntries.ToListAsync()).GroupBy(x => (x.BankId, x.JournalId)),
                g => Assert.Equal(g.Sum(x => x.Debit), g.Sum(x => x.Credit)));
        }
        finally { await db.Database.EnsureDeletedAsync(); }
    }
}
