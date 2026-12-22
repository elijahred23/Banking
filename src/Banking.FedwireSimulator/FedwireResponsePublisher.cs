using Banking.Infrastructure;
using Banking.Domain;

namespace Banking.FedwireSimulator;

/// <summary>Publishes simulated status messages and accepted payment deliveries.</summary>
public sealed class FedwireResponsePublisher(IMessageBus bus, IIsoMessageService iso)
{
    public Task PublishPendingAsync(FedEnvelope payment, CancellationToken token) =>
        bus.PublishAsync(Queues.FedInbound, FedwireDelivery.Pending(payment, iso), token);
}
