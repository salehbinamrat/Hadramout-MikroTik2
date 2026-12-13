using System.Globalization;
using System.Text;

namespace Hadramout.Core;

public sealed record ReportDateRange(DateTimeOffset FromUtc, DateTimeOffset ToUtc)
{
    public void Validate()
    {
        if (ToUtc < FromUtc)
        {
            throw new ArgumentException("Report end date must be on or after start date.", nameof(ToUtc));
        }
    }
}

public sealed record TechnicalInventoryReport(
    int SiteCount,
    int RouterCount,
    int BackendCount,
    int PlanCount,
    int BatchCount,
    int ReservedVoucherCount,
    int ConfirmedVoucherCount,
    int ActiveChunkedBatchRuns,
    int ChunksRequiringReconciliation,
    DateTimeOffset GeneratedUtc);

public sealed record FinancialPeriodReport(
    string CurrencyCode,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    int ActiveSalesCount,
    int RefundedSalesCount,
    decimal GrossSalesTotal,
    decimal DiscountsTotal,
    decimal NetSalesTotal,
    decimal CashRevenueTotal,
    decimal DistributorSettlementsTotal,
    decimal RefundsTotal,
    decimal ExpensesTotal,
    decimal NetCashFlow,
    DateTimeOffset GeneratedUtc);

public sealed record DistributorStatementRow(
    Guid DistributorId,
    string DistributorName,
    decimal CommissionPercent,
    decimal TotalAllocatedSales,
    decimal TotalCommissionEarned,
    decimal TotalPaymentsReceived,
    decimal RemainingDebt);

public sealed record VoucherPrintAuditRow(
    Guid AuditId,
    Guid VoucherId,
    string OperatorName,
    bool IsReprint,
    bool SpoolerSubmitted,
    string JobDescription,
    DateTimeOffset OccurredUtc);

/// <summary>
/// RFC-4180 CSV exporter with strict spreadsheet formula-injection neutralization
/// (prefixes leading =, +, -, @, tab, CR with a single quote) and invariant English digits.
/// </summary>
public static class SafeReportCsvExporter
{
    public static string ExportFinancialReport(FinancialPeriodReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        sb.AppendLine("Metric,Value,Currency");
        AppendRow(sb, "PeriodStartUtc", report.FromUtc.ToString("O", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "PeriodEndUtc", report.ToUtc.ToString("O", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "ActiveSalesCount", report.ActiveSalesCount.ToString(CultureInfo.InvariantCulture), "COUNT");
        AppendRow(sb, "RefundedSalesCount", report.RefundedSalesCount.ToString(CultureInfo.InvariantCulture), "COUNT");
        AppendRow(sb, "GrossSalesTotal", report.GrossSalesTotal.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "DiscountsTotal", report.DiscountsTotal.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "NetSalesTotal", report.NetSalesTotal.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "CashRevenueTotal", report.CashRevenueTotal.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "DistributorSettlementsTotal", report.DistributorSettlementsTotal.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "RefundsTotal", report.RefundsTotal.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "ExpensesTotal", report.ExpensesTotal.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        AppendRow(sb, "NetCashFlow", report.NetCashFlow.ToString("0.00", CultureInfo.InvariantCulture), report.CurrencyCode);
        return sb.ToString();
    }

    public static string ExportDistributorStatements(IReadOnlyList<DistributorStatementRow> rows, string currencyCode)
    {
        ArgumentNullException.ThrowIfNull(rows);
        string currency = new MoneyAmount(0m, currencyCode).CurrencyCode;
        var sb = new StringBuilder();
        sb.AppendLine("DistributorId,DistributorName,CommissionPercent,TotalAllocatedSales,TotalCommissionEarned,TotalPaymentsReceived,RemainingDebt,Currency");
        foreach (DistributorStatementRow r in rows)
        {
            AppendRow(
                sb,
                r.DistributorId.ToString("D"),
                r.DistributorName,
                r.CommissionPercent.ToString("0.00", CultureInfo.InvariantCulture),
                r.TotalAllocatedSales.ToString("0.00", CultureInfo.InvariantCulture),
                r.TotalCommissionEarned.ToString("0.00", CultureInfo.InvariantCulture),
                r.TotalPaymentsReceived.ToString("0.00", CultureInfo.InvariantCulture),
                r.RemainingDebt.ToString("0.00", CultureInfo.InvariantCulture),
                currency);
        }

        return sb.ToString();
    }

    public static string ExportPrintAudit(IReadOnlyList<VoucherPrintAuditRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var sb = new StringBuilder();
        sb.AppendLine("AuditId,VoucherId,OperatorName,IsReprint,SpoolerSubmitted,JobDescription,OccurredUtc");
        foreach (VoucherPrintAuditRow r in rows)
        {
            AppendRow(
                sb,
                r.AuditId.ToString("D"),
                r.VoucherId.ToString("D"),
                r.OperatorName,
                r.IsReprint ? "true" : "false",
                r.SpoolerSubmitted ? "true" : "false",
                r.JobDescription,
                r.OccurredUtc.ToString("O", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    public static string EscapeCsvCell(string? raw) => VoucherCsvExporter.EscapeCell(raw);

    private static void AppendRow(StringBuilder sb, params string[] cells)
    {
        for (int i = 0; i < cells.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append(EscapeCsvCell(cells[i]));
        }

        sb.AppendLine();
    }
}
