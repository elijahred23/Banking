using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Banking.FedAchSimulator;

public sealed class Worker(IMessageBus bus, IDbContextFactory<BankingDbContext> dbFactory,
    NachaFileParser parser, ILogger<Worker> logger) : BackgroundService
{
    private readonly AchOperator process = new(dbFactory, parser);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
        bus.ConsumeAsync<AchFileEnvelope>(Queues.AchOutbound, process.Receive, stoppingToken),
        RunWindows(stoppingToken));

    private async Task RunWindows(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(token))
        {
            try { await process.Advance(token); }
            catch (Exception error) when (error is not OperationCanceledException)
            { logger.LogError(error, "ACH window rolled back. Retrying durable work."); }
        }
    }
}
