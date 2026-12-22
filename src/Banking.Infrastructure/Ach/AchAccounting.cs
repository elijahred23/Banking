using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public static class AchAccounting
{
    // Signed amount is a debit to the first account and a credit to the second.
    private static void Pair(BankingDbContext db, AchEntry e, Guid bank, decimal amount,
        string debit, string credit, string memo)
    {
        if (amount == 0) return;
        var journal = Guid.NewGuid();
        AchLedgerEntry Line(string code, decimal signed) => new()
        {
            BankId = bank,
            JournalId = journal,
            AchEntryId = e.Id,
            AccountCode = code,
            AccountName = code.Split(':')[0].Replace('_', ' '),
            Description = memo,
            Debit = Math.Max(0, signed),
            Credit = Math.Max(0, -signed)
        };
        db.AchLedgerEntries.AddBalanced(Line(debit, amount), Line(credit, -amount));
    }

    public static async Task Settle(BankingDbContext db, AchEntry e, AchFlow f, Guid groupId,
        bool returning, DateTimeOffset now, CancellationToken token)
    {
        var odfi = e.OriginatingBankId;
        var amount = (AchRules.IsCredit(e.TransactionCode) ? e.Amount : -e.Amount) * (returning ? -1 : 1);
        var description = returning ? "Return settlement" : "Forward settlement";
        var origin = await db.Accounts.SingleAsync(x => x.Id == e.OriginatingAccountId && x.Customer.BankId == odfi, token);
        var treasury = e.Purpose == AchPaymentPurpose.TaxPaymentEftps;
        var onUs = !treasury && odfi == e.ReceivingBankId;
        var outgoing = returning ? "ACH_RETURNS_CLEARING" : "ACH_OUTGOING_CLEARING";
        var incoming = returning ? "ACH_RETURNS_CLEARING" : "ACH_INCOMING_CLEARING";
        Pair(db, e, odfi, amount, outgoing, onUs ? "ACH_ON_US" : $"FEDMASTER:{odfi:N}", description);
        if (!treasury)
        {
            var rdfi = e.ReceivingBankId!.Value;
            Pair(db, e, rdfi, amount, onUs ? "ACH_ON_US" : $"FEDMASTER:{rdfi:N}", incoming, description);
        }
        if (!returning)
        {
            AchProcessing.Release(origin, e, f.Fee);
            f.Settled = now;
            f.GroupId = groupId;
            f.Stage = treasury ? "Posted" : "Awaiting RDFI";
            e.Status = treasury ? AchEntryStatus.Posted : AchEntryStatus.Settled;
            if (treasury) f.Posted = now;
            if (f.Fee > 0)
            {
                origin.Balance -= f.Fee;
                Pair(db, e, odfi, f.Fee, $"CUSTOMER:{origin.AccountNumber}", "ACH_FEE_INCOME", "Company fee");
                BalanceReceipts.Customer(db, odfi, e.Id, PaymentRail.Ach, origin, -f.Fee, "Fee");
            }
        }
        else
        {
            f.Returned = now;
            f.ReturnGroupId = groupId;
            f.Stage = "Returned";
            e.Status = AchEntryStatus.Returned;
            e.ReturnCode = f.ReturnCode;
            db.AchReturns.Add(new AchReturn
            {
                AchEntryId = e.Id,
                ReturnCode = f.ReturnCode,
                Reason = AchExceptions.Reasons[f.ReturnCode],
                ReceivedDate = now
            });
            // Unposted items close the outstanding clearing balance without touching a customer.
            if (f.Posted == null)
            {
                if (!treasury)
                    Pair(db, e, e.ReceivingBankId!.Value, amount, "ACH_RETURNS_CLEARING", "ACH_INCOMING_CLEARING", "Release unposted incoming item");
                if (AchRules.IsDebit(e.TransactionCode))
                    Pair(db, e, odfi, amount, "ACH_OUTGOING_CLEARING", "ACH_RETURNS_CLEARING", "Cancel uncollected debit");
            }
            if (f.Posted != null && !treasury)
            {
                var account = await Receiver(db, e, token);
                PostReceiver(db, e, account, amount, true, f);
            }
        }
        // A collection remains in clearing until the RDFI can debit the customer.
        if (AchRules.IsCredit(e.TransactionCode) || returning && f.Posted != null)
            PostOrigin(db, e, origin, amount, returning, f);
    }

    public static Task<Account?> Receiver(BankingDbContext db, AchEntry e, CancellationToken token) =>
        db.Accounts.SingleOrDefaultAsync(x => x.Customer.BankId == e.ReceivingBankId
            && x.Customer.Bank.RoutingNumber == e.ReceivingRoutingNumber
            && x.AccountNumber == e.ReceivingAccountNumber, token);

    public static void PostReceiver(BankingDbContext db, AchEntry e, Account? account,
        decimal amount, bool returning, AchFlow flow) =>
        PostCustomer(db, e, e.ReceivingBankId!.Value, account, amount, returning ? "ACH_RETURNS_CLEARING" : "ACH_INCOMING_CLEARING", returning, flow);

    public static void PostOrigin(BankingDbContext db, AchEntry e, Account account,
        decimal amount, bool returning, AchFlow flow) =>
        PostCustomer(db, e, e.OriginatingBankId, account, -amount, returning ? "ACH_RETURNS_CLEARING" : "ACH_OUTGOING_CLEARING", returning, flow);

    private static void PostCustomer(BankingDbContext db, AchEntry e, Guid bank, Account? account,
        decimal delta, string clearing, bool returning, AchFlow flow)
    {
        if (account == null || account.Status != AccountStatus.Open ||
            delta < 0 && account.AvailableBalance < -delta)
        {
            Pair(db, e, bank, delta, clearing, "ACH_SUSPENSE", "Posting exception");
            flow.Reason = "Suspense posting. Operations reconciliation required.";
            return;
        }
        account.Balance += delta;
        var movement = returning ? "Return" : "Settlement";
        Pair(db, e, bank, delta, clearing, $"CUSTOMER:{account.AccountNumber}", movement);
        BalanceReceipts.Customer(db, bank, e.Id, PaymentRail.Ach, account, delta, movement);
    }
}
