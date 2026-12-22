using Banking.Domain;

namespace Banking.Infrastructure;

public static class FedwireDelivery
{
    public static FedEnvelope Pending(FedEnvelope payment, IIsoMessageService iso) =>
        payment with
        {
            Kind = FedMessageKind.Status, StatusCode = "PDNG",
            XmlPayload = iso.CreatePacs002(payment.CorrelationId, "PDNG", "Pending simulated processing",
                payment.Imad ?? payment.CorrelationId.ToString("N"),
                payment.XmlPayload.Contains("pacs.009.001.08", StringComparison.Ordinal)
                    ? "pacs.009.001.08" : "pacs.008.001.08")
        };

    // Each intentional duplicate has its own outbox ID. Retries reuse that ID.
    public static IEnumerable<OutboxMessage> Results(FedEnvelope payment, FedEnvelope status, IIsoMessageService iso)
    {
        var accepted = status.StatusCode == "ACSC";
        var scenario = payment.Scenario;
        var delay = accepted && scenario == ProcessingScenario.DroppedDelivery
            ? DateTimeOffset.UtcNow.AddSeconds(Math.Max(1, ScenarioCatalog.For(scenario).DelaySeconds))
            : (DateTimeOffset?)null;
        var copies = accepted && scenario == ProcessingScenario.DuplicateDelivery ? 2 : 1;
        for (var i = 0; i < copies; i++)
        {
            var confirmation = Outbox.Message(Queues.FedInbound, status, payment.SenderBankId);
            confirmation.NextAttemptDate = delay;
            yield return confirmation;
            if (!accepted) yield break;
            var incoming = Outbox.Message(Queues.FedInbound, payment with
            {
                Imad = status.Imad, Omad = status.Omad, StatusCode = status.StatusCode
            }, payment.ReceiverBankId);
            incoming.NextAttemptDate = delay;
            yield return incoming;
        }
        if (scenario == ProcessingScenario.OutOfOrderDelivery)
        {
            var stale = Outbox.Message(Queues.FedInbound, Pending(payment with
                { Imad = status.Imad, Omad = status.Omad }, iso), payment.SenderBankId);
            stale.NextAttemptDate = DateTimeOffset.UtcNow.AddSeconds(1);
            yield return stale;
        }
    }
}
