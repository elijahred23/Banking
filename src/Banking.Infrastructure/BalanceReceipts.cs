using Banking.Domain;

namespace Banking.Infrastructure;

public static class BalanceReceipts
{
    public static void Customer(BankingDbContext db, Guid bankId, Guid paymentKey, PaymentRail rail,
        Account account, decimal delta, string movement = "Settlement") =>
        Add(db, bankId, paymentKey, rail, $"CUSTOMER:{account.Id:N}",
            $"Customer •••• {account.AccountNumber[^Math.Min(4, account.AccountNumber.Length)..]}", account.Balance, delta, movement);
    public static void Interbank(BankingDbContext db, Guid key, PaymentRail rail,
        Bank debit, Bank credit, decimal amount, string movement = "Settlement")
    {
        if (debit.Id == credit.Id) return; // On-us transfers have no interbank leg.
        if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
        db.ReserveJournals.Add(new ReserveJournal
        {
            PaymentKey = key, Rail = rail, Movement = movement, Amount = amount,
            DebitBankId = debit.Id, CreditBankId = credit.Id,
            DebitClosing = debit.MasterAccountBalance, CreditClosing = credit.MasterAccountBalance
        });
        Bank(db, key, rail, debit, -amount, movement);
        Bank(db, key, rail, credit, amount, movement);
    }

    // The Treasury is external to the lab. Its offset is in the ACH journal.
    public static void Treasury(BankingDbContext db, Guid key, Bank bank, decimal delta) =>
        Bank(db, key, PaymentRail.Ach, bank, delta, delta < 0 ? "EFTPS" : "EFTPS return");

    private static void Bank(BankingDbContext db, Guid paymentKey, PaymentRail rail, Bank bank, decimal delta,
        string movement = "Settlement") => Add(db, bank.Id, paymentKey, rail, $"BANK:{bank.Id:N}",
            "Bank settlement cash", bank.MasterAccountBalance, delta, movement);
    private static void Add(BankingDbContext db, Guid bankId, Guid key, PaymentRail rail, string code,
        string label, decimal after, decimal delta, string movement) => db.BalanceReceipts.Add(new BalanceReceipt
        { BankId = bankId, PaymentKey = key, Rail = rail, AccountCode = code, AccountLabel = label,
            Before = after - delta, Delta = delta, After = after, Movement = movement });
}
