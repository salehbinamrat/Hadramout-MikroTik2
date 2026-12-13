using System.Globalization;
using System.Security.Cryptography;
using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Infrastructure;

public sealed record LocalOperatorAccount(
    Guid Id,
    string Username,
    UserRole Role,
    bool IsActive,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Persists local operator accounts and RBAC roles in the centralized SchemaV43 <c>local_operators</c> table
/// using salted PBKDF2-SHA256 password hashes and constant-time comparison.
/// </summary>
public static class UserRoleStore
{
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int Pbkdf2Iterations = 310_000;
    private const int MaximumUsernameLength = 128;
    private const int MaximumNewPasswordLength = 1024;

    internal static LocalOperatorAccount CreateOperator(
        SqliteConnection connection,
        string username,
        string password,
        UserRole role,
        DateTimeOffset? createdUtc = null, AuthenticatedOperatorSession? authorization = null, bool bootstrap = false)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(username);
        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(nameof(role));
        }

        string normalizedUsername = username.Trim();
        if (normalizedUsername.Length > MaximumUsernameLength || normalizedUsername.Any(char.IsControl))
        {
            throw new ArgumentException("Operator username must be at most 128 characters and contain no control characters.", nameof(username));
        }

        if (string.IsNullOrEmpty(password) || password.Length < 8 || password.Length > MaximumNewPasswordLength)
        {
            throw new ArgumentException("New operator password must be between 8 and 1024 characters.", nameof(password));
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, HashBytes);

        var account = new LocalOperatorAccount(
            Guid.NewGuid(),
            normalizedUsername,
            role,
            IsActive: true,
            createdUtc ?? DateTimeOffset.UtcNow);

        try
        {
            using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
            authorization?.Require(connection, AppPermission.ManageSystemSettings, nameof(CreateAuthorizedOperator), tx);
            if (bootstrap)
            {
                using SqliteCommand count = connection.CreateCommand();
                count.Transaction = tx;
                count.CommandText = "SELECT COUNT(*) FROM local_operators;";
                if ((long)count.ExecuteScalar()! != 0 || role != UserRole.SystemAdmin)
                    throw new InvalidOperationException("Administrator bootstrap is allowed only for an empty operator store.");
            }
            using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO local_operators(Id, Username, Role, PasswordSalt, PasswordHash, IsActive, CreatedUtc)
                VALUES($id, $user, $role, $salt, $hash, 1, $utc);
                """;
            cmd.Parameters.AddWithValue("$id", account.Id);
            cmd.Parameters.AddWithValue("$user", account.Username);
            cmd.Parameters.AddWithValue("$role", (int)account.Role);
            cmd.Parameters.AddWithValue("$salt", salt);
            cmd.Parameters.AddWithValue("$hash", hash);
            cmd.Parameters.AddWithValue("$utc", account.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
            tx.Commit();
            return account;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(hash);
        }
    }

    /// <summary>Explicit local first-run setup. Existing or inactive accounts prohibit bootstrap.</summary>
    public static LocalOperatorAccount BootstrapAdministrator(SqliteConnection connection, string username, string password) =>
        CreateOperator(connection, username, password, UserRole.SystemAdmin, bootstrap: true);

    public static AuthenticatedOperatorSession? SignIn(SqliteConnection connection, string username, string password)
    {
        LocalOperatorAccount? account = Authenticate(connection, username, password);
        return account is null ? null : new AuthenticatedOperatorSession(connection, account);
    }

    public static LocalOperatorAccount CreateAuthorizedOperator(SqliteConnection connection,
        AuthenticatedOperatorSession session, string username, string password, UserRole role)
    {
        ArgumentNullException.ThrowIfNull(session);
        return CreateOperator(connection, username, password, role, authorization: session);
    }

    public static LocalOperatorAccount? Authenticate(SqliteConnection connection, string username, string password)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
        {
            return null;
        }

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Username, Role, PasswordSalt, PasswordHash, IsActive, CreatedUtc
            FROM local_operators
            WHERE Username = $user
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$user", username.Trim());

        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        bool isActive = reader.GetInt32(5) == 1;
        if (!isActive)
        {
            return null;
        }

        if (reader[3] is not byte[] salt || reader[4] is not byte[] expectedHash ||
            salt.Length != SaltBytes || expectedHash.Length != HashBytes || !Enum.IsDefined((UserRole)reader.GetInt32(2)))
            return null;
        byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, HashBytes);

        bool matches;
        try
        {
            matches = CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actualHash);
        }
        if (!matches)
        {
            return null;
        }

        return new LocalOperatorAccount(
            reader.GetGuid(0),
            reader.GetString(1),
            (UserRole)reader.GetInt32(2),
            IsActive: true,
            DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    internal static LocalOperatorAccount AuthorizeAction(
        SqliteConnection connection,
        Guid operatorId,
        AppPermission requiredPermission,
        string operationName,
        SqliteTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (operatorId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Operator ID is required.");
        }

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT Id, Username, Role, IsActive, CreatedUtc FROM local_operators WHERE Id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", operatorId);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(3) != 1)
        {
            throw new UnauthorizedAccessException("Operator account is missing or inactive.");
        }

        var role = (UserRole)reader.GetInt32(2);
        RoleAccessPolicy.RequirePermission(role, requiredPermission, operationName);

        return new LocalOperatorAccount(
            reader.GetGuid(0),
            reader.GetString(1),
            role,
            IsActive: true,
            DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }
}
