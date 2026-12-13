using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class UserRoleStoreTests
{
    [Fact]
    public void BootstrapAndAuthenticatedSessionRejectPrivilegeEscalationAndCrossDatabaseUse()
    {
        string folder = Path.Combine(Path.GetTempPath(), $"hm-session-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            using var c = DatabaseStore.Open(Path.Combine(folder, "one.db"));
            using var other = DatabaseStore.Open(Path.Combine(folder, "two.db"));
            var admin = UserRoleStore.BootstrapAdministrator(c, "admin", "AdminPassword123!");
            Assert.Throws<InvalidOperationException>(() => UserRoleStore.BootstrapAdministrator(c, "second", "Password123!"));
            Assert.Null(UserRoleStore.SignIn(c, "admin", "incorrect-password"));
            using var session = UserRoleStore.SignIn(c, "admin", "AdminPassword123!")!;
            Assert.Equal(admin.Id, session.Require(c, AppPermission.ManageSystemSettings, "test").Id);
            Assert.Throws<UnauthorizedAccessException>(() => session.Require(other, AppPermission.ManageSystemSettings, "test"));
            UserRoleStore.CreateAuthorizedOperator(c, session, "network", "NetworkPassword123!", UserRole.NetworkManager);
            using var network = UserRoleStore.SignIn(c, "network", "NetworkPassword123!")!;
            Assert.Throws<UnauthorizedAccessException>(() => UserRoleStore.CreateAuthorizedOperator(c, network, "new-admin", "Password123!", UserRole.SystemAdmin));
            Assert.Throws<UnauthorizedAccessException>(() => ReportingStore.ReadAuthorizedFinancialReport(c, network,
                new ReportDateRange(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow)));
            Assert.Throws<UnauthorizedAccessException>(() => CommercialAccountingStore.ReadAuthorizedCashBox(c, network));
            session.Dispose();
            Assert.Throws<UnauthorizedAccessException>(() => session.Require(c, AppPermission.ManageSystemSettings, "test"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void InvalidNewOperatorInputsDoNotConsumeFirstAdministratorSetup()
    {
        string directory = Directory.CreateTempSubdirectory("hm-role-input-").FullName;
        try
        {
            using var connection = DatabaseStore.Open(Path.Combine(directory, "test.db"));
            Assert.Throws<ArgumentException>(() => UserRoleStore.BootstrapAdministrator(connection,
                new string('a', 129), "Password123!"));
            Assert.Throws<ArgumentException>(() => UserRoleStore.BootstrapAdministrator(connection,
                "bad\nname", "Password123!"));
            Assert.Throws<ArgumentException>(() => UserRoleStore.BootstrapAdministrator(connection,
                "admin", new string('p', 1025)));
            var admin = UserRoleStore.BootstrapAdministrator(connection, " admin ", "Password123!");
            Assert.Equal("admin", admin.Username);
            Assert.NotNull(UserRoleStore.Authenticate(connection, "admin", "Password123!"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AuthenticatesHashedOperatorAndEnforcesFailClosedPermissions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hm-roles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "hadramout.db");

        try
        {
            using SqliteConnection connection = DatabaseStore.Open(dbPath);

            LocalOperatorAccount clerk = UserRoleStore.CreateOperator(connection, "salem", "StrongPass!2026", UserRole.SalesClerk);

            Assert.Null(UserRoleStore.Authenticate(connection, "salem", "WrongPass!2026"));
            LocalOperatorAccount? authenticated = UserRoleStore.Authenticate(connection, "salem", "StrongPass!2026");
            Assert.NotNull(authenticated);
            Assert.Equal(clerk.Id, authenticated.Id);
            Assert.Equal(UserRole.SalesClerk, authenticated.Role);

            LocalOperatorAccount authorized = UserRoleStore.AuthorizeAction(connection, clerk.Id, AppPermission.ManageSales, "SellVoucher");
            Assert.Equal("salem", authorized.Username);

            Assert.Throws<UnauthorizedAccessException>(() =>
                UserRoleStore.AuthorizeAction(connection, clerk.Id, AppPermission.ManageRouters, "EditRouter"));
            Assert.Throws<UnauthorizedAccessException>(() =>
                UserRoleStore.AuthorizeAction(connection, Guid.Empty, AppPermission.ManageSales, "SellVoucher"));
            Assert.Throws<UnauthorizedAccessException>(() =>
                UserRoleStore.AuthorizeAction(connection, Guid.NewGuid(), AppPermission.ManageSales, "SellVoucher"));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
