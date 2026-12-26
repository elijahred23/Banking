using Banking.Domain;

namespace Banking.Web.Models;

public sealed record JourneyStep(string Name, string State, DateTimeOffset? At, string Actor,
    string Evidence, string Rule, string Risk, bool LabClock);
public sealed record JourneyLine(Guid Journal, string Account, decimal Debit, decimal Credit, DateTimeOffset At);
public sealed record JourneyMessage(string Label, string Body);

public sealed partial class PaymentJourney(Bank bank, Guid key, PaymentRail rail, string status)
{
    public Bank Bank => bank;
    public Guid Key => key;
    public PaymentRail Rail => rail;
    public string Status => status;
    public List<JourneyStep> Steps { get; } = [];
    public List<JourneyLine> Lines { get; } = [];
    public List<JourneyMessage> Messages { get; } = [];
    public List<BalanceReceipt> Receipts { get; set; } = [];

    private void Add(string name, DateTimeOffset? at, string actor, string? evidence,
        string rule, string risk, string? state = null, bool labClock = false) =>
        Steps.Add(new(name, state ?? (at.HasValue ? "Complete" : "Unconfirmed"), at,
            actor, evidence ?? "No event recorded.", rule, risk, labClock));

    private void Accounting(bool stopped)
    {
        var balanced = Lines.GroupBy(l => l.Journal).All(g => g.Sum(l => l.Debit) == g.Sum(l => l.Credit));
        Add("Accounting posted", Lines.Min(l => (DateTimeOffset?)l.At), "Ledger service",
            $"{Lines.Count} visible journal lines. Time indicates the first line.",
            "Each journal must have equal debits and credits.",
            "Missing or unequal lines require reconciliation before retrying.",
            Lines.Count > 0 ? balanced ? "Complete" : "Review" : stopped ? "Stopped" : "Unconfirmed");
    }

    public static PaymentJourney Wire(WireDetailsViewModel model)
    {
        var w = model.Wire;
        var j = new PaymentJourney(w.Bank, w.CorrelationId, w.Rail, w.Status.ToString());
        var rejected = w.Status == WireStatus.Rejected;
        WireEvent? Find(params string[] types) => model.Stages.Select(x => x.Event)
            .LastOrDefault(e => types.Contains(e.EventType));
        void Stage(string name, WireEvent? e, string service, string rule, string risk, string? state = null) =>
            j.Add(name, e?.CreatedDate, service, e?.Description, rule, risk,
                state ?? (e == null && rejected ? "Stopped" : null));

        if (w.Direction == WireDirection.Outgoing)
        {
            j.Add("Payment submitted", w.CreatedDate, w.CreatedBy ?? "Originator", w.CustomerReference ?? w.Rail.ToString(),
                "Capture the instruction before release.", "Duplicate references can block submission.");
            var declined = Find("ApprovalRejected");
            j.Add("Independent approval", w.ApprovedDate, w.ApprovedBy ?? "Approver", (declined ?? Find("Approved"))?.Description,
                "The maker cannot approve their own payment.", "An approver can reject incorrect instructions.",
                declined != null ? "Rejected" : w.Status == WireStatus.PendingApproval ? "Pending" : null);
            var validated = Find("Validated");
            var review = Find("ComplianceRejected", "ComplianceCleared", "ComplianceReviewRequired");
            j.Add("Compliance review", w.ComplianceReviewedDate ?? review?.CreatedDate,
                w.ComplianceReviewedBy ?? "Screening service", review?.Description ?? w.ComplianceStatus,
                "A screening hit requires officer disposition.", "An unresolved hit prevents release.",
                w.Status == WireStatus.PendingComplianceReview ? "Pending" :
                review?.EventType == "ComplianceRejected" ? "Rejected" :
                w.ComplianceStatus is "Cleared" or "ClearedByOfficer" ? "Complete" :
                rejected ? "Stopped" : "Unconfirmed");
            if (w.TransferType == WireTransferType.CustomerCreditTransfer)
                Stage("Funds reserved", validated ?? Find("AwaitingLiquidity"), "Wire service",
                    "A hold reduces available funds without debiting the ledger.",
                    "Insufficient available funds can delay validation.",
                    validated == null && !rejected && Find("AwaitingLiquidity") != null ? "Pending" :
                    validated == null && rejected ? "Stopped" : null);
            Stage("Message generated", Find("IsoGenerated"), "Wire service",
                "Build the rail-specific ISO instruction.", "Invalid structure or missing identifiers can block release.");
            var failure = Find("Rejected");
            if (failure != null) Stage("Validation failed", failure, "Wire service",
                "Only valid instructions proceed.", "Review the rejection before resubmission.", "Rejected");
            var delivery = Find("SentToFed", PaymentEventTypes.RouteStepStarted);
            Stage("Network delivery", delivery, "Message manager",
                "Transport and business acceptance are distinct.", "A failed handoff can leave delivery unconfirmed.",
                delivery?.EventType == PaymentEventTypes.RouteStepStarted ? "Route started" :
                delivery == null && w.Status == WireStatus.ReadyForFed ? "Pending" : null);
            var decision = Find("AcceptedByFed", "RejectedByFed", "PendingAtFed", PaymentEventTypes.RouteStepRejected);
            Stage("Business acceptance", decision, w.Rail.ToString(),
                "Wait for a final response. Intermediate acknowledgments do not settle funds.",
                "The network may reject a delivered payment.",
                decision?.EventType is "RejectedByFed" or PaymentEventTypes.RouteStepRejected ? "Rejected" :
                w.Status is WireStatus.PendingAtFed or WireStatus.SentToFed ? "Pending" : null);
            Stage("Final settlement", Find("Settled"), w.Rail.ToString(),
                "Settlement requires final acceptance.", "Liquidity or routing failures can prevent settlement.");
            if (Find("HoldReleased") is { } released) Stage("Hold released", released, "Message manager",
                "Free reserved funds on rejection.", "A stale hold understates availability.");
        }
        else
            j.Add("Incoming instruction received", w.CreatedDate, "Receiving bank", Find("ReceivedFromFed")?.Description ?? w.Rail.ToString(),
                "Match the settled instruction to a beneficiary.", "An unknown account can delay posting.");

        j.Lines.AddRange(model.LedgerEntries.Select(l => new JourneyLine(l.JournalId, l.AccountName, l.Debit, l.Credit, l.CreatedDate)));
        j.Accounting(rejected);
        if (Find("ReturnCompleted") is { } returned) Stage("Return completed", returned, "Wire servicing",
            "Record the return separately from settlement.", "Duplicate reversals would overcredit the sender.");
        foreach (var m in model.Messages.Select(x => x.Message))
            j.Messages.Add(new($"{m.Direction} · {m.MessageType} · {m.CreatedDate:u}", m.XmlPayload));
        foreach (var d in model.Deliveries)
            j.Messages.Add(new($"Transport · {d.Destination} · {d.UpdatedDate:u}",
                $"{d.Status} after {d.Attempts} attempt(s). {d.LastError}"));
        return j;
    }
}
