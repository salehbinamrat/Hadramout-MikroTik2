using System.Runtime.Versioning;
using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Infrastructure;

[SupportedOSPlatform("windows")]
public static class ManagedTechnicalReport
{
    public static TechnicalInventoryReport Read(ManagedDatabaseSession session, Guid expectedGeneration)
    {
        ArgumentNullException.ThrowIfNull(session);
        using var lease = session.AcquireQualificationOperation(expectedGeneration);
        using var connection = DatabaseBackup.OpenRaw(session.DatabasePath, SqliteOpenMode.ReadOnly);
        DatabaseBackup.RequireIdentity(connection);
        return ReportingStore.GetTechnicalInventoryReport(connection);
    }
}
