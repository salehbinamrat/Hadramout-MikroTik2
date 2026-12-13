using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class ReportingStoreTests
{
    [Fact]
    public void GeneratesAccurateTechnicalFinancialDistributorAndPrintAuditReportsAndNeutralizesCsvFormulas()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hm-rep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "hadramout.db");

        try
        {
            using SqliteConnection connection = DatabaseStore.Open(dbPath);
            LocalOperatorAccount admin = UserRoleStore.CreateOperator(connection, "admin", "AdminPass!2026", UserRole.SystemAdmin);
            LocalOperatorAccount clerk = UserRoleStore.CreateOperator(connection, "clerk", "ClerkPass!2026", UserRole.SalesClerk);
            LocalOperatorAccount viewer = UserRoleStore.CreateOperator(connection, "viewer", "ViewPass!2026", UserRole.ReadOnly);

            (Guid confirmedV1, Guid unconfirmedV2) = SeedScope(connection);
            DateTimeOffset t0 = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

            DistributorRecord dist = CommercialAccountingStore.CreateDistributor(
                connection, admin.Id, "=SUM(A1:A5) موزع", "770000009", 10m, t0);

            CommercialAccountingStore.RecordSale(
                connection, clerk.Id, confirmedV1, PaymentMethod.Cash, new MoneyAmount(1000m, "YER"),
                new MoneyAmount(100m, "YER"), dist.Id, t0.AddMinutes(5));
            CommercialAccountingStore.RecordExpense(
                connection, admin.Id, new MoneyAmount(200m, "YER"), "ورق حراري", recordedUtc: t0.AddMinutes(10));
            CommercialAccountingStore.RecordVoucherPrintAudit(
                connection, clerk.Id, confirmedV1, isReprint: false, spoolerSubmitted: true, "+CMD|job", t0.AddMinutes(15));

            // 1. Technical inventory report distinguishes reserved (2) vs confirmed (1)
            TechnicalInventoryReport tech = ReportingStore.GetTechnicalInventoryReport(connection, t0.AddHours(1));
            Assert.Equal(1, tech.SiteCount);
            Assert.Equal(1, tech.RouterCount);
            Assert.Equal(1, tech.BackendCount);
            Assert.Equal(1, tech.PlanCount);
            Assert.Equal(1, tech.BatchCount);
            Assert.Equal(2, tech.ReservedVoucherCount);
            Assert.Equal(1, tech.ConfirmedVoucherCount);
            Assert.True(unconfirmedV2 != Guid.Empty);

            // 2. Unauthorized ReadOnly operator rejected for financial/export reports
            var range = new ReportDateRange(t0.AddHours(-1), t0.AddHours(2));
            Assert.Throws<UnauthorizedAccessException>(() =>
                ReportingStore.GetFinancialPeriodReport(connection, viewer.Id, range, "YER"));

            // 3. Authorized admin gets exact decimal financial summary
            FinancialPeriodReport fin = ReportingStore.GetFinancialPeriodReport(connection, admin.Id, range, "YER", t0.AddHours(1));
            Assert.Equal(1, fin.ActiveSalesCount);
            Assert.Equal(0, fin.RefundedSalesCount);
            Assert.Equal(1000m, fin.GrossSalesTotal);
            Assert.Equal(100m, fin.DiscountsTotal);
            Assert.Equal(900m, fin.NetSalesTotal);
            Assert.Equal(900m, fin.CashRevenueTotal);
            Assert.Equal(200m, fin.ExpensesTotal);
            Assert.Equal(700m, fin.NetCashFlow);

            // 4. Distributor statements & Print audit export neutralize formula injection (=, +)
            IReadOnlyList<DistributorStatementRow> statements = ReportingStore.GetDistributorStatements(connection, admin.Id, "YER");
            Assert.Single(statements);
            string distCsv = SafeReportCsvExporter.ExportDistributorStatements(statements, "YER");
            Assert.Contains("'=SUM(A1:A5) موزع", distCsv, StringComparison.Ordinal);

            IReadOnlyList<VoucherPrintAuditRow> audits = ReportingStore.GetPrintAuditReport(connection, admin.Id);
            Assert.Single(audits);
            string auditCsv = SafeReportCsvExporter.ExportPrintAudit(audits);
            Assert.Contains("'+CMD|job", auditCsv, StringComparison.Ordinal);

            // The same instants expressed at a different UTC offset must select the same rows.
            var offsetRange = new ReportDateRange(range.FromUtc.ToOffset(TimeSpan.FromHours(3)), range.ToUtc.ToOffset(TimeSpan.FromHours(3)));
            var offsetReport = ReportingStore.GetFinancialPeriodReport(connection, admin.Id, offsetRange, "YER");
            Assert.Equal(fin.NetCashFlow, offsetReport.NetCashFlow);
            Assert.Equal(fin.ActiveSalesCount, offsetReport.ActiveSalesCount);

            string finCsv = SafeReportCsvExporter.ExportFinancialReport(fin);
            Assert.Contains("NetCashFlow,700.00,YER", finCsv, StringComparison.Ordinal);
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

    private static (Guid Confirmed1, Guid Unconfirmed2) SeedScope(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<NetworkDbContext>()
            .UseSqlite(connection)
            .Options;

        using var db = new NetworkDbContext(options);
        var site = new Site { Name = "Aden-Site" };
        var router = new Router { SiteId = site.Id, Name = "RB1100-Main" };
        var backend = new Backend { RouterId = router.Id, Kind = BackendKind.UserManager6 };
        var plan = new Plan { BackendId = backend.Id, Name = "5GB-Weekly" };
        var batch = new VoucherBatch { BackendId = backend.Id, PlanId = plan.Id };
        var v1 = new VoucherReservation { BackendId = backend.Id, BatchId = batch.Id, Username = "rep-001" };
        var v2 = new VoucherReservation { BackendId = backend.Id, BatchId = batch.Id, Username = "rep-002" };

        db.Sites.Add(site);
        db.Routers.Add(router);
        db.Backends.Add(backend);
        db.Plans.Add(plan);
        db.Batches.Add(batch);
        db.Reservations.AddRange(v1, v2);
        db.SaveChanges();

        string leafSha = new string('B', 64);
        using (SqliteCommand t = connection.CreateCommand())
        {
            t.CommandText = "INSERT INTO router_targets(RouterId, Host, Port, CertificateName, LeafSha256, TrustedRootDer) VALUES($rid, '10.20.0.1', 8729, 'r.local', $sha, X'0102');";
            t.Parameters.AddWithValue("$rid", router.Id);
            t.Parameters.AddWithValue("$sha", leafSha);
            t.ExecuteNonQuery();
        }

        using (SqliteCommand j = connection.CreateCommand())
        {
            j.CommandText = "INSERT INTO um6_create_journal(ReservationId, BackendId, RouterId, Customer, Username, State) VALUES($res, $bid, $rid, 'admin', $u, 1);";
            j.Parameters.AddWithValue("$res", v1.Id);
            j.Parameters.AddWithValue("$bid", backend.Id);
            j.Parameters.AddWithValue("$rid", router.Id);
            j.Parameters.AddWithValue("$u", v1.Username);
            j.ExecuteNonQuery();
        }

        using (SqliteCommand i = connection.CreateCommand())
        {
            i.CommandText = "INSERT INTO um6_create_intents(ReservationId, BatchId, PlanId, PlanName, LeafSha256, ProfileOwner, ProfileName) VALUES($res, $batch, $plan, $pn, $sha, 'admin', 'prof-5gb');";
            i.Parameters.AddWithValue("$res", v1.Id);
            i.Parameters.AddWithValue("$batch", batch.Id);
            i.Parameters.AddWithValue("$plan", plan.Id);
            i.Parameters.AddWithValue("$pn", plan.Name);
            i.Parameters.AddWithValue("$sha", leafSha);
            i.ExecuteNonQuery();
        }

        using (SqliteCommand s = connection.CreateCommand())
        {
            s.CommandText = "INSERT INTO um6_voucher_secrets(ReservationId, PasswordEnvelope) VALUES($res, X'010203');";
            s.Parameters.AddWithValue("$res", v1.Id);
            s.ExecuteNonQuery();
        }

        foreach (int st in new[] { 2, 4 })
        {
            using SqliteCommand u = connection.CreateCommand();
            u.CommandText = "UPDATE um6_create_journal SET State = $s WHERE ReservationId = $res;";
            u.Parameters.AddWithValue("$s", st);
            u.Parameters.AddWithValue("$res", v1.Id);
            u.ExecuteNonQuery();
        }

        foreach (int kind in new[] { 1, 2 })
        {
            using SqliteCommand ev = connection.CreateCommand();
            ev.CommandText = "INSERT INTO um6_create_evidence(ReservationId, Kind, RemoteId) VALUES($res, $k, '*2A');";
            ev.Parameters.AddWithValue("$res", v1.Id);
            ev.Parameters.AddWithValue("$k", kind);
            ev.ExecuteNonQuery();
        }

        return (v1.Id, v2.Id);
    }
}
