namespace Banking.Domain;

public sealed record DayPayment(Guid? Id, string Rail, string Status, bool Delivered, bool Accepted,
    bool Settled, bool Posted, string Owner, string Explanation, bool Blocked, bool OpenCase = false, decimal ExpectedHold = 0)
{
    public static DayPayment Unknown(string rail) =>
        new(null, rail, "Unknown", false, false, false, false, "Operations", "Enrollment evidence missing", true);

    public static DayPayment Check(Guid id, CheckDepositStatus status, bool hasLetter, string? returnCode)
    {
        var settled = status == CheckDepositStatus.Settled;
        var finished = settled || status is CheckDepositStatus.Rejected or CheckDepositStatus.Returned;
        return new(id, "Check", status.ToString(), hasLetter && status is CheckDepositStatus.PresentedToPayingBank
            or CheckDepositStatus.Settled or CheckDepositStatus.Returned, settled, settled, settled, "Operations",
            settled ? "Collected credit" : finished ? $"Review credit release {returnCode}" : "Provisional credit pending collection",
            !finished);
    }

    public static DayPayment Wire(WireTransfer wire, bool delivered, bool accepted, bool settled, bool posted)
    {
        var attention = PaymentAttentionPolicy.For(wire);
        var final = wire.Status is WireStatus.Settled or WireStatus.Completed;
        var complete = wire.Status is WireStatus.Rejected or WireStatus.Returned
            || final && accepted && settled && posted;
        var waiting = final && accepted && settled && !posted;
        return new(wire.Id, wire.Rail.ToString(), wire.Status.ToString(), delivered, accepted, settled, posted,
            waiting ? "Receiving bank" : attention.Owner,
            waiting ? "Beneficiary posting pending" : final && !complete ? "Acceptance or settlement evidence missing"
                : final ? "Beneficiary posted" : attention.Title, !complete,
            ExpectedHold: wire.FromAccountId != null && wire.TransferType == WireTransferType.CustomerCreditTransfer
                && wire.Status is WireStatus.Validated or WireStatus.ReadyForFed or WireStatus.SentToFed or WireStatus.PendingAtFed
                ? wire.Amount : 0);
    }

    public static DayPayment Ach(AchEntry entry, AchFlow? flow, DateOnly today)
    {
        var attention = PaymentAttentionPolicy.For(entry, today);
        var accepted = flow?.Accepted != null;
        var settled = flow?.Settled != null;
        var posted = flow?.Posted != null;
        var final = entry.Status is AchEntryStatus.Posted or AchEntryStatus.NocReceived;
        var complete = entry.Status == AchEntryStatus.Rejected || final && accepted && settled && posted
            || entry.Status == AchEntryStatus.Returned && settled && flow?.Returned != null;
        var reason = entry.Status == AchEntryStatus.Batched && entry.EffectiveEntryDate > today
            ? $"Scheduled for {entry.EffectiveEntryDate:yyyy-MM-dd}"
            : final && !complete ? "ACH processing evidence missing"
            : accepted && !settled ? $"Settlement pending {flow?.SettlementDue:u}"
            : attention.Title;
        return new(entry.Id, "ACH", entry.Status.ToString(), flow?.Distributed != null, accepted, settled,
            posted, attention.Owner, reason, !complete,
            ExpectedHold: entry.TransactionCode is AchTransactionCode.CheckingCredit or AchTransactionCode.SavingsCredit
                && entry.Status is AchEntryStatus.Validated or AchEntryStatus.Batched or AchEntryStatus.SentToOperator
                ? entry.Amount : 0);
    }
}

public sealed record BankDayProgress(DateOnly Day, DateTimeOffset Observed, List<DayPayment> Items)
{
    public bool Ready => Items.Count > 0 && Items.All(x => !x.Blocked && !x.OpenCase);
}
