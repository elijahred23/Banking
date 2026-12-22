using Banking.Domain;

namespace Banking.Web.Models;

public sealed record ReserveParticipant(Guid Id, string Name, string Routing, string Participant);
public sealed record ReserveLine(Guid Journal, DateTimeOffset Time, Guid Key, PaymentRail Rail,
    string Movement, Guid Counterparty, decimal Delta, decimal Closing, string Result);
public sealed record ReserveInquiry(Guid Id, Guid Key, WireDirection Direction, decimal Amount,
    WireStatus State, string Decision, string Imad, string Omad, bool Posted);
public sealed record ReserveDashboard(string Name, DateOnly Day, DateTimeOffset Clock,
    ReservePosition Position, List<ReserveMandate> Changes, List<ReserveParticipant> Directory,
    List<ReserveLine> Lines, List<ReserveInquiry> Wires, decimal? Opening, decimal? Closing,
    decimal? LatestClosing, string? Search)
{
    public decimal Debits => -Lines.Where(x => x.Delta < 0).Sum(x => x.Delta);
    public decimal Credits => Lines.Where(x => x.Delta > 0).Sum(x => x.Delta);
    public bool Enforced => Changes.FirstOrDefault()?.EnforceWindow == true;
}
