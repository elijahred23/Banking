using System;
using System.Linq;
using System.Threading.Tasks;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using Xunit;

namespace Banking.Domain.Tests;

public sealed class FedFundsMarketTests
{
    private sealed class Factory : IDbContextFactory<BankingDbContext>
    {
        private readonly DbContextOptions<BankingDbContext> options = new DbContextOptionsBuilder<BankingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        public BankingDbContext CreateDbContext() => new(options);
    }

    private static Bank Bank(string route) => new()
    {
        Name = route, RoutingNumber = route, CountryCode = "US", FedParticipantId = route,
        Bic = "LABBUS33", TownName = "Boston", MasterAccountBalance = 3_000_000m
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BankDayRespectsSuspensionAndCreatesAtMostOneTrade(bool suspended)
    {
        var factory = new Factory();
        var service = new FedFundsTradeService(factory, Options.Create(new FedFundsOptions()));
        var now = new DateTimeOffset(2026, 6, 9, 12, 15, 0, TimeSpan.Zero);
        var lender = Bank("990000001");
        var borrower = Bank("990000002");
        LabProfile Profile(Bank b) => new() { BankId = b.Id, Rail = "Mixed", State = "Running",
            Maker = 2, Approver = 2, Operations = 2, Network = 2, Compliance = 2 };
        await using var db = factory.CreateDbContext();
        db.AddRange(lender, borrower, Profile(lender), Profile(borrower),
            new SimulationState { Name = "default", CurrentUtc = now });
        await db.SaveChangesAsync();
        if (suspended) await service.SetCreditLineAsync(new(lender.Id, "credit"), borrower.Id, 5000, false, default);
        async Task Tick(Bank bank)
        {
            var profile = await db.Set<LabProfile>().SingleAsync(x => x.BankId == bank.Id);
            await new Banking.Web.LabTick(db, profile, now, new DateOnly(2026, 6, 9), default, service).TreasuryDay([]);
            await db.SaveChangesAsync();
        }
        await Tick(lender);
        await Tick(lender);
        await Tick(borrower);
        await Tick(borrower);
        var line = Assert.Single(db.FedFundsCreditLines);
        if (suspended)
        {
            Assert.False(line.IsActive);
            Assert.Equal(5000, line.ApprovedLimit);
            Assert.Empty(db.FedFundsTrades);
            return;
        }
        var trade = Assert.Single(db.FedFundsTrades);
        Assert.Equal(LabPolicy.Maker, trade.CreatedBy);
        Assert.Equal(LabPolicy.Approver, Assert.Single(trade.Approvals).OperatorId);
        Assert.Equal(0, line.ReservedAmount);
        Assert.Empty(db.LedgerEntries);
        await service.ProcessAsync(default);
        db.ChangeTracker.Clear();
        Assert.Equal(FedFundsTradeStatus.FundingPending, (await db.FedFundsTrades.SingleAsync()).Status);
        Assert.Equal(10000, (await db.FedFundsCreditLines.SingleAsync()).ReservedAmount);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AutomatedReviewRespectsLineAndDoesNotSettle(bool borrow, bool suspend)
    {
        var factory = new Factory();
        var service = new FedFundsTradeService(factory, Options.Create(new FedFundsOptions()));
        var now = new DateTimeOffset(2026, 6, 9, 12, 15, 0, TimeSpan.Zero);
        var home = Bank("990000001");
        var desk = Bank("990000002");
        var maker = new FedFundsActor(home.Id, "maker");
        var lender = new FedFundsActor(borrow ? desk.Id : home.Id, "credit");
        var borrower = borrow ? home.Id : desk.Id;
        await using var db = factory.CreateDbContext();
        db.Banks.AddRange(home, desk);
        db.SimulationStates.Add(new SimulationState { Name = "default", CurrentUtc = now });
        await db.SaveChangesAsync();
        Assert.All(await service.OffersAsync(db, home.Id, 100000, now, default), o => Assert.False(o.Eligible));
        await service.SetCreditLineAsync(lender, borrower, 200000, true, default);
        var offer = (await service.OffersAsync(db, home.Id, 100000, now, default)).Single(o => o.Borrow == borrow);
        var order = new MarketOrder(Guid.NewGuid(), desk.Id, borrow, 100000, offer.Rate, offer.Rate, offer.Expires);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ProposeMarketAsync(maker, order with { Expires = now }, default));
        var rejected = await service.ProposeMarketAsync(maker, order with
        {
            RequestId = Guid.NewGuid(), ProposedRate = offer.Rate + (borrow ? -.01m : .01m)
        }, default);
        Assert.Equal(FedFundsTradeStatus.Rejected, (await db.FedFundsTrades.SingleAsync(t => t.Id == rejected)).Status);
        var id = await service.ProposeMarketAsync(maker, order, default);
        Assert.Equal(id, await service.ProposeMarketAsync(maker, order, default));
        await service.ProcessAsync(default);
        Assert.Empty(await db.FedFundsApprovals.ToListAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveTradeAsync(maker, id, true, default));
        await service.ApproveTradeAsync(new(home.Id, "approver"), id, true, default);
        if (suspend) await service.SetCreditLineAsync(lender, borrower, 200000, false, default);
        await service.ProcessAsync(default);
        var trade = await db.FedFundsTrades.Include(t => t.Approvals).Include(t => t.Obligations).SingleAsync(t => t.Id == id);
        Assert.Equal(2, trade.Approvals.Count);
        Assert.Contains(trade.Approvals, a => a.BankId == desk.Id && a.OperatorId != trade.AcceptedBy && a.Approved == !suspend);
        Assert.Equal(suspend ? FedFundsTradeStatus.Rejected : FedFundsTradeStatus.FundingPending, trade.Status);
        Assert.Equal(suspend ? 0 : 1, trade.Obligations.Count);
        Assert.Equal(suspend ? 0m : 100000m, (await db.FedFundsCreditLines.SingleAsync()).ReservedAmount);
        Assert.Empty(await db.FedSettlements.ToListAsync());
        Assert.All(await db.Banks.AsNoTracking().ToListAsync(), b => Assert.Equal(3_000_000m, b.MasterAccountBalance));
    }
}
