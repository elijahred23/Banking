using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Banking.Domain.Tests;

public sealed class CheckPersistenceTests
{
    [Fact]
    public void AppendingWorkerEventsToTrackedDepositInsertsOnlyNewEvents()
    {
        using var db = new BankingDbContext(new DbContextOptionsBuilder<BankingDbContext>()
            .UseSqlServer("Server=localhost;Database=unused").Options);
        var deposit = new CheckDeposit
        {
            DepositorName = "Lab depositor", PayingRoutingNumber = "103000648",
            PayingAccountNumber = "654321", CheckNumber = "1001",
            RawMicrLine = "t103000648t 654321o 1001"
        };
        var captured = new CheckEvent { EventType = "Captured", Description = "Captured" };
        deposit.Events.Add(captured);
        db.Attach(deposit);

        foreach (var type in new[] { "Validated", "ImageCashLetterCreated", "SentToExchange" })
            deposit.Events.Add(new CheckEvent { EventType = type, Description = type });

        db.ChangeTracker.DetectChanges();
        Assert.Equal(EntityState.Unchanged, db.Entry(captured).State);
        Assert.All(deposit.Events.Skip(1), item =>
        {
            Assert.Equal(EntityState.Added, db.Entry(item).State);
            Assert.Equal(deposit.Id, item.CheckDepositId);
        });
    }

    [Fact]
    public void SqlServerModelGeneratesCheckSchema()
    {
        var options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseSqlServer("Server=localhost;Database=unused;User Id=unused;Password=unused;TrustServerCertificate=True")
            .Options;
        using var db = new BankingDbContext(options);
        var script = db.Database.GenerateCreateScript();
        Assert.Contains("CREATE TABLE [CheckDeposits]", script);
        Assert.Contains("IX_CheckImages_CheckDepositId_Side", script);
        Assert.Contains("[Side] nvarchar(10)", script);
    }
}
