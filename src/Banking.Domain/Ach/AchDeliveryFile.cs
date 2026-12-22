namespace Banking.Domain;

// Teaching exports are rebuilt from durable entry and distribution evidence.
// They are never fed back into the forward-file consumer.
public static class AchDeliveryFile
{
    public static string Incoming(AchFile file, string routing)
    {
        file.ImmediateDestinationRoutingNumber = routing;
        var number = 0;
        foreach (var batch in file.Batches.OrderBy(x => x.BatchNumber)) batch.BatchNumber = ++number;
        var records = new NachaFileWriter().Write(file).Split(Environment.NewLine);
        records[0] = records[0].Remove(40, 23).Insert(40, "RDFI DISTRIBUTION".PadRight(23));
        return string.Join(Environment.NewLine, records);
    }

    public static string Exception(AchEntry source, string originRouting, string code,
        string? correction, DateTimeOffset created)
    {
        var noc = correction != null;
        var savings = source.TransactionCode is AchTransactionCode.SavingsDebit or AchTransactionCode.SavingsCredit;
        var originalCredit = AchRules.IsCredit(source.TransactionCode);
        var trace = source.ReceivingRoutingNumber[..8] + source.TraceNumber![^7..];
        var entry = new AchEntry
        {
            Id = source.Id,
            Amount = noc ? 0 : source.Amount,
            ReceivingRoutingNumber = originRouting,
            ReceivingAccountNumber = source.ReceivingAccountNumber,
            ReceiverName = source.ReceiverName,
            TransactionCode = originalCredit ? AchTransactionCode.CheckingDebit : AchTransactionCode.CheckingCredit,
            TraceNumber = trace,
            Addenda05 = "EXCEPTION",
            EntryDescription = noc ? "CORRECTION" : "RETURN"
        };
        var batch = new AchBatch
        {
            CompanyId = source.CompanyId,
            CompanyName = source.CompanyName,
            SecCode = source.SecCode,
            EffectiveEntryDate = AchSchedule.Day(created),
            BatchNumber = 1,
            Entries = [entry]
        };
        var file = new AchFile
        {
            Id = source.Id,
            CreatedDate = created,
            ImmediateDestinationRoutingNumber = "091000080",
            ImmediateOriginRoutingNumber = source.ReceivingRoutingNumber,
            Batches = [batch]
        };
        var lines = new NachaFileWriter().Write(file).Split(Environment.NewLine);
        var transaction = (savings ? 30 : 20) + (noc ? originalCredit ? 3 : 8 : originalCredit ? 1 : 6);
        lines[2] = lines[2].Remove(1, 2).Insert(1, transaction.ToString("D2"));
        if (noc) lines[1] = lines[1].Remove(50, 3).Insert(50, "COR");
        var detail = (correction ?? "").PadRight(44)[..44];
        lines[3] = (noc ? "798" : "799") + code + source.TraceNumber + "      "
            + source.ReceivingRoutingNumber[..8] + detail + trace;
        return string.Join(Environment.NewLine, lines);
    }
}
