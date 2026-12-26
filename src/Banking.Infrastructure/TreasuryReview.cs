using Banking.Domain;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;

namespace Banking.Infrastructure;

// Runs inside the report worker's existing bank-scoped, serializable transaction.
internal sealed class TreasuryReview
{
    internal sealed record Finding(string Reference, string Summary, string Rail, Guid? Id = null,
        string? Controller = null, decimal? Amount = null, OperationsCaseSeverity Severity = OperationsCaseSeverity.Medium);

    public List<Finding> Findings { get; } = [];
    public List<BankReportMetric> Metrics { get; } = [];
    public List<BankReportSection> Sections { get; } = [];
    public int Checked { get; private set; }

    private void Money(string label, decimal amount, string hint) =>
        Metrics.Add(new(label, amount.ToString("C", CultureInfo.GetCultureInfo("en-US")), hint));

    public async Task<TreasuryPackage> CaptureAsync(BankingDbContext db, BankReportRun run, CancellationToken ct)
    {
        var bank = run.BankId;
        var snapshot = await TreasuryReader.ReadPosition(db, bank, ct);
        var day = DateOnly.FromDateTime(snapshot.Now.UtcDateTime);
        var projection = TreasuryForecast.Project(snapshot.Now, snapshot.Cash, 0m, snapshot.Movements);
        Money("Observed cash", snapshot.Cash, "Master account at capture");
        Money("Projected low", projection.Low, "Through midnight UTC, before any new borrowing");
        Money("Projected closing cash", projection.Closing, "Includes expected inflows and outflows");
        Money("Funding gap", projection.Shortfall, "Cash below zero. Daylight credit is separate.");
        Money("Awaiting approval", snapshot.Candidates.Sum(x => x.Amount), "Excluded from projected cash");
        Money("Daylight limit", snapshot.DaylightLimit, "Fedwire capacity only");
        Checked += snapshot.Movements.Count + snapshot.Candidates.Count;
        if (projection.Shortfall > 0)
        {
            var breach = projection.FirstBreach?.At ?? snapshot.Now;
            Findings.Add(new($"cash:{day:yyyyMMdd}",
                $"Projected cash deficit of {projection.Shortfall:N2} USD. First breach at {breach:u}. Review funding before release.",
                "Treasury", Amount: projection.Shortfall, Severity: OperationsCaseSeverity.High));
        }

        var previous = await db.BankReportRuns.AsNoTracking().Where(r => r.BankId == bank && r.TaskId == run.TaskId
                && r.Id != run.Id && r.Kind == BankReportKind.TreasuryReview && r.Status == ReportRunStatus.Succeeded
                && r.ReportJson != null && r.CompletedAt <= run.RequestedAt)
            .OrderByDescending(r => r.CompletedAt).ThenByDescending(r => r.Id)
            .Select(r => new { r.Id, r.ReportJson }).FirstOrDefaultAsync(ct);
        var prior = previous == null ? null : JsonSerializer.Deserialize<BankReportDocument>(previous.ReportJson!);
        var comparison = new List<BankReportRow>();
        if (previous != null && prior?.Treasury is { } baseline && prior.BankId == bank
            && prior.LabTime <= snapshot.Now && prior.LabTime.UtcDateTime.Date == snapshot.Now.UtcDateTime.Date)
        {
            var expected = baseline.ExpectedAt(snapshot.Now);
            Money("Previously forecast cash", expected, $"Based on the {prior.LabTime:u} lab snapshot");
            Money("Cash variance", snapshot.Cash - expected, "Observed less expected at this lab time");
            comparison.Add(new("Prior report", "Same lab date",
                $"Expected cash at {snapshot.Now:u} from the previous successful run. New activity or timing can change the result.",
                expected, previous.Id, "Reports"));
        }
        else if (previous != null && prior?.Treasury is { } lastDay && prior.BankId == bank
            && prior.LabTime.UtcDateTime.Date < snapshot.Now.UtcDateTime.Date)
        {
            var close = lastDay.ExpectedAt(new DateTimeOffset(prior.LabTime.UtcDateTime.Date.AddDays(1), TimeSpan.Zero));
            Money("Prior projected close", close, $"Forecast for {prior.LabTime.UtcDateTime:yyyy-MM-dd} UTC");
            Money("Change from projected close", snapshot.Cash - close, "Includes subsequent activity between observations");
            comparison.Add(new("Prior report", "Earlier lab date",
                $"Projected close for {prior.LabTime.UtcDateTime:yyyy-MM-dd} UTC. Current cash includes activity since that cutoff.",
                close, previous.Id, "Reports"));
        }
        else Metrics.Add(new("Cash variance", "Baseline", "No earlier forecast available for this task and lab time"));
        comparison.AddRange(projection.Windows.Take(200).Select(w => new BankReportRow($"{w.At:u}", "Projected balance",
            $"In {w.In:N2} USD, out {w.Out:N2} USD. {w.Drivers}", w.Balance)));
        Sections.Add(new("Funding windows", "Each amount is the projected master-account balance after that window. Up to 200 windows shown.", comparison));

        await Maturities(db, bank, day, ct);
        var drafts = await Statements(db, bank, snapshot.Now, ct);
        return new(snapshot.Cash, projection.Windows.Select(w => new ForecastPoint(w.At, w.Balance)).ToArray(), drafts);
    }

    private async Task Maturities(BankingDbContext db, Guid bank, DateOnly day, CancellationToken ct)
    {
        var horizon = AchBusinessCalendar.NextBankingDay(day);
        var trades = await db.FedFundsTrades.AsNoTracking().Include(t => t.Obligations)
            .Where(t => (t.BorrowerBankId == bank || t.LenderBankId == bank)
                && (t.Status == FedFundsTradeStatus.FundingException || t.Status == FedFundsTradeStatus.Overdue
                    || t.Status == FedFundsTradeStatus.MaturityDue || t.Status == FedFundsTradeStatus.Active
                        && (t.MaturityDate <= horizon || t.Obligations.Any(o => o.Status == FedFundsObligationStatus.Failed))))
            .OrderBy(t => t.MaturityDate).ThenBy(t => t.Id).ToListAsync(ct);
        var rows = new List<BankReportRow>();
        foreach (var trade in trades)
        {
            var side = trade.BorrowerBankId == bank ? "Borrower" : "Lender";
            var reason = TreasuryReviewPolicy.ExceptionReason(trade, day);
            var paid = trade.Obligations.Count(o => o.Type != FedFundsObligationType.Funding
                && o.Status == FedFundsObligationStatus.Settled);
            var detail = $"{side}. Maturity {trade.MaturityDate:yyyy-MM-dd}. Settled repayment obligations {paid}. Amount is original principal.";
            rows.Add(new($"Trade {trade.Id.ToString("N")[..8]}", reason ?? trade.Status.ToString(), detail,
                trade.Principal, trade.Id, "FedFunds"));
            if (reason != null)
                Findings.Add(new($"trade:{trade.Id:N}", $"{reason}. {detail}", "FedFunds",
                    trade.Id, "FedFunds", trade.Principal, OperationsCaseSeverity.High));
        }
        Checked += trades.Count;
        Metrics.Add(new("Trade exceptions", Findings.Count(x => x.Rail == "FedFunds").ToString(), "Funding or maturity review"));
        Sections.Add(new("Federal funds", $"Maturities through {horizon:yyyy-MM-dd} and exceptions on either side of the trade. Up to 200 shown.", rows.Take(200).ToArray()));
    }

    private async Task<List<StatementDraft>> Statements(BankingDbContext db, Guid bank, DateTimeOffset clock, CancellationToken ct)
    {
        var positions = await CorrespondentPlatformService.ReadPositionsAsync(db, bank, ct);
        var accounts = await db.CorrespondentAccounts.AsNoTracking()
            .Where(a => a.IssuerBankId == bank || a.RespondentBankId == bank).ToDictionaryAsync(a => a.Id, ct);
        var rows = new List<BankReportRow>();
        var drafts = new List<StatementDraft>();
        var matched = 0;
        foreach (var item in positions.OrderBy(p => p.AccountId))
        {
            var account = accounts[item.AccountId];
            var issuer = account.IssuerBankId == bank;
            var position = item.Position;
            var role = issuer ? "Issuer" : "Respondent";
            var state = position.Findings.Count > 0 ? "Control exception"
                : position.MirrorDifference != 0 ? "Mirror difference" : "Matched";
            if (state == "Matched") matched++;
            rows.Add(new($"{role} {account.Id.ToString("N")[..8]}", state,
                $"Issuer {position.LedgerBalance:N4}, respondent {position.RespondentLedgerBalance:N4}. {string.Join(" ", position.Findings.Take(3))}",
                position.MirrorDifference));
            if (position.Findings.Count > 0)
            {
                var summary = position.Findings[0];
                Findings.Add(new($"position:{account.Id:N}", summary[..Math.Min(240, summary.Length)], "Correspondent"));
                continue;
            }
            if (!issuer || account.CreatedAt > clock) continue;
            var draft = await StatementGenerationService.DraftAsync(db, bank, account, clock, ct);
            if (draft.GenerationDifference != 0)
            {
                Findings.Add(new($"draft:{account.Id:N}:{draft.PeriodEnd:yyyyMMdd}",
                    $"Draft held for a ledger difference of {draft.GenerationDifference:N4} USD.", "Statements"));
                continue;
            }
            drafts.Add(new(account.Id, draft.StatementNumber, draft.PeriodStart, draft.PeriodEnd,
                draft.OpeningBalance, draft.TotalCredits, draft.TotalDebits, draft.ClosingBalance,
                draft.Entries.Count, CamtStatementBuilder.Build(draft)));
        }
        Checked += positions.Count;
        Metrics.Add(new("Matched positions", $"{matched} of {positions.Count}", "Mirror differences may reflect delivery timing"));
        Metrics.Add(new("Statement drafts", drafts.Count.ToString(), "Masked issuer previews only"));
        Sections.Add(new("Correspondent positions", "Amount is the issuer ledger less the respondent ledger. Up to 200 accounts shown.", rows.Take(200).ToArray()));

        var history = await db.AccountStatements.AsNoTracking().Where(s => s.IssuerBankId == bank
                || s.RecipientBankId == bank && db.StatementDeliveries.Any(d => d.StatementId == s.Id
                    && d.RecipientBankId == bank && d.Status == StatementDeliveryStatus.Delivered))
            .OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.SequenceNumber).Take(200)
            .Select(s => new
            {
                s.Id, s.StatementNumber, s.ClosingBalance, s.GenerationDifference, s.Kind,
                Delivery = db.StatementDeliveries.FirstOrDefault(d => d.StatementId == s.Id),
                Review = db.StatementReconciliations.Where(r => r.BankId == bank && r.StatementId == s.Id)
                    .OrderByDescending(r => r.CreatedAt).Select(r => (StatementReconciliationStatus?)r.Status).FirstOrDefault()
            }).ToListAsync(ct);
        Checked += history.Count;
        Sections.Add(new("Statement delivery history", "Latest 200 issued or received statements. Drafts have no delivery record.",
            history.Select(s => new BankReportRow(s.StatementNumber,
                s.GenerationDifference != 0 ? "Held" : s.Delivery?.Status.ToString() ?? "No delivery record",
                $"Attempts {s.Delivery?.AttemptCount ?? 0}. Delivered {s.Delivery?.DeliveredAt?.ToString("u") ?? "pending"}. Reconciliation {s.Review?.ToString() ?? "unreviewed"}.",
                s.Kind == StatementKind.Notification ? null : s.ClosingBalance, s.Id, "Statements")).ToArray()));
        return drafts;
    }
}
