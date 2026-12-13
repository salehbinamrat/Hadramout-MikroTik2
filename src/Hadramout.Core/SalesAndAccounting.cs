namespace Hadramout.Core;

public enum PaymentMethod
{
    Cash = 1,
    Transfer = 2,
    Credit = 3,
    PosCard = 4
}

public enum LedgerEntryKind
{
    Revenue = 1,
    Expense = 2,
    Refund = 3,
    DistributorSettlement = 4
}

public sealed record MoneyAmount
{
    public decimal Amount { get; }
    public string CurrencyCode { get; }

    public MoneyAmount(decimal amount, string currencyCode = "YER")
    {
        if (string.IsNullOrWhiteSpace(currencyCode))
        {
            throw new ArgumentException("Currency code is required.", nameof(currencyCode));
        }

        string normalized = currencyCode.Trim().ToUpperInvariant();
        if (normalized.Length is < 3 or > 6)
        {
            throw new ArgumentException("Currency code must be between 3 and 6 characters.", nameof(currencyCode));
        }

        Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        CurrencyCode = normalized;
    }

    public static MoneyAmount Zero(string currencyCode = "YER") => new(0m, currencyCode);

    public MoneyAmount Add(MoneyAmount other)
    {
        ArgumentNullException.ThrowIfNull(other);
        EnsureSameCurrency(other);
        return new MoneyAmount(Amount + other.Amount, CurrencyCode);
    }

    public MoneyAmount Subtract(MoneyAmount other)
    {
        ArgumentNullException.ThrowIfNull(other);
        EnsureSameCurrency(other);
        return new MoneyAmount(Amount - other.Amount, CurrencyCode);
    }

    private void EnsureSameCurrency(MoneyAmount other)
    {
        if (!string.Equals(CurrencyCode, other.CurrencyCode, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Currency mismatch: cannot combine {CurrencyCode} with {other.CurrencyCode}.");
        }
    }
}

public sealed record SaleRecord(
    Guid Id,
    Guid VoucherId,
    string OperatorName,
    PaymentMethod PaymentMethod,
    MoneyAmount GrossAmount,
    MoneyAmount DiscountAmount,
    MoneyAmount NetAmount,
    DateTimeOffset RecordedUtc,
    Guid? DistributorId = null,
    bool IsRefunded = false);

public sealed record LedgerEntry(
    Guid Id,
    LedgerEntryKind Kind,
    MoneyAmount Amount,
    string Description,
    string OperatorName,
    DateTimeOffset RecordedUtc,
    Guid? ReferenceId = null);

public sealed record CashBoxSummary(
    string CurrencyCode,
    decimal TotalRevenue,
    decimal TotalExpenses,
    decimal TotalRefunds,
    decimal NetBalance);

public sealed class SalesLedgerEngine
{
    private readonly Dictionary<Guid, SaleRecord> salesByVoucher = [];
    private readonly List<LedgerEntry> entries = [];

    public IReadOnlyCollection<SaleRecord> Sales => salesByVoucher.Values;
    public IReadOnlyList<LedgerEntry> Entries => entries;

    public SaleRecord RecordSale(
        Guid voucherId,
        string operatorName,
        PaymentMethod paymentMethod,
        MoneyAmount grossAmount,
        MoneyAmount? discountAmount = null,
        Guid? distributorId = null,
        DateTimeOffset? recordedUtc = null)
    {
        if (voucherId == Guid.Empty)
        {
            throw new ArgumentException("Voucher ID must not be empty.", nameof(voucherId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(operatorName);
        ArgumentNullException.ThrowIfNull(grossAmount);

        if (grossAmount.Amount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(grossAmount), "Gross sale amount must be positive.");
        }

        if (salesByVoucher.TryGetValue(voucherId, out SaleRecord? existing) && !existing.IsRefunded)
        {
            throw new InvalidOperationException("Voucher has already been sold; duplicate sale is prohibited.");
        }

        MoneyAmount discount = discountAmount ?? MoneyAmount.Zero(grossAmount.CurrencyCode);
        if (discount.Amount < 0m || discount.Amount > grossAmount.Amount)
        {
            throw new ArgumentOutOfRangeException(nameof(discountAmount), "Discount must be between 0 and gross amount.");
        }

        MoneyAmount net = grossAmount.Subtract(discount);
        DateTimeOffset timestamp = recordedUtc ?? DateTimeOffset.UtcNow;
        SaleRecord sale = new(
            Guid.NewGuid(),
            voucherId,
            operatorName.Trim(),
            paymentMethod,
            grossAmount,
            discount,
            net,
            timestamp,
            distributorId,
            IsRefunded: false);

        salesByVoucher[voucherId] = sale;
        entries.Add(new LedgerEntry(
            Guid.NewGuid(),
            LedgerEntryKind.Revenue,
            net,
            $"Voucher sale ({voucherId:N})",
            sale.OperatorName,
            timestamp,
            sale.Id));

        return sale;
    }

    public SaleRecord RefundSale(Guid voucherId, string operatorName, DateTimeOffset? refundedUtc = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operatorName);

        if (!salesByVoucher.TryGetValue(voucherId, out SaleRecord? existing))
        {
            throw new InvalidOperationException("No sale exists for the specified voucher.");
        }

        if (existing.IsRefunded)
        {
            throw new InvalidOperationException("Sale has already been refunded.");
        }

        DateTimeOffset timestamp = refundedUtc ?? DateTimeOffset.UtcNow;
        SaleRecord refunded = existing with { IsRefunded = true };
        salesByVoucher[voucherId] = refunded;

        entries.Add(new LedgerEntry(
            Guid.NewGuid(),
            LedgerEntryKind.Refund,
            existing.NetAmount,
            $"Voucher refund ({voucherId:N})",
            operatorName.Trim(),
            timestamp,
            existing.Id));

        return refunded;
    }

    public LedgerEntry RecordExpense(
        MoneyAmount amount,
        string description,
        string operatorName,
        DateTimeOffset? recordedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(operatorName);

        if (amount.Amount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), "Expense amount must be positive.");
        }

        LedgerEntry entry = new(
            Guid.NewGuid(),
            LedgerEntryKind.Expense,
            amount,
            description.Trim(),
            operatorName.Trim(),
            recordedUtc ?? DateTimeOffset.UtcNow);

        entries.Add(entry);
        return entry;
    }

    public CashBoxSummary CalculateCashBox(string currencyCode = "YER")
    {
        string normalized = new MoneyAmount(0m, currencyCode).CurrencyCode;
        decimal revenue = 0m;
        decimal expenses = 0m;
        decimal refunds = 0m;

        foreach (LedgerEntry entry in entries)
        {
            if (!string.Equals(entry.Amount.CurrencyCode, normalized, StringComparison.Ordinal))
            {
                continue;
            }

            switch (entry.Kind)
            {
                case LedgerEntryKind.Revenue:
                case LedgerEntryKind.DistributorSettlement:
                    revenue += entry.Amount.Amount;
                    break;
                case LedgerEntryKind.Expense:
                    expenses += entry.Amount.Amount;
                    break;
                case LedgerEntryKind.Refund:
                    refunds += entry.Amount.Amount;
                    break;
            }
        }

        decimal net = decimal.Round(revenue - expenses - refunds, 2, MidpointRounding.AwayFromZero);
        return new CashBoxSummary(normalized, revenue, expenses, refunds, net);
    }
}
