using System;
using System.Collections.Generic;
using System.Linq;
using Banking.Domain;
using Xunit;

namespace Banking.Domain.Tests;

public sealed class TreasuryForecastTests
{
    private readonly DateTimeOffset now = new(2026, 6, 9, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public void IntradayGapRemainsVisibleAfterRecovery()
    {
        var window = now.AddHours(6.5);
        var forecast = TreasuryForecast.Project(now, 1_000_000m, 400_000m, [
            new(window, "ACH settlement", -3_100_000m, Guid.NewGuid(), ""),
            new(window, "ACH settlement", 100_000m, Guid.NewGuid(), ""),
            new(window.AddHours(1), "ACH settlement", 4_000_000m, Guid.NewGuid(), ""),
            new(now.AddHours(11), "Tomorrow", -9_000_000m, Guid.NewGuid(), "")
        ]);
        Assert.Equal(2_400_000m, forecast.Shortfall);
        Assert.Equal(window, forecast.FirstBreach!.At);
        Assert.Equal("ACH settlement", forecast.FirstBreach.Drivers);
        Assert.Equal(2_000_000m, forecast.Closing);
        Assert.Equal(0m, forecast.Surplus);
    }

    [Fact]
    public void ReturnsReverseBothBanksAndDebitsInvertCredits()
    {
        Assert.Equal(-100m, TreasuryForecast.AchDelta(100, AchTransactionCode.CheckingCredit, true, false));
        Assert.Equal(100m, TreasuryForecast.AchDelta(100, AchTransactionCode.CheckingCredit, true, true));
        Assert.Equal(-100m, TreasuryForecast.AchDelta(100, AchTransactionCode.CheckingCredit, false, true));
        Assert.Equal(100m, TreasuryForecast.AchDelta(100, AchTransactionCode.CheckingDebit, true, false));
        Assert.Equal(-100m, TreasuryForecast.AchDelta(100, AchTransactionCode.CheckingDebit, false, false));
    }

    [Fact]
    public void TradeProjectionUsesOnlyUnsettledLegs()
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        var trade = new FedFundsTrade { LenderBankId = Guid.NewGuid(), BorrowerBankId = Guid.NewGuid(),
            Principal = 36000m, AnnualRate = 5, ValueDate = day.AddDays(-1), MaturityDate = day, Status = FedFundsTradeStatus.Active };
        var settled = new HashSet<Guid>();
        CashMovement[] Flows(Guid id) => TreasuryForecast.TradeFlows(trade, id, day, now, settled).ToArray();
        Assert.Equal(-36005m, Flows(trade.BorrowerBankId).Single().Delta);
        Assert.Equal(36005m, Flows(trade.LenderBankId).Single().Delta);
        Assert.Empty(Flows(Guid.NewGuid()));
        trade.Obligations.Add(new() { Type = FedFundsObligationType.Principal, Amount = 36000, DueDate = day });
        trade.Obligations.Add(new() { Type = FedFundsObligationType.Interest, Amount = 5, DueDate = day });
        settled.Add(trade.Obligations[0].CorrelationId);
        Assert.Equal(-5m, Flows(trade.BorrowerBankId).Single().Delta);
        trade.Obligations[1].Status = FedFundsObligationStatus.Settled;
        Assert.Empty(Flows(trade.BorrowerBankId));
    }

    [Fact]
    public void PriorityChangesSelectionWithoutUsingReservedCash()
    {
        var forecast = TreasuryForecast.Project(now, 1000, 200, [new(now.AddHours(2), "ACH", -300, Guid.NewGuid(), "")]);
        ReleaseCandidate[] queue = [
            new(Guid.NewGuid(), "Fedwire", 500, now, "first"),
            new(Guid.NewGuid(), "FedNow", 250, now.AddSeconds(1), "second"),
            new(Guid.NewGuid(), "Fedwire", 200, now.AddSeconds(2), "third")
        ];
        var oldest = forecast.Plan(queue, TreasuryPriority.Oldest).Where(x => x.Fits).Single();
        Assert.Equal("first", oldest.Payment.Reference);
        var instant = forecast.Plan(queue, TreasuryPriority.Instant).Where(x => x.Fits).ToList();
        Assert.Equal("second", instant[0].Payment.Reference);
        Assert.Equal(50m, instant.Last().Remaining);
        Assert.Equal("third", forecast.Plan(queue, TreasuryPriority.Smallest).First().Payment.Reference);
    }
}
