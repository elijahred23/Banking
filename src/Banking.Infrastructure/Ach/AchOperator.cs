using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed class AchOperator(IDbContextFactory<BankingDbContext> factory, NachaFileParser parser)
{
    public Task Receive(AchFileEnvelope envelope, CancellationToken token) =>
        AchProcessing.Atomic(factory, async db =>
        {
            var file = await db.AchFiles.SingleOrDefaultAsync(x => x.Id == envelope.FileId
                && x.OriginatingBankId == envelope.OriginatingBankId, token);
            if (file?.Status != "SentToOperator") return;
            if (file.RawNachaPayload != envelope.NachaPayload)
                throw new InvalidOperationException("Transport payload differs from the preserved ACH file.");
            var result = parser.Validate(envelope.NachaPayload);
            var duplicate = await db.AchFiles.AnyAsync(x => x.Id != file.Id && x.OriginatingBankId == file.OriginatingBankId
                && x.RawNachaPayload == file.RawNachaPayload && x.Status != "Ready" && x.Status != "Rejected"
                && x.CreatedDate < file.CreatedDate, token);
            var accepted = result.IsValid && !duplicate;
            file.Status = accepted ? "ACK pending" : "Reject pending";
            var detail = duplicate ? "Duplicate ACH file." : accepted ? "File accepted for scheduling." : string.Join(" ", result.Errors);
            db.OutboxMessages.Add(Outbox.Message(Queues.AchInbound,
                new AchOperatorResult(file.Id, accepted, detail, []), file.OriginatingBankId));
        }, token);

    public Task Acknowledge(AchOperatorResult result, CancellationToken token) =>
        AchProcessing.Atomic(factory, async db =>
        {
            var file = await db.AchFiles.Include(x => x.Batches).ThenInclude(x => x.Entries)
                .SingleOrDefaultAsync(x => x.Id == result.FileId, token);
            if (file == null || file.Status != (result.Accepted ? "ACK pending" : "Reject pending")) return;
            var now = await AchProcessing.Clock(db, token);
            var timed = await db.AchDeskSettings.AnyAsync(x => x.BankId == file.OriginatingBankId && x.Timed, token);
            var destinations = await db.Banks.Select(x => new { x.Id, x.RoutingNumber })
                .ToDictionaryAsync(x => x.Id, x => x.RoutingNumber, token);
            var companies = await db.AchCompanies.Where(x => x.BankId == file.OriginatingBankId).ToListAsync(token);
            var flows = await (from f in db.AchFlows
                               join e in db.AchEntries on f.EntryId equals e.Id
                               where e.Batch!.AchFileId == file.Id
                               select f).ToDictionaryAsync(x => x.EntryId, token);
            var accepted = 0;
            foreach (var batch in file.Batches)
            {
                var company = companies.SingleOrDefault(x => string.Equals(x.CompanyId, batch.CompanyId, StringComparison.OrdinalIgnoreCase));
                var valid = result.Accepted && company?.Active != false && batch.Entries.All(e =>
                    e.Purpose == AchPaymentPurpose.TaxPaymentEftps || e.ReceivingBankId.HasValue &&
                    destinations.GetValueOrDefault(e.ReceivingBankId.Value) == e.ReceivingRoutingNumber);
                batch.Status = valid ? "Accepted" : "Rejected";
                foreach (var entry in batch.Entries)
                {
                    if (!flows.TryGetValue(entry.Id, out var flow))
                    {
                        flow = new AchFlow { EntryId = entry.Id };
                        db.AchFlows.Add(flow);
                    }
                    if (!valid)
                    {
                        flow.Stage = "Rejected";
                        flow.Reason = result.Accepted ? "Batch rejected. Unknown participant or suspended company."
                            : result.Message[..Math.Min(350, result.Message.Length)];
                        entry.Status = AchEntryStatus.Rejected;
                        var account = await db.Accounts.SingleAsync(x => x.Id == entry.OriginatingAccountId
                            && x.Customer.BankId == file.OriginatingBankId, token);
                        AchProcessing.Release(account, entry, flow.Fee);
                        continue;
                    }
                    accepted++;
                    var schedule = AchSchedule.Select(now, entry.EffectiveEntryDate, entry.Amount, company?.SameDay ?? true);
                    flow.Accepted = now;
                    flow.Timed = timed;
                    flow.Window = timed ? schedule.Window : "Accelerated";
                    flow.DistributionDue = timed ? schedule.Distribution : now;
                    flow.SettlementDue = timed ? schedule.Settlement : now;
                    flow.Stage = "Accepted";
                }
            }
            file.Status = accepted > 0 ? "Accepted" : "Rejected";
            AchProcessing.Log(db, file.OriginatingBankId, null, file.Status, $"{file.Id} · {result.Message} {accepted} scheduled.", now, "FedACH");
        }, token);

    // Each pass commits exactly one phase per instruction. SQL, not a timer in memory, owns deadlines.
    public Task Advance(CancellationToken token) => AchProcessing.Atomic(factory, async db =>
    {
        var now = await AchProcessing.Clock(db, token);
        var due = await (from f in db.AchFlows
                         join e in db.AchEntries on f.EntryId equals e.Id
                         where f.Stage == "Distributed" && f.SettlementDue <= now || f.Stage == "Return scheduled" && f.ReturnDue <= now
                         orderby f.SettlementDue, e.Id
                         select new { Flow = f, Entry = e }).ToListAsync(token);
        foreach (var group in due.GroupBy(x => new
        {
            x.Entry.OriginatingBankId,
            x.Entry.ReceivingBankId,
            Prenote = AchRules.Prenote(x.Entry.TransactionCode),
            Credit = AchRules.IsCredit(x.Entry.TransactionCode),
            Return = x.Flow.Stage == "Return scheduled",
            Due = x.Flow.Stage == "Return scheduled" ? x.Flow.ReturnDue : x.Flow.SettlementDue,
            Treasury = x.Entry.Purpose == AchPaymentPurpose.TaxPaymentEftps
        }))
        {
            var id = Guid.NewGuid();
            var amount = group.Sum(x => x.Entry.Amount);
            if (amount == 0)
            {
                foreach (var row in group)
                {
                    row.Flow.Stage = "Awaiting RDFI";
                    row.Flow.Settled = now;
                    row.Entry.Status = AchEntryStatus.Settled;
                }
                continue;
            }
            var sender = await db.Banks.SingleAsync(x => x.Id == group.Key.OriginatingBankId, token);
            var outgoing = group.Key.Credit != group.Key.Return;
            var delta = outgoing ? -amount : amount;
            sender.MasterAccountBalance += delta;
            if (group.Key.Treasury)
                BalanceReceipts.Treasury(db, id, sender, delta);
            else
            {
                var receiver = await db.Banks.SingleAsync(x => x.Id == group.Key.ReceivingBankId, token);
                receiver.MasterAccountBalance -= delta;
                BalanceReceipts.Interbank(db, id, PaymentRail.Ach, outgoing ? sender : receiver,
                    outgoing ? receiver : sender, amount, group.Key.Return ? "Return" : "Settlement");
            }
            foreach (var row in group)
                await AchAccounting.Settle(db, row.Entry, row.Flow, id, group.Key.Return, now, token);
        }
        if (due.Count > 0)
        {
            await db.SaveChangesAsync(token);
            var ids = due.Select(x => x.Entry.AchBatchId).Distinct().ToList();
            var files = await db.AchFiles.Include(x => x.Batches).ThenInclude(x => x.Entries)
                .Where(x => x.Status == "Accepted" && x.Batches.Any(b => ids.Contains(b.Id))).ToListAsync(token);
            foreach (var file in files)
            {
                foreach (var b in file.Batches.Where(b => b.Status == "Accepted" &&
                    b.Entries.All(e => e.Status != AchEntryStatus.SentToOperator))) b.Status = "Settled";
                if (file.Batches.Any(b => b.Status == "Accepted")) continue;
                file.Status = "Settled";
                db.OutboxMessages.Add(Outbox.Message(Queues.AchSettled, new { FileId = file.Id }, file.OriginatingBankId));
            }
        }
        var distribute = await db.AchFlows.Where(x => x.Stage == "Accepted" && x.DistributionDue <= now).ToListAsync(token);
        foreach (var flow in distribute)
        {
            flow.Stage = "Distributed";
            flow.Distributed = now;
        }
    }, token);
}
