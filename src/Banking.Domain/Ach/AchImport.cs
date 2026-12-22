using System.Globalization;

namespace Banking.Domain;

public static class AchImport
{
    public static IReadOnlyList<AchEntry> Read(string payload, string routing, DateOnly day)
    {
        var lines = payload.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length is 0 or > 2000) throw new FormatException("Supply 1 to 2,000 records.");
        var csv = lines[0] == "Company,CompanyId,Name,Routing,Account,Amount,Date";
        var entries = csv ? Payroll(lines.Skip(1)) : Nacha(payload, lines, routing);
        if (entries.Count == 0) throw new FormatException("No entries found.");
        foreach (var e in entries)
        {
            if (e.CompanyName.Length is 0 or > 16 || e.CompanyId.Length is 0 or > 10 || e.ReceiverName.Length is 0 or > 22
                || e.Amount > 99999999.99m || e.EntryDescription == "TAXPAYMENT")
                throw new FormatException("Check company, ID, beneficiary and amount. Use the separate EFTPS form for taxes.");
            var error = AchRules.Validate(e, day).FirstOrDefault();
            if (error != null) throw new FormatException(error.Message);
        }
        return entries;
    }

    private static List<AchEntry> Payroll(IEnumerable<string> lines)
    {
        var entries = new List<AchEntry>();
        foreach (var line in lines)
        {
            var f = line.Split(',', StringSplitOptions.TrimEntries);
            if (f.Length != 7 || !decimal.TryParse(f[5], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
                || !DateOnly.TryParseExact(f[6], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                throw new FormatException($"Invalid payroll row {entries.Count + 2}. Use plain values without embedded commas.");
            entries.Add(new()
            {
                CompanyName = f[0],
                CompanyId = f[1],
                ReceiverName = f[2],
                ReceivingRoutingNumber = f[3],
                ReceivingAccountNumber = f[4],
                Amount = amount,
                EffectiveEntryDate = date,
                Purpose = AchPaymentPurpose.Payroll,
                EntryDescription = "PAYROLL",
                TransactionCode = AchTransactionCode.CheckingCredit,
                SecCode = AchStandardEntryClass.Ppd
            });
        }
        return entries;
    }

    private static List<AchEntry> Nacha(string payload, string[] lines, string routing)
    {
        var validation = new NachaFileParser().Validate(payload);
        if (!validation.IsValid) throw new FormatException(string.Join(" ", validation.Errors.Take(3)));
        if (lines[0].Substring(14, 9) != routing) throw new FormatException("File origin must match the active bank.");
        var entries = new List<AchEntry>();
        string? header = null;
        foreach (var line in lines)
        {
            if (line[0] == '5') header = line;
            if (line[0] == '8') header = null;
            if (line[0] == '7') entries[^1].Addenda05 = line.Substring(3, 80).Trim();
            if (line[0] != '6') continue;
            if (header == null || header.Substring(79, 8) != routing[..8] ||
                !Enum.TryParse<AchStandardEntryClass>(header.Substring(50, 3), true, out var sec) || !Enum.IsDefined(sec)
                || !DateOnly.TryParseExact("20" + header.Substring(69, 6), "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date)) throw new FormatException("Invalid batch bank, SEC class or effective date.");
            var code = (AchTransactionCode)int.Parse(line.Substring(1, 2), CultureInfo.InvariantCulture);
            entries.Add(new()
            {
                CompanyName = header.Substring(4, 16).Trim(),
                CompanyId = header.Substring(40, 10).Trim(),
                SecCode = sec,
                EntryDescription = header.Substring(53, 10).Trim(),
                EffectiveEntryDate = date,
                ReceiverName = line.Substring(54, 22).Trim(),
                ReceivingRoutingNumber = line.Substring(3, 9),
                ReceivingAccountNumber = line.Substring(12, 17).Trim(),
                TransactionCode = code,
                Amount = decimal.Parse(line.Substring(29, 10), CultureInfo.InvariantCulture) / 100m,
                Purpose = sec is AchStandardEntryClass.Ccd or AchStandardEntryClass.Ctx ? AchPaymentPurpose.VendorPayment
                    : AchRules.IsCredit(code) ? AchPaymentPurpose.Payroll : AchPaymentPurpose.ConsumerDebit
            });
        }
        return entries;
    }
}
