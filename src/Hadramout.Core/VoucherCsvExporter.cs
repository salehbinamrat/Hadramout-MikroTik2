using System.Text;

namespace Hadramout.Core;

public sealed record VoucherExportRow(
    string BatchCode,
    string PlanName,
    string Username,
    string? Password,
    string PriceText,
    VoucherUsageState UsageState,
    VoucherSaleState SaleState);

/// <summary>
/// Exports voucher and report tables to RFC-4180 CSV with UTF-8 BOM support and spreadsheet formula neutralization.
/// </summary>
public static class VoucherCsvExporter
{
    public static string Export(IEnumerable<VoucherExportRow> rows, bool includePasswords)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var sb = new StringBuilder();
        sb.AppendLine(includePasswords
            ? "BatchCode,PlanName,Username,Password,Price,UsageState,SaleState"
            : "BatchCode,PlanName,Username,Price,UsageState,SaleState");

        foreach (VoucherExportRow row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);

            if (includePasswords)
            {
                sb.Append(EscapeCell(row.BatchCode)).Append(',')
                  .Append(EscapeCell(row.PlanName)).Append(',')
                  .Append(EscapeCell(row.Username)).Append(',')
                  .Append(EscapeCell(row.Password ?? string.Empty)).Append(',')
                  .Append(EscapeCell(row.PriceText)).Append(',')
                  .Append(EscapeCell(row.UsageState.ToString())).Append(',')
                  .AppendLine(EscapeCell(row.SaleState.ToString()));
            }
            else
            {
                sb.Append(EscapeCell(row.BatchCode)).Append(',')
                  .Append(EscapeCell(row.PlanName)).Append(',')
                  .Append(EscapeCell(row.Username)).Append(',')
                  .Append(EscapeCell(row.PriceText)).Append(',')
                  .Append(EscapeCell(row.UsageState.ToString())).Append(',')
                  .AppendLine(EscapeCell(row.SaleState.ToString()));
            }
        }

        return sb.ToString();
    }

    public static byte[] ExportUtf8WithBom(IEnumerable<VoucherExportRow> rows, bool includePasswords)
    {
        string csv = Export(rows, includePasswords);
        byte[] preamble = Encoding.UTF8.GetPreamble();
        byte[] content = Encoding.UTF8.GetBytes(csv);
        byte[] result = new byte[preamble.Length + content.Length];
        preamble.CopyTo(result, 0);
        content.CopyTo(result, preamble.Length);
        return result;
    }

    public static string EscapeCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string safe = value;
        string trimmed = safe.TrimStart();
        if (safe[0] is '\t' or '\r' or '\n' ||
            (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠'))
        {
            safe = "'" + safe;
        }

        bool needsQuotes = safe.Contains(',', StringComparison.Ordinal) ||
                           safe.Contains('"', StringComparison.Ordinal) ||
                           safe.Contains('\n', StringComparison.Ordinal) ||
                           safe.Contains('\r', StringComparison.Ordinal);

        if (!needsQuotes)
        {
            return safe;
        }

        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
