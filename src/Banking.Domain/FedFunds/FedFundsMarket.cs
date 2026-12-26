namespace Banking.Domain;

public sealed record MarketOffer(Guid BankId, string Bank, string Strategy, bool Borrow,
    decimal Rate, decimal Size, string? Blocker, DateTimeOffset Expires)
{
    public bool Eligible => Blocker == null;
}

public static class FedFundsMarket
{
    public const string Marker = "SimulatedDesk";
    public const decimal Minimum = 10_000m;
    public const decimal Maximum = 5_000_000m;

    public static DateOnly ValueDate(DateTimeOffset now, DateOnly[] holidays)
    {
        var day = DateOnly.FromDateTime(now.UtcDateTime);
        return FedFundsPolicy.IsBusinessDay(day, holidays) ? day : FedFundsPolicy.NextBusinessDay(day, holidays);
    }

    // Only coarse quote sizes and price bands leave a simulated desk.
    public static MarketOffer Quote(Bank desk, bool borrow, decimal amount, decimal commitments,
        FedFundsCreditLine? line, DateTimeOffset now, decimal reference)
    {
        var (strategy, buffer, spread) = desk.RoutingNumber switch
        {
            "990000002" => ("Conservative", 1_500_000m, .15m),
            "990000003" => ("Selective", 1_000_000m, .12m),
            "990000004" => ("Active lender", 1_000_000m, .04m),
            "990000005" => ("Reserve builder", 1_250_000m, .10m),
            _ => ("Balanced", 1_500_000m, .08m)
        };
        var free = desk.MasterAccountBalance - commitments - buffer;
        var pressure = free < 0 ? .20m : free < 1_000_000m ? .06m : free >= 3_000_000m ? -.04m : 0m;
        var capacity = borrow ? free : Math.Max(250_000m, buffer - free);
        var size = capacity switch
        {
            >= Maximum => Maximum,
            >= 2_500_000m => 2_500_000m,
            >= 1_000_000m => 1_000_000m,
            >= 500_000m => 500_000m,
            >= 250_000m => 250_000m,
            >= 100_000m => 100_000m,
            >= Minimum => Minimum,
            _ => 0m
        };
        var rate = decimal.Round(Math.Clamp(reference + pressure + (borrow ? spread : -spread), 0, 100), 8);
        var expiry = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero).AddMinutes((now.UtcDateTime.Hour * 2 +
            now.UtcDateTime.Minute / 30 + 1) * 30);
        var blocker = amount < Minimum || amount > size ? "Outside desk size" :
            line == null || !line.IsActive ? "Active lender credit line required" :
            line.ApprovedLimit - line.ReservedAmount < amount ? "Insufficient credit headroom" : null;
        return new(desk.Id, desk.Name, strategy, borrow, rate, size, blocker, expiry);
    }

    public static bool Accepts(MarketOffer offer, decimal proposedRate) =>
        offer.Eligible && proposedRate is >= 0 and <= 100 &&
        (offer.Borrow ? proposedRate >= offer.Rate : proposedRate <= offer.Rate);
}
