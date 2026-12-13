using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Hadramout.Core;
using Hadramout.Infrastructure;

namespace Hadramout.Desktop;

public partial class MainWindow
{
    private AuthenticatedOperatorSession? operatorSession;

    private void ClearOperatorSession()
    {
        operatorSession?.Dispose();
        operatorSession = null;
        OperatorLoginButton.Content = "المستخدمون — تسجيل الدخول";
        OperatorSessionText.Text = "لم يسجل مشغّل محلي الدخول.";
        FinancialReportText.Text = "التقرير المالي يتطلب مشغّلاً مخوّلاً.";
        FinancialReportButton.IsEnabled = false;
    }

    private void UpdateOperatorActions(bool ready)
    {
        OperatorLoginButton.IsEnabled = ready;
        FinancialReportButton.IsEnabled = ready && operatorSession is { } actor &&
            RoleAccessPolicy.HasPermission(actor.Account.Role, AppPermission.ManageAccounting | AppPermission.ExportData);
    }

    private async void OperatorLogin_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || ConnectedView.Visibility != Visibility.Visible ||
            database is not ManagedDatabaseSession session) return;
        if (operatorSession is not null)
        {
            ClearOperatorSession();
            return;
        }

        var name = new TextBox { Margin = new Thickness(0, 4, 0, 10), MaxLength = 128 };
        var password = new PasswordBox { Margin = new Thickness(0, 4, 0, 10), MaxLength = 1024 };
        var login = new Button { Content = "تسجيل دخول المشغّل", IsDefault = true, Margin = new Thickness(0, 4, 0, 4) };
        var setup = new Button { Content = "تهيئة المدير الأول (فقط عند عدم وجود حسابات)", Margin = new Thickness(0, 4, 0, 4) };
        var cancel = new Button { Content = "إلغاء", IsCancel = true, Margin = new Thickness(0, 4, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "حساب محلي مستقل عن بيانات دخول الراوتر.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "اسم المشغّل" }); panel.Children.Add(name);
        panel.Children.Add(new TextBlock { Text = "كلمة المرور" }); panel.Children.Add(password);
        panel.Children.Add(login); panel.Children.Add(setup); panel.Children.Add(cancel);
        var dialog = new Window { Owner = this, Title = "المشغّلون المحليون", Width = 440,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize, FlowDirection = FlowDirection.RightToLeft, Content = panel, ShowInTaskbar = false };
        bool bootstrap = false;
        login.Click += (_, _) => dialog.DialogResult = true;
        setup.Click += (_, _) =>
        {
            if (MessageBox.Show(dialog, "تهيئة مدير محلي جديد؟ لا يمكن استخدامها عند وجود أي حساب سابق.",
                "تأكيد التهيئة", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            bootstrap = true;
            dialog.DialogResult = true;
        };
        if (dialog.ShowDialog() != true) { password.Clear(); return; }
        string username = name.Text;
        string secret = password.Password;
        password.Clear();
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(secret))
        {
            OperatorSessionText.Text = "أدخل اسم المشغّل وكلمة المرور.";
            return;
        }

        localOperation = true;
        SetBusy(true);
        try
        {
            if (bootstrap)
                await Task.Run(() => ManagedOperatorWorkspace.Bootstrap(session, session.Generation, username, secret));
            operatorSession = await Task.Run(() => ManagedOperatorWorkspace.SignIn(session, session.Generation, username, secret));
            if (operatorSession is not { } actor)
                OperatorSessionText.Text = "تعذر التحقق من بيانات المشغّل.";
            else
            {
                OperatorLoginButton.Content = "تسجيل خروج المشغّل";
                OperatorSessionText.Text = $"المشغّل: {actor.Account.Username} — {actor.Account.Role}";
            }
        }
        catch (Exception)
        {
            ClearOperatorSession();
            OperatorSessionText.Text = "تعذر تسجيل الدخول أو التهيئة. لم يُمنح أي تصريح جديد للجلسة.";
        }
        finally
        {
            secret = string.Empty;
            localOperation = false;
            SetBusy(false);
            if (closeRequested) Close();
        }
    }

    private async void FinancialReport_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || ConnectedView.Visibility != Visibility.Visible || database is not ManagedDatabaseSession session ||
            operatorSession is not { } actor) return;
        localOperation = true;
        SetBusy(true);
        FinancialReportText.Text = "جارٍ قراءة التقرير المالي المحلي...";
        try
        {
            var now = DateTimeOffset.UtcNow;
            var range = new ReportDateRange(now.AddDays(-30), now);
            var report = await Task.Run(() => ManagedOperatorWorkspace.ReadFinancial(session, session.Generation, actor, range, "YER"));
            FinancialReportText.Text = string.Create(CultureInfo.InvariantCulture,
                $"آخر 30 يوماً (UTC)، جميع السجلات المحلية، {report.CurrencyCode} | المبيعات غير المرتجعة: {report.ActiveSalesCount} | صافي المبيعات: {report.NetSalesTotal:N2} | الإيرادات المسجلة: {report.CashRevenueTotal:N2} | التحصيل: {report.DistributorSettlementsTotal:N2} | المرتجعات: {report.RefundsTotal:N2} | المصروفات: {report.ExpensesTotal:N2} | صافي التدفق: {report.NetCashFlow:N2}");
        }
        catch (Exception)
        {
            FinancialReportText.Text = "تعذرت قراءة التقرير أو لم تعد الصلاحية متاحة. لا توجد نتيجة معتمدة.";
        }
        finally
        {
            localOperation = false;
            SetBusy(false);
            if (closeRequested) Close();
        }
    }
}
