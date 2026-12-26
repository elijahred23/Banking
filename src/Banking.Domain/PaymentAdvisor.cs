namespace Banking.Domain;

public enum RoutingPreference { Balanced, Fastest, Cheapest, ElectronicOnly, PaperOnly }

public sealed record RailQuote(string Rail, decimal Fee, DateTimeOffset Arrival, string Description,
    IReadOnlyList<string> Blockers)
{
    public bool Eligible => Blockers.Count == 0;
}

public sealed record RoutingAdvice(IReadOnlyList<RailQuote> Options, RailQuote? Winner, string Reason);

public static class PaymentAdvisor
{
    public static RoutingAdvice Compare(Bank sender, Bank receiver, Account account, decimal amount,
        DateTimeOffset now, DateTimeOffset? deadline, RoutingPreference preference,
        decimal pendingAch, bool enforceWindow, IReadOnlyList<AchCompany>? managedCompanies = null)
    {
        var options = new List<RailQuote>();
        var common = new List<string>();
        if (sender.Id == receiver.Id || sender.CountryCode != "US" || receiver.CountryCode != "US")
            common.Add("Choose two different US banks.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            common.Add("Enter a positive USD amount in whole cents.");
        if (account.Status != AccountStatus.Open) common.Add("Source account is not open.");
        else if (!AccountAvailabilityPolicy.CanDebit(account, amount))
            common.Add("Insufficient available customer funds after holds.");

        void Quote(string rail, decimal fee, DateTimeOffset arrival, string description,
            IEnumerable<string> issues, bool paper = false)
        {
            var blockers = common.Concat(issues).ToList();
            if (arrival > deadline) blockers.Add("Estimated delivery misses the deadline.");
            if (paper && preference == RoutingPreference.ElectronicOnly) blockers.Add("Electronic delivery required.");
            if (!paper && preference == RoutingPreference.PaperOnly) blockers.Add("Physical delivery required.");
            options.Add(new(rail, fee, arrival, description, blockers));
        }

        var instant = new List<string>();
        if (!sender.FedNowEnabled || !sender.FedNowSendEnabled) instant.Add("Sender cannot send FedNow payments.");
        if (!receiver.FedNowEnabled || !receiver.FedNowReceiveEnabled) instant.Add("Recipient bank cannot receive FedNow payments.");
        if (!sender.FedNowOnline || !receiver.FedNowOnline) instant.Add("A FedNow participant is offline.");
        if (amount > FedNowProfile.CustomerCreditTransferLimit) instant.Add("Above the FedNow transfer limit.");
        if (sender.MasterAccountBalance < amount) instant.Add("Insufficient master account funds for immediate settlement.");
        Quote("FedNow", .50m, now.AddSeconds(15), "Seconds · immediate settlement without credit.", instant);

        var wire = new List<string>();
        if (string.IsNullOrWhiteSpace(sender.FedParticipantId) || string.IsNullOrWhiteSpace(receiver.FedParticipantId))
            wire.Add("Missing Fedwire participant ID.");
        if (enforceWindow && !FedwireOperatingPolicy.IsTeachingWindow(now))
            wire.Add("Fedwire teaching window is closed.");
        if (!PaymentRiskPolicy.WithinFedwireLiquidity(sender, amount)) wire.Add("Insufficient funds including Fedwire credit.");
        Quote("Fedwire", 15m, now.AddMinutes(10), "Minutes · urgent transfer with access to Fedwire credit.", wire);

        var ach = new List<string>();
        if (!AbaRoutingNumberValidator.IsValid(receiver.RoutingNumber)) ach.Add("Invalid receiving ABA routing number.");
        if (amount > 99999999.99m) ach.Add("Amount exceeds the ACH entry field.");
        if (!PaymentRiskPolicy.WithinAchExposure(sender, pendingAch + amount)) ach.Add("Pending credits plus payment exceed ACH exposure limit.");
        var day = AchSchedule.Day(now);
        var standard = AchSchedule.Select(now, day, amount, false);
        var same = AchSchedule.Select(now, day, amount, true);
        var today = new List<string>(ach);
        if (managedCompanies != null)
        {
            var companies = managedCompanies.Where(c => c.Active && c.AccountId == account.Id
                && amount <= c.PerEntry && amount <= c.DailyCredits
                && amount + c.Fee <= account.AvailableBalance).ToList();
            if (companies.Count == 0)
            {
                const string issue = "No authorized active company covers this account, amount and fee.";
                ach.Add(issue);
                today.Add(issue);
            }
            else if (!companies.Any(c => c.SameDay)) today.Add("No eligible company enables same-day processing.");
        }
        if (amount > AchSchedule.SameDayLimit(day)) today.Add("Above the Same Day ACH limit.");
        if (!AchBusinessCalendar.IsBankingDay(day)) today.Add("Today is not an ACH banking day.");
        else if (AchSchedule.Select(now, day, .01m, true).Window == "Standard") today.Add("Final same-day cutoff has passed.");
        Quote("Same Day ACH", 1.50m, same.Settlement, same.Window == "Standard"
            ? "No same-day window. Time shown is the standard fallback."
            : $"Hours · batch window {same.Window}.", today);
        Quote("Standard ACH", .25m, standard.Settlement, "Next banking day · deferred batch settlement.", ach);
        Quote("Check", 2m, now.AddDays(5), "Physical delivery in five days. Clearing takes additional time.", [], true);

        var eligible = options.Where(x => x.Eligible);
        var (ranked, reason) = preference switch
        {
            RoutingPreference.Cheapest => (eligible.OrderBy(x => x.Fee), "Lowest eligible simulated fee."),
            RoutingPreference.Fastest => (eligible.OrderBy(x => x.Arrival), "Earliest eligible delivery."),
            RoutingPreference.PaperOnly => (eligible.OrderBy(x => x.Fee), "Physical delivery requested."),
            _ => (eligible.OrderBy(x => x.Fee + (decimal)(x.Arrival - now).TotalHours),
                "Lowest combined fee and waiting cost, valuing time at $1 per hour.")
        };
        return new(options, ranked.FirstOrDefault(), reason);
    }
}
