using System.Globalization;
using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Infrastructure;

/// <summary>
/// Read-only SQLite reporting store for UI-13 (Technical & Financial Reports) backed by SchemaV43.
/// Enforces fail-closed RBAC on financial/export queries and never fabricates unconfirmed metrics.
/// </summary>
public static class ReportingStore
{
    public static TechnicalInventoryReport GetTechnicalInventoryReport(
        SqliteConnection connection,
        DateTimeOffset? generatedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);

        using var tx = connection.BeginTransaction(deferred: true);
        int sites = CountScalar(connection, tx, "SELECT COUNT(*) FROM sites;");
        int routers = CountScalar(connection, tx, "SELECT COUNT(*) FROM routers;");
        int backends = CountScalar(connection, tx, "SELECT COUNT(*) FROM backends;");
        int plans = CountScalar(connection, tx, "SELECT COUNT(*) FROM plans;");
        int batches = CountScalar(connection, tx, "SELECT COUNT(*) FROM voucher_batches;");
        int reserved = CountScalar(connection, tx, "SELECT COUNT(*) FROM voucher_reservations;");
        int confirmed = CountScalar(connection, tx, """
            SELECT COUNT(*) FROM voucher_reservations v
            WHERE EXISTS(SELECT 1 FROM hotspot_disabled_observations o WHERE o.ReservationId = v.Id)
               OR EXISTS(SELECT 1 FROM hotspot_creation_recoveries r WHERE r.ReservationId = v.Id)
               OR EXISTS(SELECT 1 FROM um6_create_evidence e WHERE e.ReservationId = v.Id AND e.Kind = 2)
               OR EXISTS(SELECT 1 FROM um6_recovery_evidence r WHERE r.ReservationId = v.Id)
               OR EXISTS(SELECT 1 FROM um7_disabled_observations o WHERE o.ReservationId = v.Id)
               OR EXISTS(SELECT 1 FROM um7_recovery_evidence r WHERE r.ReservationId = v.Id);
            """);
        int runs = CountScalar(connection, tx, """
            SELECT COUNT(*) FROM chunked_batch_runs r
            WHERE EXISTS (SELECT 1 FROM chunked_batch_chunks c
                WHERE c.BatchId = r.BatchId AND c.Status NOT IN (3, 6));
            """);
        int uncertainChunks = CountScalar(connection, tx, """
            SELECT COUNT(*) FROM chunked_batch_chunks
            WHERE Status IN (2, 4);
            """);

        tx.Commit();
        return new TechnicalInventoryReport(
            sites,
            routers,
            backends,
            plans,
            batches,
            reserved,
            confirmed,
            runs,
            uncertainChunks,
            generatedUtc ?? DateTimeOffset.UtcNow);
    }

    public static FinancialPeriodReport ReadAuthorizedFinancialReport(SqliteConnection connection,
        AuthenticatedOperatorSession session, ReportDateRange range, string currencyCode = "YER")
    {
        ArgumentNullException.ThrowIfNull(session);
        var account = session.Require(connection, AppPermission.ExportData | AppPermission.ManageAccounting, nameof(ReadAuthorizedFinancialReport));
        return GetFinancialPeriodReport(connection, account.Id, range, currencyCode);
    }

    public static IReadOnlyList<DistributorStatementRow> ReadAuthorizedDistributorStatements(SqliteConnection connection,
        AuthenticatedOperatorSession session, string currencyCode = "YER")
    {
        ArgumentNullException.ThrowIfNull(session);
        var account = session.Require(connection, AppPermission.ExportData | AppPermission.ManageAccounting, nameof(ReadAuthorizedDistributorStatements));
        return GetDistributorStatements(connection, account.Id, currencyCode);
    }

    public static IReadOnlyList<VoucherPrintAuditRow> ReadAuthorizedPrintAudit(SqliteConnection connection,
        AuthenticatedOperatorSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var account = session.Require(connection, AppPermission.ExportData | AppPermission.PrintVouchers, nameof(ReadAuthorizedPrintAudit));
        return GetPrintAuditReport(connection, account.Id);
    }

    internal static FinancialPeriodReport GetFinancialPeriodReport(
        SqliteConnection connection,
        Guid operatorId,
        ReportDateRange range,
        string currencyCode = "YER",
        DateTimeOffset? generatedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(range);
        range.Validate();
        string currency = new MoneyAmount(0m, currencyCode).CurrencyCode;

        using var tx = connection.BeginTransaction(deferred: true);
        _ = UserRoleStore.AuthorizeAction(connection, operatorId, AppPermission.ExportData | AppPermission.ManageAccounting, nameof(GetFinancialPeriodReport), tx);

        string fromIso = range.FromUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)[..27];
        string toIso = range.ToUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)[..27];

        int activeSalesCount = 0;
        int refundedSalesCount = 0;
        long grossMinor = 0;
        long discountMinor = 0;
        long netMinor = 0;

        using (SqliteCommand salesCmd = connection.CreateCommand())
        {
            salesCmd.Transaction = tx;
            salesCmd.CommandText = """
                SELECT IsRefunded, COUNT(*), COALESCE(SUM(GrossMinor), 0), COALESCE(SUM(DiscountMinor), 0), COALESCE(SUM(NetMinor), 0)
                FROM voucher_sales
                WHERE CurrencyCode = $cur AND (strftime('%Y-%m-%dT%H:%M:%S', substr(RecordedUtc,1,19) || substr(RecordedUtc,28)) || substr(RecordedUtc,20,8)) >= $from AND (strftime('%Y-%m-%dT%H:%M:%S', substr(RecordedUtc,1,19) || substr(RecordedUtc,28)) || substr(RecordedUtc,20,8)) <= $to
                GROUP BY IsRefunded;
                """;
            salesCmd.Parameters.AddWithValue("$cur", currency);
            salesCmd.Parameters.AddWithValue("$from", fromIso);
            salesCmd.Parameters.AddWithValue("$to", toIso);
            using SqliteDataReader reader = salesCmd.ExecuteReader();
            while (reader.Read())
            {
                bool isRefunded = reader.GetInt32(0) == 1;
                int cnt = reader.GetInt32(1);
                if (isRefunded)
                {
                    refundedSalesCount += cnt;
                }
                else
                {
                    activeSalesCount += cnt;
                    grossMinor += reader.GetInt64(2);
                    discountMinor += reader.GetInt64(3);
                    netMinor += reader.GetInt64(4);
                }
            }
        }

        long cashRevenueMinor = 0;
        long settlementsMinor = 0;
        long refundsMinor = 0;
        long expensesMinor = 0;

        using (SqliteCommand ledgerCmd = connection.CreateCommand())
        {
            ledgerCmd.Transaction = tx;
            ledgerCmd.CommandText = """
                SELECT Kind, COALESCE(SUM(AmountMinor), 0)
                FROM accounting_ledger
                WHERE CurrencyCode = $cur AND (strftime('%Y-%m-%dT%H:%M:%S', substr(RecordedUtc,1,19) || substr(RecordedUtc,28)) || substr(RecordedUtc,20,8)) >= $from AND (strftime('%Y-%m-%dT%H:%M:%S', substr(RecordedUtc,1,19) || substr(RecordedUtc,28)) || substr(RecordedUtc,20,8)) <= $to
                GROUP BY Kind;
                """;
            ledgerCmd.Parameters.AddWithValue("$cur", currency);
            ledgerCmd.Parameters.AddWithValue("$from", fromIso);
            ledgerCmd.Parameters.AddWithValue("$to", toIso);
            using SqliteDataReader reader = ledgerCmd.ExecuteReader();
            while (reader.Read())
            {
                var kind = (LedgerEntryKind)reader.GetInt32(0);
                long amount = reader.GetInt64(1);
                switch (kind)
                {
                    case LedgerEntryKind.Revenue:
                        cashRevenueMinor += amount;
                        break;
                    case LedgerEntryKind.DistributorSettlement:
                        settlementsMinor += amount;
                        break;
                    case LedgerEntryKind.Refund:
                        refundsMinor += amount;
                        break;
                    case LedgerEntryKind.Expense:
                        expensesMinor += amount;
                        break;
                }
            }
        }

        long netCashFlowMinor = cashRevenueMinor + settlementsMinor - refundsMinor - expensesMinor;

        tx.Commit();
        return new FinancialPeriodReport(
            currency,
            range.FromUtc,
            range.ToUtc,
            activeSalesCount,
            refundedSalesCount,
            FromMinor(grossMinor),
            FromMinor(discountMinor),
            FromMinor(netMinor),
            FromMinor(cashRevenueMinor),
            FromMinor(settlementsMinor),
            FromMinor(refundsMinor),
            FromMinor(expensesMinor),
            FromMinor(netCashFlowMinor),
            generatedUtc ?? DateTimeOffset.UtcNow);
    }

    internal static IReadOnlyList<DistributorStatementRow> GetDistributorStatements(
        SqliteConnection connection,
        Guid operatorId,
        string currencyCode = "YER")
    {
        ArgumentNullException.ThrowIfNull(connection);
        string currency = new MoneyAmount(0m, currencyCode).CurrencyCode;
        _ = UserRoleStore.AuthorizeAction(connection, operatorId, AppPermission.ExportData | AppPermission.ManageAccounting, nameof(GetDistributorStatements));

        var ids = new List<(Guid Id, decimal CommissionPercent)>();
        using (SqliteCommand cmd = connection.CreateCommand())
        {
            cmd.CommandText = "SELECT Id, CommissionBasisPoints FROM distributors ORDER BY Name ASC;";
            using SqliteDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                ids.Add((reader.GetGuid(0), reader.GetInt32(1) / 100m));
            }
        }

        var rows = new List<DistributorStatementRow>(ids.Count);
        foreach ((Guid id, decimal commissionPct) in ids)
        {
            DistributorBalanceSummary bal = CommercialAccountingStore.GetDistributorBalance(connection, id, currency);
            rows.Add(new DistributorStatementRow(
                bal.DistributorId,
                bal.DistributorName,
                commissionPct,
                bal.TotalAllocatedSales,
                bal.TotalCommissionEarned,
                bal.TotalPaymentsReceived,
                bal.RemainingDebt));
        }

        return rows;
    }

    internal static IReadOnlyList<VoucherPrintAuditRow> GetPrintAuditReport(
        SqliteConnection connection,
        Guid operatorId,
        int limit = 500)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (limit is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        _ = UserRoleStore.AuthorizeAction(connection, operatorId, AppPermission.ExportData | AppPermission.PrintVouchers, nameof(GetPrintAuditReport));

        var rows = new List<VoucherPrintAuditRow>();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, VoucherId, OperatorName, IsReprint, SpoolerSubmitted, JobDescription, OccurredUtc
            FROM voucher_print_audit
            ORDER BY OccurredUtc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            rows.Add(new VoucherPrintAuditRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetInt32(3) == 1,
                reader.GetInt32(4) == 1,
                reader.GetString(5),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return rows;
    }

    private static int CountScalar(SqliteConnection connection, SqliteTransaction tx, string sql)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return Convert.ToInt32(cmd.ExecuteScalar()!, CultureInfo.InvariantCulture);
    }

    private static decimal FromMinor(long minor) => minor / 100m;
}
