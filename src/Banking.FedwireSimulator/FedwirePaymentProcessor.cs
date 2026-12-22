using Banking.Domain;
using Banking.Infrastructure;

namespace Banking.FedwireSimulator;

/// <summary>Orchestrates lab settlement and the selected delivery scenario.</summary>
public sealed class FedwirePaymentProcessor(IFedwireSettlementService settlements,
    FedwireResponsePublisher responses, ILogger<FedwirePaymentProcessor> logger)
{
    public async Task ProcessAsync(FedEnvelope payment, CancellationToken token)
    {
        if (payment.Kind != FedMessageKind.Payment || payment.Rail != PaymentRail.Fedwire) return;
        if (payment.Scenario == ProcessingScenario.PendingThenAccepted)
        {
            await responses.PublishPendingAsync(payment, token);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, ScenarioCatalog.For(payment.Scenario).DelaySeconds)), token);
        }
        var settlement = await settlements.SettleAsync(payment, token);
        logger.LogInformation("Fed processed {CorrelationId} with {Status}; IMAD {Imad}",
            payment.CorrelationId, settlement.StatusCode, settlement.Imad);
    }
}
