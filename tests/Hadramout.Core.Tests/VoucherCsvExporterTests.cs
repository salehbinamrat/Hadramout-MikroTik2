using System.Text;
using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class VoucherCsvExporterTests
{
    [Theory]
    [InlineData("  =1+1")]
    [InlineData("\t+1")]
    [InlineData("\n@SUM(A1)")]
    [InlineData("＝1+1")]
    public void BothCsvExportersNeutralizeFormulaPrefixes(string value)
    {
        string escaped = VoucherCsvExporter.EscapeCell(value);
        Assert.Contains("'" + value, escaped, StringComparison.Ordinal);
        Assert.Equal(escaped, SafeReportCsvExporter.EscapeCsvCell(value));
    }

    [Fact]
    public void NeutralizesSpreadsheetFormulaInjectionAndOmitsPasswordsWhenDisabled()
    {
        VoucherExportRow[] rows =
        [
            new VoucherExportRow("B-01", "باقة 1 جيجا", "=CMD|' /C calc'!A0", "secret123", "500 YER", VoucherUsageState.Unused, VoucherSaleState.Unsold)
        ];

        string csv = VoucherCsvExporter.Export(rows, includePasswords: false);

        Assert.DoesNotContain("secret123", csv, StringComparison.Ordinal);
        Assert.Contains("'=CMD|' /C calc'!A0", csv, StringComparison.Ordinal);
        Assert.Contains("باقة 1 جيجا", csv, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportUtf8WithBomStartsWithUtf8Preamble()
    {
        VoucherExportRow[] rows =
        [
            new VoucherExportRow("B-02", "يومي", "123456", "654321", "200 YER", VoucherUsageState.Active, VoucherSaleState.Sold)
        ];

        byte[] bytes = VoucherCsvExporter.ExportUtf8WithBom(rows, includePasswords: true);

        Assert.True(bytes.Length > 3);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);
        string text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Contains("654321", text, StringComparison.Ordinal);
    }
}
