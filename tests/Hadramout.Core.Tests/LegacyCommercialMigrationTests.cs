using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed partial class DatabaseDurabilityTests
{
    private const string LegacyCommercialTables = """
        CREATE TABLE local_operators (Id TEXT PRIMARY KEY, Username TEXT NOT NULL UNIQUE COLLATE NOCASE,
            Role INTEGER NOT NULL, PasswordSalt BLOB NOT NULL, PasswordHash BLOB NOT NULL,
            IsActive INTEGER NOT NULL CHECK(IsActive IN (0, 1)), CreatedUtc TEXT NOT NULL);
        CREATE TABLE distributors (Id TEXT PRIMARY KEY, Name TEXT NOT NULL UNIQUE COLLATE NOCASE,
            Phone TEXT NULL, CommissionBasisPoints INTEGER NOT NULL CHECK(CommissionBasisPoints BETWEEN 0 AND 10000),
            IsActive INTEGER NOT NULL CHECK(IsActive IN (0, 1)), CreatedUtc TEXT NOT NULL);
        CREATE TABLE voucher_sales (Id TEXT PRIMARY KEY, VoucherId TEXT NOT NULL, OperatorName TEXT NOT NULL,
            DistributorId TEXT NULL REFERENCES distributors(Id), PaymentMethod INTEGER NOT NULL,
            CurrencyCode TEXT NOT NULL, GrossMinor INTEGER NOT NULL CHECK(GrossMinor > 0),
            DiscountMinor INTEGER NOT NULL CHECK(DiscountMinor >= 0 AND DiscountMinor <= GrossMinor),
            NetMinor INTEGER NOT NULL CHECK(NetMinor = GrossMinor - DiscountMinor),
            IsRefunded INTEGER NOT NULL DEFAULT 0 CHECK(IsRefunded IN (0, 1)), RecordedUtc TEXT NOT NULL);
        CREATE UNIQUE INDEX ux_voucher_sales_active_voucher ON voucher_sales(VoucherId) WHERE IsRefunded = 0;
        CREATE INDEX ix_voucher_sales_recorded ON voucher_sales(RecordedUtc, DistributorId);
        CREATE TABLE accounting_ledger (Id TEXT PRIMARY KEY, Kind INTEGER NOT NULL, CurrencyCode TEXT NOT NULL,
            AmountMinor INTEGER NOT NULL CHECK(AmountMinor >= 0), Description TEXT NOT NULL, OperatorName TEXT NOT NULL,
            DistributorId TEXT NULL REFERENCES distributors(Id), ReferenceId TEXT NULL, RecordedUtc TEXT NOT NULL);
        CREATE INDEX ix_accounting_ledger_currency_date ON accounting_ledger(CurrencyCode, RecordedUtc);
        """;

    [Fact]
    public void V42PreviewUpgradePreservesOperatorCredentialsAndDistributorIdentity()
    {
        using var file = new TestFile();
        LocalOperatorAccount op;
        DistributorRecord dist;
        using (var c = DatabaseStore.Open(file.Path))
        {
            RecreateLegacyFixture(c, 42);
            Execute(c, LegacyCommercialTables);
            op = UserRoleStore.CreateOperator(c, "legacy-admin", "TestPassword123", UserRole.SystemAdmin);
            dist = CommercialAccountingStore.CreateDistributor(c, op.Id, "legacy-distributor", null, 10m);
        }
        using var upgraded = DatabaseStore.OpenExisting(file.Path);
        Assert.Equal(43L, Scalar(upgraded, "PRAGMA user_version;"));
        Assert.Equal(op, UserRoleStore.Authenticate(upgraded, "legacy-admin", "TestPassword123"));
        Assert.Equal(dist.Name, CommercialAccountingStore.GetDistributorBalance(upgraded, dist.Id).DistributorName);
        Assert.Equal(0L, Scalar(upgraded, "SELECT count(*) FROM sqlite_schema WHERE name LIKE 'legacy_v42_%';"));
        Assert.Equal("ok", Scalar(upgraded, "PRAGMA quick_check;"));
    }

    [Fact]
    public void V42PreviewWithInvalidCredentialRowRollsBackAllDdl()
    {
        using var file = new TestFile();
        using (var c = DatabaseStore.Open(file.Path))
        {
            RecreateLegacyFixture(c, 42);
            Execute(c, LegacyCommercialTables);
            Execute(c, "INSERT INTO local_operators VALUES ('o','legacy',5,X'00',X'00',1,'2026-01-01');");
        }
        Assert.Throws<SqliteException>(() => DatabaseStore.OpenExisting(file.Path));
        using var raw = file.OpenRaw();
        Assert.Equal(42L, Scalar(raw, "PRAGMA user_version;"));
        Assert.Equal(1L, Scalar(raw, "SELECT count(*) FROM local_operators;"));
        Assert.Equal(1L, Scalar(raw, "SELECT length(PasswordHash) FROM local_operators;"));
        Assert.Equal(0L, Scalar(raw, "SELECT count(*) FROM sqlite_schema WHERE name LIKE 'legacy_v42_%';"));
        Assert.Equal("ok", Scalar(raw, "PRAGMA quick_check;"));
    }

    [Theory]
    [InlineData("INSERT INTO voucher_sales VALUES ('s','v','legacy',NULL,1,'YER',100,0,100,0,'2026-01-01');", "voucher_sales")]
    [InlineData("INSERT INTO accounting_ledger VALUES ('l',1,'YER',100,'old','legacy',NULL,NULL,'2026-01-01');", "accounting_ledger")]
    public void V42PreviewWithUnattributedFinancialHistoryFailsWithoutDataLoss(string insert, string table)
    {
        using var file = new TestFile();
        using (var c = DatabaseStore.Open(file.Path))
        {
            RecreateLegacyFixture(c, 42);
            Execute(c, LegacyCommercialTables);
            Execute(c, insert);
        }
        Assert.Throws<InvalidOperationException>(() => DatabaseStore.OpenExisting(file.Path));
        using var raw = file.OpenRaw();
        Assert.Equal(42L, Scalar(raw, "PRAGMA user_version;"));
        Assert.Equal(1L, Scalar(raw, "SELECT count(*) FROM " + table + ";"));
        Assert.Equal("ok", Scalar(raw, "PRAGMA quick_check;"));
    }
}
