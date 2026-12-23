namespace Banking.Domain;

public sealed record AchEntryProfile(AchPaymentPurpose Purpose, AchStandardEntryClass Sec, AchTransactionCode Code)
{
    public static IEnumerable<AchEntryProfile> Standard()
    {
        foreach (var code in Enum.GetValues<AchTransactionCode>().Where(code => !AchRules.Prenote(code)))
        {
            if (AchRules.IsCredit(code))
                yield return new(AchPaymentPurpose.Payroll, AchStandardEntryClass.Ppd, code);
            else
                foreach (var sec in new[] { AchStandardEntryClass.Ppd, AchStandardEntryClass.Web, AchStandardEntryClass.Tel })
                    yield return new(AchPaymentPurpose.ConsumerDebit, sec, code);
            yield return new(AchPaymentPurpose.VendorPayment, AchStandardEntryClass.Ccd, code);
            yield return new(AchPaymentPurpose.VendorPayment, AchStandardEntryClass.Ctx, code);
        }
    }

    public int SampleLimitCents(decimal available, AchCompany? company)
    {
        var funds = available - (company?.Fee ?? 0m);
        if (funds < 0) return 0;
        var limit = Math.Min(10m, company?.PerEntry ?? 10m);
        if (AchRules.IsCredit(Code)) limit = Math.Min(limit, funds);
        return (int)(Math.Max(0m, limit) * 100);
    }
}
