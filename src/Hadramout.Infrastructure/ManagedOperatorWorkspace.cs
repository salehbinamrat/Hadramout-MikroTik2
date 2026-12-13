using System.Runtime.Versioning;
using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Infrastructure;

/// <summary>Local operator entry points retaining the active database generation lease.</summary>
[SupportedOSPlatform("windows")]
public static class ManagedOperatorWorkspace
{
    public static AuthenticatedOperatorSession? SignIn(ManagedDatabaseSession session, Guid generation,
        string username, string password)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var lease = session.AcquireQualificationOperation(generation);
        using var connection = DatabaseBackup.OpenRaw(session.DatabasePath, SqliteOpenMode.ReadOnly);
        DatabaseBackup.RequireIdentity(connection);
        return UserRoleStore.SignIn(connection, username, password);
    }

    public static void Bootstrap(ManagedDatabaseSession session, Guid generation, string username, string password)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var lease = session.AcquireQualificationOperation(generation);
        using var connection = DatabaseStore.OpenExisting(session.DatabasePath);
        UserRoleStore.BootstrapAdministrator(connection, username, password);
    }

    public static FinancialPeriodReport ReadFinancial(ManagedDatabaseSession session, Guid generation,
        AuthenticatedOperatorSession actor, ReportDateRange range, string currency)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var lease = session.AcquireQualificationOperation(generation);
        using var connection = DatabaseBackup.OpenRaw(session.DatabasePath, SqliteOpenMode.ReadOnly);
        DatabaseBackup.RequireIdentity(connection);
        return ReportingStore.ReadAuthorizedFinancialReport(connection, actor, range, currency);
    }
}
