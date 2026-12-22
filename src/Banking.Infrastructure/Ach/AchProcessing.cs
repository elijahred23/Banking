using System.Data;
using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public static class AchProcessing
{
    public static async Task Atomic(IDbContextFactory<BankingDbContext> factory,
        Func<BankingDbContext, Task> action, CancellationToken token)
    {
        await using var probe = await factory.CreateDbContextAsync(token);
        await probe.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(token);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            await action(db);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
        });
    }

    public static Task<DateTimeOffset> Clock(BankingDbContext db, CancellationToken token) =>
        db.SimulationStates.Where(x => x.Name == "default").Select(x => x.CurrentUtc).SingleAsync(token);

    public static void Log(BankingDbContext db, Guid bank, Guid? entry, string kind, string detail,
        DateTimeOffset now, string actor = "ACH service") => db.AchActivities.Add(new()
        { BankId = bank, EntryId = entry, Kind = kind, Detail = detail[..Math.Min(500, detail.Length)], At = now, Actor = actor });

    public static void Release(Account account, AchEntry entry, decimal fee)
    {
        var held = (AchRules.IsCredit(entry.TransactionCode) ? entry.Amount : 0) + fee;
        if (account.HeldBalance < held) throw new InvalidOperationException("ACH hold discrepancy. Reconcile before release.");
        account.HeldBalance -= held;
    }

    public static async Task<string?> Screen(BankingDbContext db, AchEntry e, AchFlow flow,
        CancellationToken token)
    {
        var company = await db.AchCompanies.SingleOrDefaultAsync(x => x.BankId == e.OriginatingBankId
            && x.CompanyId == e.CompanyId, token);
        if (company == null)
        {
            if (await db.AchDeskSettings.AnyAsync(x => x.BankId == e.OriginatingBankId && x.Managed, token))
                return "Company onboarding required.";
            return null;
        }
        if (!string.Equals(company.Name, e.CompanyName, StringComparison.OrdinalIgnoreCase)) return "Company name does not match the registered ID.";
        if (!company.Active || company.AccountId != e.OriginatingAccountId
            || !company.Allowed.Split(',').Contains(e.SecCode.ToString(), StringComparer.OrdinalIgnoreCase)
            || company.Originator != "" && !string.Equals(company.Originator, e.CreatedBy, StringComparison.OrdinalIgnoreCase))
            return "Company suspended, account, maker or SEC class not authorized.";
        if (e.Amount > company.PerEntry) return "Company item limit exceeded.";
        var credit = AchRules.IsCredit(e.TransactionCode);
        var exposure = await db.AchEntries.AsNoTracking().Where(x => x.Id != e.Id && x.OriginatingBankId == e.OriginatingBankId
            && x.CompanyId == e.CompanyId && x.EffectiveEntryDate >= e.EffectiveEntryDate.AddDays(-29)
            && x.EffectiveEntryDate <= e.EffectiveEntryDate.AddDays(6) && x.Status != AchEntryStatus.Rejected
            && x.Status != AchEntryStatus.PendingApproval && x.Status != AchEntryStatus.Entered)
            .Select(x => new
            {
                x.TransactionCode,
                x.EffectiveEntryDate,
                x.Amount,
                x.ReceiverName,
                x.ReceivingRoutingNumber,
                x.ReceivingAccountNumber,
                x.Status,
                x.CreatedDate
            }).ToListAsync(token);
        var prior = exposure.Where(x => x.EffectiveEntryDate <= e.EffectiveEntryDate).ToList();
        // Future-dated entries may have been authorized before the new instruction.
        var peak = Enumerable.Range(0, 7).Max(offset => exposure.Where(x =>
            x.EffectiveEntryDate >= e.EffectiveEntryDate.AddDays(offset - 6) &&
            x.EffectiveEntryDate <= e.EffectiveEntryDate.AddDays(offset)).Sum(x => x.Amount));
        var today = prior.Where(x => x.EffectiveEntryDate == e.EffectiveEntryDate
            && AchRules.IsCredit(x.TransactionCode) == credit).ToList();
        if (peak + e.Amount > company.Rolling ||
            today.Sum(x => x.Amount) + e.Amount > (credit ? company.DailyCredits : company.DailyDebits))
            return "Daily or rolling seven-day exposure exceeded.";
        flow.Fee = AchRules.Prenote(e.TransactionCode) ? 0 : company.Fee;
        var needed = (credit ? e.Amount : 0) + flow.Fee;
        if (e.OriginatingAccount.AvailableBalance < needed || company.Prefund &&
            e.OriginatingAccount.CollectedBalance - e.OriginatingAccount.HeldBalance < needed)
            return "Insufficient available or prefunded cash including fees.";
        AchControl? auth = null;
        if (!credit)
        {
            var rules = await db.AchControls.Where(x => x.BankId == e.OriginatingBankId && x.CompanyId == e.CompanyId
                && x.AccountId == e.OriginatingAccountId && x.Routing == e.ReceivingRoutingNumber
                && x.Target == e.ReceivingAccountNumber && x.Active && x.Starts <= e.EffectiveEntryDate
                && x.Expires >= e.EffectiveEntryDate).ToListAsync(token);
            auth = rules.FirstOrDefault(x => (x.Kind == "Recurring" || x.Kind == "One time" &&
                (x.UsedBy == null || x.UsedBy == e.Id)) && x.Limit >= e.Amount);
            if (auth == null) return "Missing, expired, revoked or exhausted debit authorization.";
            if (e.SecCode == AchStandardEntryClass.Web && !rules.Any(x => x.Kind == "Verified"))
                return "WEB debit needs account verification evidence.";
            // Reserve a one-time mandate only once screening is complete.
            if (auth.Kind == "One time" && flow.RiskCleared) auth.UsedBy = e.Id;
        }
        if (flow.RiskCleared) return null;
        var flags = new List<string>();
        if (today.Any(x => x.Amount == e.Amount && x.ReceivingAccountNumber == e.ReceivingAccountNumber
            && x.ReceivingRoutingNumber == e.ReceivingRoutingNumber)) flags.Add("possible duplicate");
        if (e.Amount >= company.ReviewAbove) flags.Add("unusual amount");
        if (!prior.Any(x => x.ReceivingAccountNumber == e.ReceivingAccountNumber
            && x.ReceivingRoutingNumber == e.ReceivingRoutingNumber))
            flags.Add(prior.Any(x => x.ReceiverName == e.ReceiverName) ? "account changed" : "new beneficiary");
        if (prior.Count(x => x.CreatedDate > e.CreatedDate.AddMinutes(-5)) >= 10) flags.Add("high velocity");
        if (e.Purpose == AchPaymentPurpose.Payroll && prior.Count > 0 && e.Amount > 2 * prior.Average(x => x.Amount))
            flags.Add("payroll spike");
        if (prior.Count >= 5 && prior.Count(x => x.Status == AchEntryStatus.Returned) * 10 >= prior.Count)
            flags.Add("elevated return rate");
        if (company.Risk == "High") flags.Add("high risk company");
        if (flags.Count > 0)
        {
            flow.Stage = "Risk review";
            flow.Reason = string.Join(", ", flags);
        }
        else if (auth?.Kind == "One time") auth.UsedBy = e.Id;
        return null;
    }
}
