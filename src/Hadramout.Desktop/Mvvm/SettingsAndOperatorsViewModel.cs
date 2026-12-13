using System.Windows;
using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// ViewModel for UI-15 (Settings, Local Operators/RBAC, Local Backup Verification, and Light/Night Theme).
/// </summary>
public sealed class SettingsAndOperatorsViewModel : ObservableObject, IDisposable
{
    private readonly Func<SqliteConnection> openConnection;
    private bool isDarkTheme;
    private LocalOperatorAccount? activeOperator;
    public AuthenticatedOperatorSession? OperatorSession { get; private set; }
    private string statusMessage = "جاهز.";

    public SettingsAndOperatorsViewModel(
        Func<SqliteConnection> openConnection,
        Func<string> getDatabasePath)
    {
        ArgumentNullException.ThrowIfNull(openConnection);
        ArgumentNullException.ThrowIfNull(getDatabasePath);
        this.openConnection = openConnection;
    }

    public bool IsDarkTheme
    {
        get => isDarkTheme;
        private set => SetProperty(ref isDarkTheme, value);
    }

    public LocalOperatorAccount? ActiveOperator
    {
        get => activeOperator;
        private set => SetProperty(ref activeOperator, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public void ToggleTheme(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        IsDarkTheme = !IsDarkTheme;
        ThemeManager.ApplyTheme(window, IsDarkTheme);
        StatusMessage = IsDarkTheme ? "تم تفعيل الوضع الليلي (GlossyDark)." : "تم تفعيل الوضع النهاري (GlossyBlue).";
    }

    public LocalOperatorAccount? SignInOperator(string username, string password)
    {
        SignOut();
        using SqliteConnection connection = openConnection();
        OperatorSession = UserRoleStore.SignIn(connection, username, password);
        LocalOperatorAccount? account = OperatorSession?.Account;
        ActiveOperator = account;
        StatusMessage = account is null
            ? "فشل التحقق من اسم المشغل أو كلمة المرور."
            : $"تم تسجيل دخول المشغل: {account.Username} ({account.Role}).";
        return account;
    }

    public LocalOperatorAccount CreateOperator(string username, string password, UserRole role)
    {
        using SqliteConnection connection = openConnection();
        LocalOperatorAccount created = UserRoleStore.CreateAuthorizedOperator(connection, RequireSession(), username, password, role);
        StatusMessage = $"تم إنشاء حساب المشغل {created.Username} بصلاحية {created.Role}.";
        return created;
    }

    public BackupReceipt CreateVerifiedLocalBackup(string destinationBackupPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationBackupPath);
        using (SqliteConnection connection = openConnection())
        {
            _ = RequireSession().Require(connection, AppPermission.BackupAndRestore, nameof(CreateVerifiedLocalBackup));
        }

        // Raw backups are not exposed from this disconnected ViewModel; the existing managed encrypted workflow remains authoritative.
        throw new InvalidOperationException("Use the managed encrypted backup workflow in the main window.");
    }
    private AuthenticatedOperatorSession RequireSession() => OperatorSession ??
        throw new UnauthorizedAccessException("An authenticated local operator is required.");

    public void SignOut()
    {
        OperatorSession?.Dispose();
        OperatorSession = null;
        ActiveOperator = null;
        StatusMessage = "تم تسجيل خروج المشغل.";
    }

    public void Dispose() => SignOut();
}
