using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public static class AchDrafts
{
    public static AchEntry Copy(BankingDbContext db, AchEntry source, DateOnly date,
        string actor, string kind, decimal? amount = null)
    {
        var e = new AchEntry
        {
            OriginatingBankId = source.OriginatingBankId,
            ReceivingBankId = source.ReceivingBankId,
            OriginatingAccountId = source.OriginatingAccountId,
            CompanyName = source.CompanyName,
            CompanyId = source.CompanyId,
            SecCode = source.SecCode,
            TransactionCode = source.TransactionCode,
            ReceivingRoutingNumber = source.ReceivingRoutingNumber,
            ReceivingAccountNumber = source.ReceivingAccountNumber,
            ReceiverName = source.ReceiverName,
            Purpose = source.Purpose,
            Amount = amount ?? source.Amount,
            EffectiveEntryDate = date,
            Addenda05 = source.Addenda05,
            EntryDescription = source.EntryDescription,
            Status = AchEntryStatus.PendingApproval,
            CreatedBy = actor
        };
        if (kind == "Reversal")
        {
            e.TransactionCode = e.TransactionCode switch
            {
                AchTransactionCode.CheckingCredit => AchTransactionCode.CheckingDebit,
                AchTransactionCode.SavingsCredit => AchTransactionCode.SavingsDebit,
                AchTransactionCode.CheckingDebit => AchTransactionCode.CheckingCredit,
                _ => AchTransactionCode.SavingsCredit
            };
            e.EntryDescription = "REVERSAL";
            if (e.SecCode == AchStandardEntryClass.Ppd)
                e.Purpose = AchRules.IsCredit(e.TransactionCode) ? AchPaymentPurpose.Payroll : AchPaymentPurpose.ConsumerDebit;
        }
        if (kind == "Retry") e.EntryDescription = "RETRY PYMT";
        if (kind is "Prenote" or "Micro")
        {
            e.TransactionCode = source.TransactionCode is AchTransactionCode.SavingsDebit or AchTransactionCode.SavingsCredit
                ? AchTransactionCode.SavingsCredit : AchTransactionCode.CheckingCredit;
            e.SecCode = AchStandardEntryClass.Ppd;
            e.Purpose = AchPaymentPurpose.Payroll;
            e.EntryDescription = kind == "Micro" ? "ACCTVERIFY" : "PRENOTE";
            e.Addenda05 = null;
            if (kind == "Prenote")
            {
                e.Amount = 0;
                e.TransactionCode = e.TransactionCode == AchTransactionCode.SavingsCredit
                    ? AchTransactionCode.SavingsPrenote : AchTransactionCode.CheckingPrenote;
            }
        }
        db.AchEntries.Add(e);
        db.AchLinks.Add(new AchLink { BankId = e.OriginatingBankId, EntryId = e.Id, SourceId = source.Id, Kind = kind });
        return e;
    }

    public static Task RunPlans(IDbContextFactory<BankingDbContext> factory, CancellationToken token) =>
        AchProcessing.Atomic(factory, async db =>
        {
            var now = await AchProcessing.Clock(db, token);
            var date = DateOnly.FromDateTime(now.UtcDateTime);
            if (!AchBusinessCalendar.IsBankingDay(date)) return;
            var plans = await db.AchPlans.Where(x => x.Active && x.EveryDays > 0 && x.NextDate <= date).ToListAsync(token);
            foreach (var plan in plans)
            {
                var e = await db.AchEntries.SingleAsync(x => x.Id == plan.EntryId && x.OriginatingBankId == plan.BankId, token);
                var draft = Copy(db, e, date, plan.Actor, "Scheduled");
                AchProcessing.Log(db, plan.BankId, draft.Id, "Scheduled", plan.Label, now, plan.Actor);
                // A clock jump produces one reviewable draft rather than a burst of backdated payments.
                plan.NextDate = date.AddDays(plan.EveryDays);
                if (!AchBusinessCalendar.IsBankingDay(plan.NextDate))
                    plan.NextDate = AchBusinessCalendar.NextBankingDay(plan.NextDate);
            }
        }, token);
}
