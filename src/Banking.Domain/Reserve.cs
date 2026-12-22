using System.ComponentModel.DataAnnotations;

namespace Banking.Domain;

// A single amount for both deposit liabilities makes an unbalanced journal unrepresentable.
public sealed class ReserveJournal
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid PaymentKey { get; init; }
    public PaymentRail Rail { get; init; }
    [MaxLength(16)] public required string Movement { get; init; }
    public Guid DebitBankId { get; init; }
    public Guid CreditBankId { get; init; }
    public decimal Amount { get; init; }
    public decimal DebitClosing { get; init; }
    public decimal CreditClosing { get; init; }
    public DateTimeOffset PostedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class ReserveMandate
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid BankId { get; init; }
    public decimal PreviousLimit { get; init; }
    public decimal CreditLimit { get; init; }
    public bool EnforceWindow { get; init; }
    [MaxLength(256)] public required string Actor { get; init; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record ReservePosition(decimal Cash, decimal Limit, decimal Demand)
{
    public decimal Drawn => Math.Max(0, -Cash);
    public decimal Unused => Math.Max(0, Limit - Drawn);
    public decimal Capacity => Math.Max(0, Cash + Limit);
    public decimal FundingGap => Math.Max(0, Demand - Cash - Limit);
    public decimal ClosingGap => Math.Max(0, Demand - Cash);
    public bool CanSetLimit(decimal value) => value >= Drawn && value <= 999999999999999.9999m
        && decimal.Round(value, 4) == value;
}
