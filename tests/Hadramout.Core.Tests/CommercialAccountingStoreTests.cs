using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class CommercialAccountingStoreTests
{
    [Fact]
    public void EnforcesRouterConfirmationRbacImmutabilityAndNonNegativeCashboxAtomically()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hm-acct-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "hadramout.db");

        try
        {
            using SqliteConnection connection = DatabaseStore.Open(dbPath);

            LocalOperatorAccount admin = UserRoleStore.CreateOperator(connection, "admin", "AdminPass!2026", UserRole.SystemAdmin);
            LocalOperatorAccount clerk = UserRoleStore.CreateOperator(connection, "clerk", "ClerkPass!2026", UserRole.SalesClerk);
            LocalOperatorAccount accountant = UserRoleStore.CreateOperator(connection, "accountant", "AcctPass!2026", UserRole.Accountant);
            LocalOperatorAccount viewer = UserRoleStore.CreateOperator(connection, "viewer", "ViewPass!2026", UserRole.ReadOnly);

            (Guid confirmedV1, Guid confirmedV2, Guid unconfirmedV3) = SeedVouchers(connection);

            Assert.True(CommercialAccountingStore.IsVoucherConfirmedOnRouter(connection, confirmedV1));
            Assert.True(CommercialAccountingStore.IsVoucherConfirmedOnRouter(connection, confirmedV2));
            Assert.False(CommercialAccountingStore.IsVoucherConfirmedOnRouter(connection, unconfirmedV3));

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                CommercialAccountingStore.RecordSale(connection, clerk.Id, confirmedV1, (PaymentMethod)99, new MoneyAmount(500m, "YER")));

            // 1. Nonexistent voucher cannot be sold
            var missingVoucher = Assert.Throws<InvalidOperationException>(() =>
                CommercialAccountingStore.RecordSale(connection, clerk.Id, Guid.NewGuid(), PaymentMethod.Cash, new MoneyAmount(500m, "YER")));
            Assert.Contains("Voucher does not exist", missingVoucher.Message, StringComparison.Ordinal);

            // 2. Unconfirmed voucher reservation cannot be sold
            var unconfirmedVoucher = Assert.Throws<InvalidOperationException>(() =>
                CommercialAccountingStore.RecordSale(connection, clerk.Id, unconfirmedV3, PaymentMethod.Cash, new MoneyAmount(500m, "YER")));
            Assert.Contains("Voucher is not confirmed", unconfirmedVoucher.Message, StringComparison.Ordinal);
            using (var rejectedSales = connection.CreateCommand())
            {
                rejectedSales.CommandText = "SELECT (SELECT count(*) FROM voucher_sales) + (SELECT count(*) FROM accounting_ledger);";
                Assert.Equal(0L, (long)rejectedSales.ExecuteScalar()!);
            }

            // 3. Unauthorized operator (ReadOnly) is rejected inside the service layer
            Assert.Throws<UnauthorizedAccessException>(() =>
                CommercialAccountingStore.RecordSale(connection, viewer.Id, confirmedV1, PaymentMethod.Cash, new MoneyAmount(500m, "YER")));

            DistributorRecord dist = CommercialAccountingStore.CreateDistributor(
                connection,
                admin.Id,
                name: "موزع المكلا 1",
                phone: "770000001",
                commissionPercent: 10m);

            // 4. Confirmed vouchers succeed
            CommercialAccountingStore.RecordSale(connection, clerk.Id, confirmedV1, PaymentMethod.Credit, new MoneyAmount(1000m, "YER"), distributorId: dist.Id);
            CommercialAccountingStore.RecordSale(connection, clerk.Id, confirmedV2, PaymentMethod.Cash, new MoneyAmount(500m, "YER"));

            // 5. Duplicate sale of active voucher is rejected atomically
            Assert.Throws<InvalidOperationException>(() =>
                CommercialAccountingStore.RecordSale(connection, clerk.Id, confirmedV1, PaymentMethod.Cash, new MoneyAmount(1000m, "YER")));

            // 6. Unauthorized negative cashbox expense is rejected (current cash = 500 YER)
            Assert.Throws<InvalidOperationException>(() =>
                CommercialAccountingStore.RecordExpense(connection, accountant.Id, new MoneyAmount(600m, "YER"), "مصروف يتجاوز الرصيد"));

            Assert.Throws<UnauthorizedAccessException>(() => CommercialAccountingStore.RecordExpense(connection,
                accountant.Id, new MoneyAmount(600m, "YER"), "مصروف", allowNegativeCashBox: true));
            Assert.Throws<UnauthorizedAccessException>(() => CommercialAccountingStore.RefundSale(connection,
                accountant.Id, confirmedV2, allowNegativeCashBox: true));

            // 7. SalesClerk cannot refund or record expenses (ManageAccounting required)
            Assert.Throws<UnauthorizedAccessException>(() =>
                CommercialAccountingStore.RefundSale(connection, clerk.Id, confirmedV2));

            // 8. Accountant records distributor settlement (+400), refunds v2 (-500), records expense (-150) => net 250
            CommercialAccountingStore.RecordDistributorSettlement(connection, accountant.Id, dist.Id, new MoneyAmount(400m, "YER"));
            CommercialAccountingStore.RefundSale(connection, accountant.Id, confirmedV2, "طلب استرداد");
            CommercialAccountingStore.RecordExpense(connection, accountant.Id, new MoneyAmount(150m, "YER"), "ورق طباعة");

            DistributorBalanceSummary balance = CommercialAccountingStore.GetDistributorBalance(connection, dist.Id, "YER");
            Assert.Equal(1000m, balance.TotalAllocatedSales);
            Assert.Equal(100m, balance.TotalCommissionEarned);
            Assert.Equal(400m, balance.TotalPaymentsReceived);
            Assert.Equal(500m, balance.RemainingDebt);

            CashBoxSummary cashBox = CommercialAccountingStore.GetCashBoxSummary(connection, "YER");
            Assert.Equal(900m, cashBox.TotalRevenue); // 500 cash sale + 400 distributor settlement
            Assert.Equal(500m, cashBox.TotalRefunds);
            Assert.Equal(150m, cashBox.TotalExpenses);
            Assert.Equal(250m, cashBox.NetBalance);

            // 9. Print audit requires PrintVouchers permission and confirmed voucher
            Assert.Throws<UnauthorizedAccessException>(() =>
                CommercialAccountingStore.RecordVoucherPrintAudit(connection, viewer.Id, confirmedV1, isReprint: false, spoolerSubmitted: true, "Batch A4"));
            Assert.Throws<InvalidOperationException>(() =>
                CommercialAccountingStore.RecordVoucherPrintAudit(connection, clerk.Id, unconfirmedV3, isReprint: false, spoolerSubmitted: true, "Batch A4"));

            VoucherPrintAuditEntry audit = CommercialAccountingStore.RecordVoucherPrintAudit(
                connection, clerk.Id, confirmedV1, isReprint: false, spoolerSubmitted: true, "Batch A4");
            Assert.Equal(clerk.Username, audit.OperatorName);
            Assert.Throws<InvalidOperationException>(() => CommercialAccountingStore.RecordVoucherPrintAudit(
                connection, clerk.Id, confirmedV1, isReprint: false, spoolerSubmitted: true, "Duplicate first print"));
            Assert.True(CommercialAccountingStore.RecordVoucherPrintAudit(connection, clerk.Id, confirmedV1,
                isReprint: true, spoolerSubmitted: true, "Explicit reprint").IsReprint);


            // 10. SQLite immutability triggers abort direct UPDATE/DELETE on accounting_ledger and voucher_print_audit
            using (SqliteCommand tamperLedger = connection.CreateCommand())
            {
                tamperLedger.CommandText = "DELETE FROM accounting_ledger;";
                Assert.Throws<SqliteException>(() => tamperLedger.ExecuteNonQuery());
            }

            using (SqliteCommand tamperUpdate = connection.CreateCommand())
            {
                tamperUpdate.CommandText = "UPDATE accounting_ledger SET AmountMinor = 0;";
                Assert.Throws<SqliteException>(() => tamperUpdate.ExecuteNonQuery());
            }

            using (SqliteCommand tamperAudit = connection.CreateCommand())
            {
                tamperAudit.CommandText = "DELETE FROM voucher_print_audit;";
                Assert.Throws<SqliteException>(() => tamperAudit.ExecuteNonQuery());
            }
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

    private static (Guid Confirmed1, Guid Confirmed2, Guid Unconfirmed) SeedVouchers(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<NetworkDbContext>()
            .UseSqlite(connection)
            .Options;

        using var db = new NetworkDbContext(options);
        var site = new Site { Name = "Mukalla-Core" };
        var router = new Router { SiteId = site.Id, Name = "RB1100-UM6" };
        var backend = new Backend { RouterId = router.Id, Kind = BackendKind.UserManager6 };
        var plan = new Plan { BackendId = backend.Id, Name = "1GB-Card" };
        var batch = new VoucherBatch { BackendId = backend.Id, PlanId = plan.Id };
        var v1 = new VoucherReservation { BackendId = backend.Id, BatchId = batch.Id, Username = "card-1001" };
        var v2 = new VoucherReservation { BackendId = backend.Id, BatchId = batch.Id, Username = "card-1002" };
        var v3 = new VoucherReservation { BackendId = backend.Id, BatchId = batch.Id, Username = "card-1003" };

        db.Sites.Add(site);
        db.Routers.Add(router);
        db.Backends.Add(backend);
        db.Plans.Add(plan);
        db.Batches.Add(batch);
        db.Reservations.AddRange(v1, v2, v3);
        db.SaveChanges();

        string leafSha = new string('A', 64);
        using (SqliteCommand targetCmd = connection.CreateCommand())
        {
            targetCmd.CommandText = """
                INSERT INTO router_targets(RouterId, Host, Port, CertificateName, LeafSha256, TrustedRootDer)
                VALUES($rid, '10.10.0.1', 8729, 'router.local', $sha, X'010203');
                """;
            targetCmd.Parameters.AddWithValue("$rid", router.Id);
            targetCmd.Parameters.AddWithValue("$sha", leafSha);
            targetCmd.ExecuteNonQuery();
        }

        ConfirmUm6Voucher(connection, router.Id, backend.Id, batch.Id, plan.Id, plan.Name, leafSha, v1.Id, v1.Username, "*1A");
        ConfirmUm6Voucher(connection, router.Id, backend.Id, batch.Id, plan.Id, plan.Name, leafSha, v2.Id, v2.Username, "*1B");

        return (v1.Id, v2.Id, v3.Id);
    }

    private static void ConfirmUm6Voucher(
        SqliteConnection connection,
        Guid routerId,
        Guid backendId,
        Guid batchId,
        Guid planId,
        string planName,
        string leafSha,
        Guid reservationId,
        string username,
        string remoteId)
    {
        using (SqliteCommand j = connection.CreateCommand())
        {
            j.CommandText = """
                INSERT INTO um6_create_journal(ReservationId, BackendId, RouterId, Customer, Username, State)
                VALUES($res, $bid, $rid, 'admin', $u, 1);
                """;
            j.Parameters.AddWithValue("$res", reservationId);
            j.Parameters.AddWithValue("$bid", backendId);
            j.Parameters.AddWithValue("$rid", routerId);
            j.Parameters.AddWithValue("$u", username);
            j.ExecuteNonQuery();
        }

        using (SqliteCommand intent = connection.CreateCommand())
        {
            intent.CommandText = """
                INSERT INTO um6_create_intents(ReservationId, BatchId, PlanId, PlanName, LeafSha256, ProfileOwner, ProfileName)
                VALUES($res, $batch, $plan, $planName, $sha, 'admin', 'prof-1gb');
                """;
            intent.Parameters.AddWithValue("$res", reservationId);
            intent.Parameters.AddWithValue("$batch", batchId);
            intent.Parameters.AddWithValue("$plan", planId);
            intent.Parameters.AddWithValue("$planName", planName);
            intent.Parameters.AddWithValue("$sha", leafSha);
            intent.ExecuteNonQuery();
        }

        using (SqliteCommand sec = connection.CreateCommand())
        {
            sec.CommandText = """
                INSERT INTO um6_voucher_secrets(ReservationId, PasswordEnvelope)
                VALUES($res, X'01020304');
                """;
            sec.Parameters.AddWithValue("$res", reservationId);
            sec.ExecuteNonQuery();
        }

        foreach (int state in new[] { 2, 4 })
        {
            using SqliteCommand upd = connection.CreateCommand();
            upd.CommandText = "UPDATE um6_create_journal SET State = $s WHERE ReservationId = $res;";
            upd.Parameters.AddWithValue("$s", state);
            upd.Parameters.AddWithValue("$res", reservationId);
            upd.ExecuteNonQuery();
        }

        foreach (int kind in new[] { 1, 2 })
        {
            using SqliteCommand ev = connection.CreateCommand();
            ev.CommandText = """
                INSERT INTO um6_create_evidence(ReservationId, Kind, RemoteId)
                VALUES($res, $kind, $remote);
                """;
            ev.Parameters.AddWithValue("$res", reservationId);
            ev.Parameters.AddWithValue("$kind", kind);
            ev.Parameters.AddWithValue("$remote", remoteId);
            ev.ExecuteNonQuery();
        }
    }
}
