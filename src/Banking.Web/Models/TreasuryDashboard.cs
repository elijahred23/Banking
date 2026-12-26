using Banking.Domain;
using Banking.Infrastructure;
using System.ComponentModel.DataAnnotations;

namespace Banking.Web.Models;

public sealed class TreasuryInputs
{
    [Range(typeof(decimal), "0", "999999999999999")]
    public decimal Target { get; set; }
    [Range(typeof(decimal), "0", "999999999999999")]
    public decimal Principal { get; set; }
    [Range(typeof(decimal), "0", "100")]
    public decimal Rate { get; set; }
    [EnumDataType(typeof(FedFundsQuoteSide))]
    public FedFundsQuoteSide Side { get; set; }
    [EnumDataType(typeof(TreasuryPriority))]
    public TreasuryPriority Priority { get; set; }
    public bool Stress { get; set; }
}

public sealed record TreasuryDashboard(TreasuryInputs Inputs, TreasurySnapshot Snapshot, TreasuryForecast Forecast,
    TreasuryForecast Scenario, DateOnly ValueDate, DateOnly Maturity, decimal Interest, decimal SuggestedCost,
    bool CanFundToday, ReleasePlan[] Plan);
