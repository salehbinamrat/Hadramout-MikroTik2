using System.Globalization;
using System.Windows;
using Hadramout.Infrastructure;

namespace Hadramout.Desktop;

public partial class MainWindow
{
    private async void TechnicalReport_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || ConnectedView.Visibility != Visibility.Visible ||
            database is not ManagedDatabaseSession session) return;
        localOperation = true;
        SetBusy(true);
        TechnicalReportText.Text = "جارٍ قراءة التقرير المحلي...";
        try
        {
            var report = await Task.Run(() => ManagedTechnicalReport.Read(session, session.Generation));
            TechnicalReportText.Text = string.Create(CultureInfo.InvariantCulture,
                $"المواقع: {report.SiteCount} | الراوترات: {report.RouterCount} | الباقات: {report.PlanCount} | الدفعات: {report.BatchCount} | الحجوزات: {report.ReservedVoucherCount} | حجوزات لها أدلة إنشاء تاريخية: {report.ConfirmedVoucherCount} | الدفعات النشطة: {report.ActiveChunkedBatchRuns} | الأجزاء التي تتطلب مصالحة: {report.ChunksRequiringReconciliation} | وقت القراءة UTC: {report.GeneratedUtc:yyyy-MM-dd HH:mm:ss} — ليست قراءة حية ولا إثباتاً لصلاحية البيع.");
        }
        catch (Exception)
        {
            TechnicalReportText.Text = "تعذرت قراءة التقرير المحلي. لا توجد أرقام مؤكدة لهذه القراءة.";
        }
        finally
        {
            localOperation = false;
            SetBusy(false);
            if (closeRequested) Close();
        }
    }
}
