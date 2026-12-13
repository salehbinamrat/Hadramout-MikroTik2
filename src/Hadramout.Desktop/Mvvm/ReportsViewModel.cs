using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// ViewModel for UI-13 (Technical &amp; Financial Reports) backed by ReportingStore and SafeReportCsvExporter.
/// </summary>
public sealed class ReportsViewModel : ObservableObject, IDisposable
{
    private readonly Func<SqliteConnection> openConnection;
    private readonly Func<AuthenticatedOperatorSession?> getOperatorSession;
    private AuthenticatedOperatorSession? reportSession;
    private TechnicalInventoryReport? technicalReport;
    private FinancialPeriodReport? financialReport;
    private string currencyCode = "YER";
    private DateTimeOffset periodFromUtc = DateTimeOffset.UtcNow.AddDays(-30);
    private DateTimeOffset periodToUtc = DateTimeOffset.UtcNow;
    private string statusMessage = "جاهز لإنشاء التقارير من قاعدة البيانات المحلية.";
    private bool isBusy;

    public ReportsViewModel(Func<SqliteConnection> openConnection, Func<AuthenticatedOperatorSession?> getOperatorSession)
    {
        ArgumentNullException.ThrowIfNull(openConnection);
        this.openConnection = openConnection;
        this.getOperatorSession = getOperatorSession ?? throw new ArgumentNullException(nameof(getOperatorSession));
        LoadTechnicalReportCommand = new AsyncRelayCommand(LoadTechnicalReportAsync, onError: HandleError);
    }

    public TechnicalInventoryReport? TechnicalReport
    {
        get => technicalReport;
        private set => SetProperty(ref technicalReport, value);
    }

    public FinancialPeriodReport? FinancialReport
    {
        get => financialReport;
        private set => SetProperty(ref financialReport, value);
    }

    public ObservableCollection<DistributorStatementRow> DistributorStatements { get; } = [];

    public ObservableCollection<VoucherPrintAuditRow> PrintAuditRows { get; } = [];

    public string CurrencyCode
    {
        get => currencyCode;
        set => SetProperty(ref currencyCode, value);
    }

    public DateTimeOffset PeriodFromUtc
    {
        get => periodFromUtc;
        set => SetProperty(ref periodFromUtc, value);
    }

    public DateTimeOffset PeriodToUtc
    {
        get => periodToUtc;
        set => SetProperty(ref periodToUtc, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public bool IsBusy
    {
        get => isBusy;
        private set => SetProperty(ref isBusy, value);
    }

    public AsyncRelayCommand LoadTechnicalReportCommand { get; }

    public async Task LoadTechnicalReportAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            TechnicalInventoryReport report = await Task.Run(() =>
            {
                using SqliteConnection connection = openConnection();
                return ReportingStore.GetTechnicalInventoryReport(connection);
            }, cancellationToken).ConfigureAwait(true);

            TechnicalReport = report;
            StatusMessage = $"تم تحديث التقرير الفني: {report.ConfirmedVoucherCount} كرت مؤكد من أصل {report.ReservedVoucherCount} محجوز.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoadFinancialAndAuditReportsAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        try
        {
            FinancialReport = null;
            reportSession = null;
            DistributorStatements.Clear();
            PrintAuditRows.Clear();
            var session = getOperatorSession() ?? throw new UnauthorizedAccessException("Local operator sign-in required.");
            string currency = CurrencyCode;
            var range = new ReportDateRange(PeriodFromUtc, PeriodToUtc);
            range.Validate();

            (FinancialPeriodReport fin, IReadOnlyList<DistributorStatementRow> dists, IReadOnlyList<VoucherPrintAuditRow> audits) =
                await Task.Run(() =>
                {
                    using SqliteConnection connection = openConnection();
                    FinancialPeriodReport f = ReportingStore.ReadAuthorizedFinancialReport(connection, session, range, currency);
                    IReadOnlyList<DistributorStatementRow> d = ReportingStore.ReadAuthorizedDistributorStatements(connection, session, currency);
                    IReadOnlyList<VoucherPrintAuditRow> a = ReportingStore.ReadAuthorizedPrintAudit(connection, session);
                    return (f, d, a);
                }, cancellationToken).ConfigureAwait(true);

            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(session, getOperatorSession())) throw new UnauthorizedAccessException("Operator session changed.");
            reportSession = session;
            FinancialReport = fin;
            DistributorStatements.Clear();
            foreach (DistributorStatementRow row in dists)
            {
                DistributorStatements.Add(row);
            }

            PrintAuditRows.Clear();
            foreach (VoucherPrintAuditRow row in audits)
            {
                PrintAuditRows.Add(row);
            }

            StatusMessage = $"تم تحديث التقرير المالي ({fin.CurrencyCode}): صافي التدفق {fin.NetCashFlow:0.00}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportFinancialCsvAsync(string targetPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        if (FinancialReport is null)
        {
            throw new InvalidOperationException("يجب تحميل التقرير المالي أولاً قبل التصدير.");
        }

        var session = getOperatorSession();
        if (session is null || !ReferenceEquals(session, reportSession))
            throw new UnauthorizedAccessException("Report belongs to a different or revoked operator session.");
        using (SqliteConnection connection = openConnection())
            _ = session.Require(connection, AppPermission.ManageAccounting | AppPermission.ExportData, nameof(ExportFinancialCsvAsync));
        string csv = SafeReportCsvExporter.ExportFinancialReport(FinancialReport);
        await File.WriteAllTextAsync(targetPath, csv, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken).ConfigureAwait(true);
        StatusMessage = "تم تصدير التقرير المالي بصيغة CSV آمنة.";
    }

    private void HandleError(Exception ex) =>
        StatusMessage = "تعذر تحميل التقرير: " + ex.Message;

    public void Dispose() => LoadTechnicalReportCommand.Dispose();
}
