using Hadramout.Infrastructure;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed partial class DatabaseDurabilityTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(42)]
    public void LegacyUpgradeRejectsExistingOrphanAndPreservesVersionAndData(int version)
    {
        using var file = new TestFile();
        using (var c = DatabaseStore.Open(file.Path))
            RecreateLegacyFixture(c, version);

        // Reproduce a legacy file created by a writer with foreign keys disabled.
        using (var raw = file.OpenRaw())
        {
            Execute(raw, "PRAGMA foreign_keys=OFF;");
            Assert.Equal(0L, Scalar(raw, "PRAGMA foreign_keys;"));
            Execute(raw, """
                INSERT INTO routers(Id, SiteId, Name) VALUES ('orphan-router', 'missing-site', 'retained');
                """);
        }

        var failure = Assert.Throws<InvalidOperationException>(() => DatabaseStore.OpenExisting(file.Path));
        Assert.Contains("foreign key integrity check failed", failure.Message, StringComparison.Ordinal);

        using (var raw = file.OpenRaw())
        {
            Assert.Equal((long)version, Scalar(raw, "PRAGMA user_version;"));
            Assert.Equal(0L, Scalar(raw, "SELECT count(*) FROM sqlite_schema WHERE name='local_operators';"));
            Assert.Equal("retained", Scalar(raw, "SELECT Name FROM routers WHERE Id='orphan-router';"));
            Assert.Equal(1L, Scalar(raw, "SELECT count(*) FROM pragma_foreign_key_check;"));

            // Explicit synthetic repair only, never part of production migration.
            Execute(raw, "INSERT INTO sites(Id, Name) VALUES ('missing-site', 'restored-parent');");
        }

        using var upgraded = DatabaseStore.OpenExisting(file.Path);
        Assert.Equal((long)DatabaseStore.CurrentSchemaVersion, Scalar(upgraded, "PRAGMA user_version;"));
        Assert.Equal(0L, Scalar(upgraded, "SELECT count(*) FROM pragma_foreign_key_check;"));
        Assert.Equal("retained", Scalar(upgraded, "SELECT Name FROM routers WHERE Id='orphan-router';"));
        DatabaseBackup.ValidateConnection(upgraded, fullIntegrityCheck: true);
    }
}
