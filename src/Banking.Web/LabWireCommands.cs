using Banking.Domain;
using Banking.Infrastructure;

namespace Banking.Web;

internal static class LabWireCommands
{
    public static void Submit(BankingDbContext db, Guid bankId, WireTransfer wire, Account? account,
        Bank sender, Bank receiver)
    {
        if (sender.Id != bankId || wire.BankId != bankId || wire.SenderBankId != bankId
            || receiver.Id != wire.ReceiverBankId || receiver.Id == bankId
            || wire.Direction != WireDirection.Outgoing || wire.Status != WireStatus.PendingApproval
            || string.IsNullOrWhiteSpace(wire.CreatedBy) || string.IsNullOrWhiteSpace(wire.CustomerReference)
            || wire.Amount <= 0 || wire.Rail != PaymentRail.SwiftCbprPlus && sender.CountryCode != receiver.CountryCode
            || wire.TransferType == WireTransferType.CustomerCreditTransfer &&
                (account == null || account.Customer.BankId != bankId || account.Id != wire.FromAccountId))
            throw new InvalidOperationException("Invalid originating instruction.");
        db.WireTransfers.Add(wire);
    }

    public static void Approval(BankingDbContext db, Guid bankId, WireTransfer wire, string actor, bool approve, string reason)
    {
        if (wire.BankId != bankId || wire.Status != WireStatus.PendingApproval
            || wire.Direction != WireDirection.Outgoing || string.Equals(wire.CreatedBy, actor, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Stale wire decision.");
        wire.ApprovedBy = actor;
        wire.ApprovedDate = DateTimeOffset.UtcNow;
        WireWorkflow.Transition(wire, approve ? WireStatus.Created : WireStatus.Rejected);
        if (approve)
            db.OutboxMessages.Add(Outbox.Message(Queues.WireCreated, new WireCreated(wire.Id), bankId));
        db.WireEvents.Add(new WireEvent
        {
            WireTransferId = wire.Id,
            EventType = approve ? "Approved" : "ApprovalRejected",
            Description = approve
                ? $"Payment released by {actor} under dual control."
                : $"Payment rejected by {actor}: {reason}"
        });
    }

    public static void Compliance(BankingDbContext db, Guid bankId, WireTransfer wire, string actor, bool clear, string reason)
    {
        if (wire.BankId != bankId || wire.Status != WireStatus.PendingComplianceReview)
            throw new InvalidOperationException("Stale wire decision.");
        wire.ComplianceStatus = clear ? "ClearedByOfficer" : "Rejected";
        wire.ComplianceReason = reason;
        wire.ComplianceReviewedBy = actor;
        wire.ComplianceReviewedDate = DateTimeOffset.UtcNow;
        WireWorkflow.Transition(wire, clear ? WireStatus.Created : WireStatus.Rejected);
        db.WireEvents.Add(new WireEvent
        {
            WireTransferId = wire.Id,
            EventType = clear ? "ComplianceCleared" : "ComplianceRejected",
            Description = $"Compliance officer {actor} "
                + (clear ? "cleared the review hit" : "rejected the payment")
                + $": {wire.ComplianceReason}"
        });
        if (clear)
            db.OutboxMessages.Add(Outbox.Message(Queues.WireCreated, new WireCreated(wire.Id), bankId));
    }
}
