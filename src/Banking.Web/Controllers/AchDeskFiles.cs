using System.Text;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Banking.Web.Controllers;

public sealed partial class AchDeskController
{
    [HttpGet, Authorize(Roles = BankSecurity.Operations)]
    public async Task<IActionResult> Distribution(Guid id, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var visible = from f in db.AchFlows
                      join e in db.AchEntries on f.EntryId equals e.Id
                      where e.ReceivingBankId == bank && e.Batch!.AchFileId == id && f.Distributed != null
                      select e.Id;
        var file = await db.AchFiles.AsNoTracking().Where(x => x.Id == id &&
                x.Batches.Any(b => b.Entries.Any(e => visible.Contains(e.Id))))
            .Include(x => x.OriginatingBank)
            .Include(x => x.Batches.Where(b => b.Entries.Any(e => visible.Contains(e.Id))))
            .ThenInclude(x => x.Entries.Where(e => visible.Contains(e.Id))).SingleOrDefaultAsync(token);
        if (file == null) return NotFound();
        var routing = await db.Banks.Where(x => x.Id == bank).Select(x => x.RoutingNumber).SingleAsync(token);
        return File(Encoding.UTF8.GetBytes(AchDeliveryFile.Incoming(file, routing)), "text/plain", $"incoming-{id:N}.ach");
    }

    [HttpGet, Authorize(Roles = BankSecurity.Operations)]
    public async Task<IActionResult> ExceptionFile(Guid id, bool noc, CancellationToken token)
    {
        await using var db = await factory.CreateDbContextAsync(token);
        var bank = await ActiveBank.ResolveAsync(HttpContext, db, token);
        var row = await (from f in db.AchFlows
                         join e in db.AchEntries on f.EntryId equals e.Id
                         where e.Id == id && (e.OriginatingBankId == bank || e.ReceivingBankId == bank && f.Distributed != null)
                         select new { e, f, e.OriginatingBank.RoutingNumber }).AsNoTracking().SingleOrDefaultAsync(token);
        if (row == null || row.e.TraceNumber == null) return NotFound();
        var change = noc ? await db.AchNotificationsOfChange.FirstOrDefaultAsync(x => x.AchEntryId == id, token) : null;
        if (noc ? change == null : row.f.ReturnDue == null) return NotFound();
        var data = AchDeliveryFile.Exception(row.e, row.RoutingNumber, change?.ChangeCode ?? row.f.ReturnCode,
            change?.CorrectedData, change?.ReceivedDate ?? row.f.Returned ?? row.f.ReturnDue!.Value);
        return File(Encoding.UTF8.GetBytes(data), "text/plain", $"{(noc ? "noc" : "return")}-{id:N}.ach");
    }
}
