using Banking.Domain;
using Microsoft.EntityFrameworkCore;

namespace Banking.Infrastructure;

public sealed record EnrolledPayment(Guid? ItemId, string Rail);

public static class BankDayReader
{
    public static async Task<BankDayProgress> ReadAsync(BankingDbContext db, Guid bank, DateOnly day,
        DateOnly today, CancellationToken token)
    {
        var enrolled = await db.Set<LabDecision>().Where(x => x.BankId == bank && x.Day == day && x.Step == "Generate")
            .OrderBy(x => x.At).Select(x => new EnrolledPayment(x.ItemId, x.Rail)).ToListAsync(token);
        var items = await PaymentsAsync(db, bank, enrolled, today, token);
        return new(day, DateTimeOffset.UtcNow, items);
    }

    public static async Task<List<DayPayment>> PaymentsAsync(BankingDbContext db, Guid bank,
        List<EnrolledPayment> enrolled, DateOnly today, CancellationToken token)
    {
        var ids = enrolled.Select(x => x.ItemId).OfType<Guid>().ToArray();
        var wires = await db.WireTransfers.AsNoTracking().Where(w => w.BankId == bank && ids.Contains(w.Id)
            && w.Direction == WireDirection.Outgoing)
            .Select(w => new
            {
                Wire = w,
                Delivered = db.MessageDeliveries.Any(d => d.WireTransferId == w.Id && d.Status == DeliveryStatus.Delivered),
                Accepted = w.Events.Any(e => e.EventType == "AcceptedByFed"),
                Settled = w.Rail == PaymentRail.SwiftCbprPlus
                    ? w.Status == WireStatus.Settled && db.PaymentRoutes.Any(r => r.PaymentId == w.Id && r.OriginBankId == bank
                        && r.RouteStatus == PaymentRouteStatuses.Completed)
                    : db.FedSettlements.Any(s => s.CorrelationId == w.CorrelationId && s.StatusCode == "ACSC"),
                // Only expose the matching receipt flag for this bank's outgoing instruction.
                Posted = db.WireTransfers.Any(r => r.BankId == w.ReceiverBankId && r.SenderBankId == bank
                    && r.Direction == WireDirection.Incoming && r.CorrelationId == w.CorrelationId && r.Status == WireStatus.Completed)
            }).ToListAsync(token);
        var payments = wires.ToDictionary(x => x.Wire.Id, x =>
            DayPayment.Wire(x.Wire, x.Delivered, x.Accepted, x.Settled, x.Posted));
        var entries = await db.AchEntries.AsNoTracking().Where(e => e.OriginatingBankId == bank && ids.Contains(e.Id))
            .Select(e => new { Entry = e, Flow = db.AchFlows.FirstOrDefault(f => f.EntryId == e.Id) }).ToListAsync(token);
        foreach (var e in entries) payments[e.Entry.Id] = DayPayment.Ach(e.Entry, e.Flow, today);

        var checks = await db.CheckDeposits.AsNoTracking().Where(c => c.DepositoryBankId == bank && ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Status, c.CheckCashLetterId, c.ReturnCode }).ToListAsync(token);
        foreach (var c in checks)
            payments[c.Id] = DayPayment.Check(c.Id, c.Status, c.CheckCashLetterId.HasValue, c.ReturnCode);

        var references = ids.Select(x => x.ToString()).ToArray();
        var cases = await db.OperationsCases.Where(c => c.BankId == bank && c.Status != OperationsCaseStatus.Resolved
            && references.Contains(c.Reference)).Select(c => c.Reference).ToListAsync(token);
        return enrolled.Select(x => x.ItemId is Guid id && payments.TryGetValue(id, out var item) && item.Rail == x.Rail
            ? item with { OpenCase = cases.Contains(id.ToString(), StringComparer.OrdinalIgnoreCase) }
            : DayPayment.Unknown(x.Rail)).ToList();
    }
}
