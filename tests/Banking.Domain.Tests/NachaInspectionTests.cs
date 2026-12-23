using System.Security.Claims;
using System.Text;
using Banking.Domain;
using Banking.Infrastructure;
using Banking.Web.Controllers;
using Banking.Web.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Banking.Domain.Tests;

public sealed class NachaInspectionTests
{
    [Fact]
    public async Task Inspection_is_bank_scoped_read_only_and_follows_draft_to_exact_saved_file()
    {
        var factory = new Factory(new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var bank = new Bank { Name = "Origin bank", RoutingNumber = "101000019", FedParticipantId = "LAB",
            Bic = "LABBUS33XXX", TownName = "Tulsa", CountryCode = "US" };
        var other = new Bank { Name = "Other bank", RoutingNumber = "103000648", FedParticipantId = "OTHER",
            Bic = "OTHRUS33XXX", TownName = "Tulsa", CountryCode = "US" };
        var batch = new AchBatch { OriginatingBankId = bank.Id, CompanyName = "LAB PAYROLL", CompanyId = "1234567890",
            EffectiveEntryDate = new DateOnly(2026, 7, 6), SecCode = AchStandardEntryClass.Ppd,
            Entries = [new AchEntry { OriginatingBankId = bank.Id, ReceiverName = "Employee",
                ReceivingRoutingNumber = other.RoutingNumber, ReceivingAccountNumber = "654321", Amount = 123.45m,
                TransactionCode = AchTransactionCode.CheckingCredit, Status = AchEntryStatus.Batched }] };
        await using (var db = factory.CreateDbContext())
        {
            db.Banks.AddRange(bank, other); db.AchBatches.Add(batch); await db.SaveChangesAsync();
        }
        var controller = Controller(factory, bank.Id);
        var view = Assert.IsType<ViewResult>(await controller.Explorer(null, default, batch.Id));
        var draft = Assert.IsType<AchNachaSandboxViewModel>(view.Model);
        Assert.Equal(batch.Id, draft.DraftBatchId);
        Assert.Null(draft.FileId);
        Assert.True(new NachaFileParser().Validate(draft.Payload).IsValid);
        var draftDownload = Assert.IsType<FileContentResult>(await controller.DownloadNacha(null, batch.Id, default));
        Assert.StartsWith("NACHA-DRAFT-", draftDownload.FileDownloadName);
        await using (var db = factory.CreateDbContext())
        {
            Assert.Empty(await db.AchFiles.ToListAsync());
            Assert.Null((await db.AchEntries.SingleAsync()).TraceNumber);
            Assert.Equal(AchEntryStatus.Batched, (await db.AchEntries.SingleAsync()).Status);
        }
        var denied = Controller(factory, other.Id);
        Assert.IsType<NotFoundResult>(await denied.Explorer(null, default, batch.Id));
        Assert.IsType<NotFoundResult>(await denied.DownloadNacha(null, batch.Id, default));
        var file = new AchFile { OriginatingBankId = bank.Id, RawNachaPayload = draft.Payload, Status = "Ready" };
        await using (var db = factory.CreateDbContext())
        {
            db.AchFiles.Add(file);
            (await db.AchBatches.SingleAsync()).AchFileId = file.Id;
            await db.SaveChangesAsync();
        }
        var savedView = Assert.IsType<ViewResult>(await controller.Explorer(null, default, batch.Id));
        var saved = Assert.IsType<AchNachaSandboxViewModel>(savedView.Model);
        Assert.Null(saved.DraftBatchId);
        Assert.Equal(file.Id, saved.FileId);
        var download = Assert.IsType<FileContentResult>(await controller.DownloadNacha(null, batch.Id, default));
        Assert.Equal($"NACHA-{file.Id:N}.ach", download.FileDownloadName);
        Assert.Equal(Encoding.UTF8.GetBytes(file.RawNachaPayload), download.FileContents);
        Assert.IsType<NotFoundResult>(await denied.DownloadNacha(file.Id, null, default));
    }

    [Fact]
    public async Task Random_fill_respects_company_account_and_limits_without_queueing()
    {
        var factory = new Factory(new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var bank = new Bank { Name = "Origin", RoutingNumber = "101000019", FedParticipantId = "LAB",
            Bic = "LABBUS33XXX", TownName = "Tulsa", CountryCode = "US" };
        var other = new Bank { Name = "Receiver", RoutingNumber = "103000648", FedParticipantId = "OTHER",
            Bic = "OTHRUS33XXX", TownName = "Tulsa", CountryCode = "US" };
        var account = new Account { Customer = new Customer { BankId = bank.Id, Name = "Lab Co" },
            AccountNumber = "001234", Balance = 5.51m, HeldBalance = 5m };
        await using var db = factory.CreateDbContext();
        db.Banks.AddRange(bank, other);
        db.Accounts.Add(account);
        db.SimulationStates.Add(new SimulationState { Name = "default" });
        db.AchDeskSettings.Add(new AchDeskSetting { BankId = bank.Id, Managed = true });
        db.AchCompanies.Add(new AchCompany { BankId = bank.Id, AccountId = account.Id,
            Name = "Lab Co", CompanyId = "LAB123", Allowed = "PPD", Active = true, Fee = 0.50m, PerEntry = 20m });
        await db.SaveChangesAsync();
        var controller = Controller(factory, bank.Id);
        var result = Assert.IsType<JsonResult>(await controller.RandomFill(AchPaymentPurpose.Payroll, default));
        var sample = System.Text.Json.JsonSerializer.SerializeToElement(result.Value);
        Assert.Equal(account.Id, sample.GetProperty("OriginatingAccountId").GetGuid());
        Assert.Equal("LAB123", sample.GetProperty("CompanyId").GetString());
        Assert.Equal("0.01", sample.GetProperty("Amount").GetString());
        Assert.Equal(other.RoutingNumber, sample.GetProperty("ReceivingRoutingNumber").GetString());
        Assert.IsType<BadRequestObjectResult>(await controller.RandomFill(AchPaymentPurpose.VendorPayment, default));
        Assert.IsType<BadRequestObjectResult>(await controller.RandomFill(AchPaymentPurpose.TaxPaymentEftps, default));
        Assert.Empty(db.AchEntries);
        Assert.Equal(5m, (await db.Accounts.AsNoTracking().SingleAsync()).HeldBalance);
    }

    [Fact]
    public void Random_fill_profiles_follow_standard_ach_rules()
    {
        var profiles = AchEntryProfile.Standard().ToList();
        Assert.Equal(16, profiles.Distinct().Count());
        var date = new DateOnly(2026, 7, 6);
        foreach (var profile in profiles)
        {
            Assert.Equal(1000, profile.SampleLimitCents(200m, null));
            Assert.Equal(25, profile.SampleLimitCents(200m, new AchCompany { PerEntry = 0.25m }));
            Assert.Empty(AchRules.Validate(new AchEntry
            {
                Purpose = profile.Purpose, SecCode = profile.Sec, TransactionCode = profile.Code,
                EffectiveEntryDate = date, Amount = 10m, ReceivingRoutingNumber = "103000648",
                ReceivingAccountNumber = "654321"
            }, date));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task All_permissions_creator_cannot_decide_their_own_ach_entry(bool approve)
    {
        var factory = new Factory(new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var bankId = Guid.NewGuid();
        var entry = new AchEntry { OriginatingBankId = bankId, CreatedBy = "all@103000648",
            Status = AchEntryStatus.PendingApproval, Amount = 9.25m };
        await using var db = factory.CreateDbContext();
        db.Banks.Add(new Bank { Id = bankId, Name = "Origin", RoutingNumber = "103000648",
            FedParticipantId = "LAB", Bic = "LABBUS33XXX", TownName = "Tulsa", CountryCode = "US" });
        db.AchEntries.Add(entry);
        await db.SaveChangesAsync();
        var controller = Controller(factory, bankId);
        var identity = (ClaimsIdentity)controller.User.Identity!;
        identity.AddClaim(new Claim(ClaimTypes.Name, "ALL@103000648"));
        foreach (var role in new[] { "PaymentCreator", "PaymentApprover", "ComplianceOfficer", "NetworkOperator", "Operations" })
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        controller.TempData = new TempDataDictionary(controller.HttpContext, new MemoryTempData());
        Assert.IsType<RedirectToActionResult>(await controller.DecideApproval(entry.Id, approve, null, default));
        Assert.Contains("still pending", Assert.IsType<string>(controller.TempData["Error"]));
        var saved = await db.AchEntries.AsNoTracking().SingleAsync();
        Assert.Equal(AchEntryStatus.PendingApproval, saved.Status);
        Assert.Null(saved.ApprovedBy);
        Assert.Empty(db.OutboxMessages);
        Assert.True(AchRules.IsIndependentApprover(saved.CreatedBy, "approver@103000648"));
    }

    private sealed class MemoryTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private static AchController Controller(Factory factory, Guid bankId)
    {
        var controller = new AchController(factory, new SimulationStateService(factory), new NachaFileParser());
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("bank_id", bankId.ToString())], "lab")) } };
        return controller;
    }
    private sealed class Factory(DbContextOptions<BankingDbContext> options) : IDbContextFactory<BankingDbContext>
    { public BankingDbContext CreateDbContext() => new(options); }
}
