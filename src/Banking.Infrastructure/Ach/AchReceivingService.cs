using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed class AchReceivingService(IDbContextFactory<BankingDbContext> factory)
{
    public Task Process(CancellationToken token) => AchProcessing.Atomic(factory, async db =>
    {
        var now = await AchProcessing.Clock(db, token);
        var work = await (from f in db.AchFlows
                          join e in db.AchEntries.Include(x => x.Batch) on f.EntryId equals e.Id
                          where f.Stage == "Awaiting RDFI"
                          orderby f.Settled, e.Id
                          select new { e, f }).Take(200).ToListAsync(token);
        foreach (var row in work)
        {
            var (e, f) = (row.e, row.f);
            var account = await AchAccounting.Receiver(db, e, token);
            var code = AchExceptions.CheckAccount(e, account);
            if (AchRules.Prenote(e.TransactionCode))
            {
                f.Stage = code == null ? "Prenote verified" : "Prenote failed";
                e.Status = code == null ? AchEntryStatus.Posted : AchEntryStatus.Returned;
                if (code != null)
                {
                    e.ReturnCode = f.ReturnCode = code;
                    f.Reason = AchExceptions.Reasons[code];
                    db.AchReturns.Add(new() { AchEntryId = e.Id, ReturnCode = code, Reason = f.Reason, ReceivedDate = now });
                }
                continue;
            }
            if (code == null && AchRules.IsDebit(e.TransactionCode))
            {
                var date = AchSchedule.Day(now);
                var rules = await db.AchControls.Where(x => x.BankId == e.ReceivingBankId && x.AccountId == account!.Id
                    && x.Active && x.Starts <= date && x.Expires >= date && (x.Kind == "Allow" || x.CompanyId == "*" || x.CompanyId == e.CompanyId.ToUpper()))
                    .ToListAsync(token);
                if (rules.Any(x => x.Kind == "Stop")) code = "R08";
                else if (rules.Any(x => x.Kind == "Block")) code = "R16";
                else if (f.ReleasedBy == "" && rules.Any(x => x.Kind is "Allow" or "Review")
                    && !rules.Any(x => x.Kind == "Allow" && (x.CompanyId == "*" || x.CompanyId.Equals(e.CompanyId, StringComparison.OrdinalIgnoreCase)) && x.Limit >= e.Amount))
                {
                    f.Stage = "Positive pay";
                    f.Reason = "Debit outside the account's permitted company or amount.";
                    continue;
                }
            }
            if (code != null)
            {
                RequestReturn(db, e, f, code);
                continue;
            }
            var credit = AchRules.IsCredit(e.TransactionCode);
            AchAccounting.PostReceiver(db, e, account, credit ? e.Amount : -e.Amount, false, f);
            if (!credit)
            {
                var origin = await db.Accounts.SingleAsync(x => x.Id == e.OriginatingAccountId
                    && x.Customer.BankId == e.OriginatingBankId, token);
                AchAccounting.PostOrigin(db, e, origin, -e.Amount, false, f);
            }
            f.Posted = now;
            f.Stage = "Posted";
            if (!f.Reason.Contains("Suspense")) f.Reason = "";
            e.Status = AchEntryStatus.Posted;
            var change = e.Scenario switch
            {
                AchProcessingScenario.NocCorrectedAccount => "C01",
                AchProcessingScenario.NocCorrectedRouting => "C02",
                AchProcessingScenario.NocCorrectedAccountAndRouting => "C03",
                _ => null
            };
            if (change != null)
            {
                var corrected = change == "C01" ? e.ReceivingAccountNumber.TrimStart('0') :
                    change == "C02" ? e.ReceivingRoutingNumber : e.ReceivingRoutingNumber + e.ReceivingAccountNumber;
                db.OutboxMessages.Add(Outbox.Message(Queues.AchNocInbound, new AchNocFile(e.Batch!.AchFileId!.Value,
                    [new(e.Id, change, corrected, "Verify the supplied correction before reuse.")]), e.OriginatingBankId));
            }
        }
    }, token);

    public static void RequestReturn(BankingDbContext db, AchEntry e, AchFlow f, string code)
    {
        f.ReturnCode = code;
        f.Stage = "Return sent";
        f.Reason = AchExceptions.Reasons[code];
        db.OutboxMessages.Add(Outbox.Message(Queues.AchReturnInbound, new AchReturnFile(e.Batch!.AchFileId!.Value,
            [new(e.Id, code, f.Reason)]), e.OriginatingBankId));
    }

    public Task ReceiveReturn(AchReturnFile file, CancellationToken token) => AchProcessing.Atomic(factory, async db =>
    {
        var now = await AchProcessing.Clock(db, token);
        foreach (var item in file.Returns)
        {
            var flow = await (from f in db.AchFlows
                              join e in db.AchEntries on f.EntryId equals e.Id
                              where e.Id == item.EntryId && e.Batch!.AchFileId == file.FileId
                              select f).SingleOrDefaultAsync(token);
            if (flow?.Stage != "Return sent" || flow.ReturnCode != item.ReturnCode) continue;
            flow.Stage = "Return scheduled";
            flow.ReturnDue = flow.Timed ? AchSchedule.Select(now, AchSchedule.Day(now), 0, true).Settlement : now;
        }
    }, token);

    public Task ReceiveChange(AchNocFile file, CancellationToken token) => AchProcessing.Atomic(factory, async db =>
    {
        foreach (var item in file.Notifications)
        {
            var e = await db.AchEntries.SingleOrDefaultAsync(x => x.Id == item.EntryId && x.Batch!.AchFileId == file.FileId, token);
            if (e?.Status != AchEntryStatus.Posted || item.ChangeCode is not ("C01" or "C02" or "C03")) continue;
            e.Status = AchEntryStatus.NocReceived;
            db.AchNotificationsOfChange.Add(new AchNotificationOfChange
            {
                AchEntryId = e.Id,
                ChangeCode = item.ChangeCode,
                CorrectedData = item.CorrectedData,
                Description = item.Description
            });
        }
    }, token);
}
