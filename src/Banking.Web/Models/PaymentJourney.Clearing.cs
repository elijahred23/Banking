using Banking.Domain;

namespace Banking.Web.Models;

public sealed partial class PaymentJourney
{
    public static PaymentJourney Ach(AchDetailsViewModel m)
    {
        var e = m.Entry;
        var j = new PaymentJourney(m.Bank, e.Id, PaymentRail.Ach, e.Status.ToString());
        var origin = m.Bank.Id == e.OriginatingBankId;
        var f = m.Flow;
        var rejected = e.Status == AchEntryStatus.Rejected;
        var declined = rejected && !string.IsNullOrWhiteSpace(e.ApprovalDecisionReason);
        var stopped = rejected ? "Stopped" : null;
        if (origin)
        {
            j.Add("Entry captured", e.CreatedDate, e.CreatedBy ?? "Maker", e.TraceNumber,
                "Capture a single entry for batch processing.", "Invalid routing or account data can cause a return.");
            j.Add("Independent approval", e.ApprovedDate, e.ApprovedBy ?? "Approver", e.ApprovalDecisionReason,
                "Release requires a separate approver.", "The approver may reject incorrect details.",
                declined ? "Rejected" : e.Status == AchEntryStatus.PendingApproval ? "Pending" : null);
            j.Add("Originator validation", null, "ACH service", f?.Reason,
                AchRules.IsCredit(e.TransactionCode) ? "Validate exposure and reserve funds for a credit." : "Validate the debit authorization.",
                "Exposure limits or insufficient funds can block release.",
                e.AchBatchId != null || e.Status == AchEntryStatus.Validated ? "Complete" : stopped);
            j.Add("NACHA file generated", m.File?.CreatedDate, "Originating bank", m.File?.Status,
                "Group compatible entries and build file controls.", "Incorrect totals can invalidate a file.",
                m.File == null ? stopped : null);
            if (m.File is { } file && file.OriginatingBankId == m.Bank.Id)
                j.Messages.Add(new("Original NACHA file · includes other entries in this batch run", file.RawNachaPayload));
        }
        j.Add("Operator acceptance", f?.Accepted, "ACH operator", f?.Reason,
            "An accepted entry waits for its settlement window.", "Invalid files can fail operator checks.",
            f?.Accepted == null ? m.Batch?.Status == "Rejected" || m.File?.Status == "Rejected" ? "Rejected" :
                e.Status == AchEntryStatus.SentToOperator ? "Pending" : stopped : null, labClock: true);
        j.Add("Distribution", f?.Distributed, "ACH operator", f?.Window,
            "Deliver the entry to the receiving bank.", "A missed window can delay distribution.",
            f?.Distributed == null ? stopped ?? (f?.Accepted != null ? "Pending" : null) : null, labClock: true);
        j.Add("Settlement", f?.Settled, "ACH operator", f?.Stage,
            "Settle accepted entries on their effective banking day.", "A scheduled time alone does not prove settlement.",
            f?.Settled == null ? stopped ?? (f?.Distributed != null ? "Pending" : null) : null, labClock: true);
        foreach (var a in m.Activity ?? [])
            j.Messages.Add(new($"{a.Kind} · {a.Actor} · {a.At:u}", a.Detail));
        j.Lines.AddRange(m.Journal.Select(l => new JourneyLine(l.JournalId, l.AccountName, l.Debit, l.Credit, l.CreatedDate)));
        j.Accounting(rejected);
        foreach (var r in m.Returns)
        {
            j.Add("ACH return", r.ReceivedDate, "Receiving bank", r.Reason,
                "A return reverses value.", "Closed accounts can cause returns.", "Returned");
            j.Messages.Add(new(r.ReturnCode, r.Reason));
        }
        foreach (var n in m.Notifications)
        {
            j.Add("Notification of change", n.ReceivedDate, "Receiving bank", n.Description,
                "Correct future instructions without reversing value.", "Ignoring a correction risks repeated exceptions.");
            j.Messages.Add(new(n.ChangeCode, n.Description));
        }
        return j;
    }

    public static PaymentJourney Check(CheckDetailsViewModel m)
    {
        var d = m.Deposit;
        var j = new PaymentJourney(m.Bank, d.Id, PaymentRail.Check, d.Status.ToString());
        var stopped = d.Status is CheckDepositStatus.Rejected or CheckDepositStatus.Returned;
        var paying = d.PayingBank?.Name ?? "Paying bank";
        void Step(string code, string title, string actor, string rule, string risk)
        {
            var e = d.Events.FirstOrDefault(x => x.EventType == code);
            j.Add(title, e?.CreatedDate, actor, e?.Description, rule, risk,
                e == null && stopped ? "Stopped" : code is "Rejected" or "Returned" ? code : null);
        }
        Step("Captured", "Deposit captured", d.DepositoryBank.Name, "Record both check images.", "Missing images prevent processing.");
        Step("Validated", "MICR and image validation", "Check service", "Check routing and TIFF data.", "Invalid MICR can block presentment.");
        if (d.Status == CheckDepositStatus.Rejected)
            Step("Rejected", "Validation rejection", "Check service", "Stop invalid deposits.", "Correct capture errors before retrying.");
        Step("ImageCashLetterCreated", "Image cash letter generated", d.DepositoryBank.Name, "Package the item for exchange.", "Incorrect controls can invalidate the letter.");
        Step("SentToExchange", "Exchange delivery", "Image exchange", "Transmit the cash letter.", "Delivery alone does not confirm payment.");
        Step("PresentedToPayingBank", "Presentment", paying, "The paying bank examines the item.", "Stop payments or insufficient funds can lead to return.");
        if (d.Status == CheckDepositStatus.Returned)
            Step("Returned", "Check returned", paying, "Remove pending credit for an unpaid item.", "Pending credit is not final.");
        Step("Settled", "Final settlement", "Image exchange", "Post value only for accepted items.", "A returned item cannot settle.");
        foreach (var l in d.LedgerEntries)
        {
            var local = l.AccountCode == $"CHECK_CLEARING:{m.Bank.Id:N}"
                || (m.Bank.Id == d.PayingBankId && l.AccountCode == $"CUSTOMER:{d.PayingAccountNumber}" && l.Debit > 0)
                || (m.Bank.Id == d.DepositoryBankId && l.AccountCode == $"CUSTOMER:{d.DepositingAccount.AccountNumber}" && l.Credit > 0);
            if (local) j.Lines.Add(new(l.JournalId, l.AccountName, l.Debit, l.Credit, l.CreatedDate));
        }
        j.Accounting(stopped);
        if (d.ImageCashLetterPayload != null) j.Messages.Add(new("Image cash letter", d.ImageCashLetterPayload));
        return j;
    }
}
