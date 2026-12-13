using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Infrastructure;

/// <summary>In-process authenticated capability, bound to one local database file. Never persisted.</summary>
public sealed class AuthenticatedOperatorSession : IDisposable
{
    private readonly string databasePath;
    private int revoked;
    public LocalOperatorAccount Account { get; }

    internal AuthenticatedOperatorSession(SqliteConnection connection, LocalOperatorAccount account)
    {
        databasePath = Path.GetFullPath(connection.DataSource);
        Account = account;
    }

    public LocalOperatorAccount Require(SqliteConnection connection, AppPermission permission,
        string operation, SqliteTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (Volatile.Read(ref revoked) != 0 || !string.Equals(databasePath,
            Path.GetFullPath(connection.DataSource), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Operator session is revoked or belongs to another database.");
        return UserRoleStore.AuthorizeAction(connection, Account.Id, permission, operation, transaction);
    }

    public void Dispose() => Interlocked.Exchange(ref revoked, 1);
}
