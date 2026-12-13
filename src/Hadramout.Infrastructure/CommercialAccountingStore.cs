using System.Globalization;
using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Infrastructure;

public sealed record DistributorRecord(
    Guid Id,
    string Name,
    string? Phone,
    decimal CommissionPercent,
    bool IsActive,
    DateTimeOffset CreatedUtc);

public sealed record DistributorBalanceSummary(
    Guid DistributorId,
    string DistributorName,
    string CurrencyCode,
    decimal TotalAllocatedSales,
    decimal TotalCommissionEarned,
    decimal TotalPaymentsReceived,
    decimal RemainingDebt);

public sealed record VoucherPrintAuditEntry(
    Guid Id,
    Guid VoucherId,
    Guid OperatorId,
    string OperatorName,
    bool IsReprint,
    bool SpoolerSubmitted,
    string JobDescription,
    DateTimeOffset OccurredUtc);

/// <summary>
/// Atomic SQLite persistence for commercial sales, refunds, distributors, expenses, cashbox ledger,
/// and print audit records backed by centralized SchemaV43.
/// Enforces service-layer RBAC, verified router-confirmed voucher existence, duplicate-sale rejection,
/// append-only ledger immutability, and non-negative cashbox guards.
/// </summary>
public static class CommercialAccountingStore
{
    internal static DistributorRecord CreateDistributor(
        SqliteConnection connection,
        Guid operatorId,
        string name,
        string? phone,
        decimal commissionPercent,
        DateTimeOffset? createdUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (commissionPercent is < 0m or > 100m)
        {
            throw new ArgumentOutOfRangeException(nameof(commissionPercent), "Commission percent must be 0..100.");
        }

        var record = new DistributorRecord(
            Guid.NewGuid(),
            name.Trim(),
            string.IsNullOrWhiteSpace(phone) ? null : phone.Trim(),
            decimal.Round(commissionPercent, 2, MidpointRounding.AwayFromZero),
            IsActive: true,
            createdUtc ?? DateTimeOffset.UtcNow);

        int basisPoints = (int)decimal.Round(record.CommissionPercent * 100m, 0, MidpointRounding.AwayFromZero);

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            _ = UserRoleStore.AuthorizeAction(connection, operatorId, AppPermission.ManageSales, nameof(CreateDistributor), tx);

            using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO distributors(Id, Name, Phone, CommissionBasisPoints, IsActive, CreatedUtc)
                VALUES($id, $name, $phone, $bp, 1, $utc);
                """;
            cmd.Parameters.AddWithValue("$id", record.Id);
            cmd.Parameters.AddWithValue("$name", record.Name);
            cmd.Parameters.AddWithValue("$phone", (object?)record.Phone ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$bp", basisPoints);
            cmd.Parameters.AddWithValue("$utc", record.CreatedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();

            tx.Commit();
            return record;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    // Historical creation evidence only; does not establish current activation, identity, or sale/print eligibility.
    public static bool IsVoucherConfirmedOnRouter(
        SqliteConnection connection,
        Guid voucherId,
        SqliteTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (voucherId == Guid.Empty)
        {
            return false;
        }

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT EXISTS(
                SELECT 1 FROM voucher_reservations v
                WHERE v.Id = $vid
                  AND (
                      EXISTS(SELECT 1 FROM hotspot_disabled_observations o WHERE o.ReservationId = v.Id)
                      OR EXISTS(SELECT 1 FROM hotspot_creation_recoveries r WHERE r.ReservationId = v.Id)
                      OR EXISTS(SELECT 1 FROM um6_create_evidence e WHERE e.ReservationId = v.Id AND e.Kind = 2)
                      OR EXISTS(SELECT 1 FROM um6_recovery_evidence r WHERE r.ReservationId = v.Id)
                      OR EXISTS(SELECT 1 FROM um7_disabled_observations o WHERE o.ReservationId = v.Id)
                      OR EXISTS(SELECT 1 FROM um7_recovery_evidence r WHERE r.ReservationId = v.Id)
                  )
            );
            """;
        cmd.Parameters.AddWithValue("$vid", voucherId);
        return (long)cmd.ExecuteScalar()! == 1;
    }

    internal static SaleRecord RecordSale(
        SqliteConnection connection,
        Guid operatorId,
        Guid voucherId,
        PaymentMethod paymentMethod,
        MoneyAmount grossAmount,
        MoneyAmount? discountAmount = null,
        Guid? distributorId = null,
        DateTimeOffset? recordedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (voucherId == Guid.Empty)
        {
            throw new ArgumentException("Voucher ID must not be empty.", nameof(voucherId));
        }

        if (!Enum.IsDefined(paymentMethod))
            throw new ArgumentOutOfRangeException(nameof(paymentMethod));

        ArgumentNullException.ThrowIfNull(grossAmount);
        if (grossAmount.Amount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(grossAmount));
        }

        MoneyAmount discount = discountAmount ?? MoneyAmount.Zero(grossAmount.CurrencyCode);
        if (discount.Amount < 0m || discount.Amount > grossAmount.Amount)
        {
            throw new ArgumentOutOfRangeException(nameof(discountAmount));
        }

        MoneyAmount net = grossAmount.Subtract(discount);
        DateTimeOffset now = recordedUtc ?? DateTimeOffset.UtcNow;

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            LocalOperatorAccount op = UserRoleStore.AuthorizeAction(
                connection, operatorId, AppPermission.ManageSales, nameof(RecordSale), tx);

            RequireVoucherExistsAndConfirmed(connection, tx, voucherId);

            if (distributorId.HasValue)
            {
                RequireActiveDistributor(connection, tx, distributorId.Value);
            }

            var sale = new SaleRecord(
                Guid.NewGuid(),
                voucherId,
                op.Username,
                paymentMethod,
                grossAmount,
                discount,
                net,
                now,
                distributorId,
                IsRefunded: false);

            using (SqliteCommand cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO voucher_sales(
                        Id, VoucherId, OperatorId, OperatorName, DistributorId, PaymentMethod,
                        CurrencyCode, GrossMinor, DiscountMinor, NetMinor, IsRefunded, RecordedUtc)
                    VALUES($id, $vid, $opId, $op, $dist, $pm, $cur, $gross, $disc, $net, 0, $utc);
                    """;
                cmd.Parameters.AddWithValue("$id", sale.Id);
                cmd.Parameters.AddWithValue("$vid", sale.VoucherId);
                cmd.Parameters.AddWithValue("$opId", op.Id);
                cmd.Parameters.AddWithValue("$op", sale.OperatorName);
                cmd.Parameters.AddWithValue("$dist", sale.DistributorId.HasValue ? sale.DistributorId.Value : DBNull.Value);
                cmd.Parameters.AddWithValue("$pm", (int)sale.PaymentMethod);
                cmd.Parameters.AddWithValue("$cur", sale.NetAmount.CurrencyCode);
                cmd.Parameters.AddWithValue("$gross", ToMinorUnits(sale.GrossAmount.Amount));
                cmd.Parameters.AddWithValue("$disc", ToMinorUnits(sale.DiscountAmount.Amount));
                cmd.Parameters.AddWithValue("$net", ToMinorUnits(sale.NetAmount.Amount));
                cmd.Parameters.AddWithValue("$utc", sale.RecordedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }

            if (sale.PaymentMethod != PaymentMethod.Credit)
            {
                InsertLedgerRow(
                    connection,
                    tx,
                    LedgerEntryKind.Revenue,
                    sale.NetAmount,
                    $"Voucher sale ({sale.VoucherId:N})",
                    op.Id,
                    op.Username,
                    sale.DistributorId,
                    sale.Id,
                    now);
            }

            tx.Commit();
            return sale;
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067)
        {
            tx.Rollback();
            throw new InvalidOperationException("Voucher has already been sold; duplicate sale rejected by database.", ex);
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    internal static void RefundSale(
        SqliteConnection connection,
        Guid operatorId,
        Guid voucherId,
        string reason = "Voucher refund",
        bool allowNegativeCashBox = false,
        DateTimeOffset? refundedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            LocalOperatorAccount op = UserRoleStore.AuthorizeAction(
                connection, operatorId, AppPermission.ManageAccounting, nameof(RefundSale), tx);
            if (allowNegativeCashBox)
                RoleAccessPolicy.RequirePermission(op.Role, AppPermission.ManageSystemSettings, "OverrideNegativeCashBox");

            Guid saleId;
            string currency;
            long netMinor;
            PaymentMethod paymentMethod;
            Guid? distributorId;

            using (SqliteCommand find = connection.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = """
                    SELECT Id, CurrencyCode, NetMinor, PaymentMethod, DistributorId
                    FROM voucher_sales
                    WHERE VoucherId = $vid AND IsRefunded = 0
                    LIMIT 1;
                    """;
                find.Parameters.AddWithValue("$vid", voucherId);
                using SqliteDataReader reader = find.ExecuteReader();
                if (!reader.Read())
                {
                    throw new InvalidOperationException("No active sale found for the specified voucher.");
                }

                saleId = reader.GetGuid(0);
                currency = reader.GetString(1);
                netMinor = reader.GetInt64(2);
                paymentMethod = (PaymentMethod)reader.GetInt32(3);
                distributorId = reader.IsDBNull(4) ? null : reader.GetGuid(4);
            }

            if (paymentMethod != PaymentMethod.Credit && !allowNegativeCashBox)
            {
                long currentBalanceMinor = GetCashBoxNetMinor(connection, tx, currency);
                if (currentBalanceMinor < netMinor)
                {
                    throw new InvalidOperationException(
                        $"Insufficient cashbox balance in {currency} for refund; unauthorized negative balance rejected.");
                }
            }

            using (SqliteCommand update = connection.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = "UPDATE voucher_sales SET IsRefunded = 1 WHERE Id = $id AND IsRefunded = 0;";
                update.Parameters.AddWithValue("$id", saleId);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new InvalidOperationException("Concurrent refund conflict detected.");
                }
            }

            if (paymentMethod != PaymentMethod.Credit)
            {
                InsertLedgerRow(
                    connection,
                    tx,
                    LedgerEntryKind.Refund,
                    new MoneyAmount(FromMinorUnits(netMinor), currency),
                    $"{reason.Trim()} ({voucherId:N})",
                    op.Id,
                    op.Username,
                    distributorId,
                    saleId,
                    refundedUtc ?? DateTimeOffset.UtcNow);
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    internal static void RecordExpense(
        SqliteConnection connection,
        Guid operatorId,
        MoneyAmount amount,
        string description,
        bool allowNegativeCashBox = false,
        DateTimeOffset? recordedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (amount.Amount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount));
        }

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            LocalOperatorAccount op = UserRoleStore.AuthorizeAction(
                connection, operatorId, AppPermission.ManageAccounting, nameof(RecordExpense), tx);
            if (allowNegativeCashBox)
                RoleAccessPolicy.RequirePermission(op.Role, AppPermission.ManageSystemSettings, "OverrideNegativeCashBox");

            long expenseMinor = ToMinorUnits(amount.Amount);
            if (!allowNegativeCashBox)
            {
                long currentBalanceMinor = GetCashBoxNetMinor(connection, tx, amount.CurrencyCode);
                if (currentBalanceMinor < expenseMinor)
                {
                    throw new InvalidOperationException(
                        $"Insufficient cashbox balance in {amount.CurrencyCode} for expense; unauthorized negative balance rejected.");
                }
            }

            InsertLedgerRow(
                connection,
                tx,
                LedgerEntryKind.Expense,
                amount,
                description.Trim(),
                op.Id,
                op.Username,
                distributorId: null,
                referenceId: null,
                recordedUtc ?? DateTimeOffset.UtcNow);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    internal static void RecordDistributorSettlement(
        SqliteConnection connection,
        Guid operatorId,
        Guid distributorId,
        MoneyAmount amount,
        string description = "Distributor payment",
        DateTimeOffset? recordedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        if (distributorId == Guid.Empty)
        {
            throw new ArgumentException("Distributor ID must not be empty.", nameof(distributorId));
        }

        if (amount.Amount <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount));
        }

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            LocalOperatorAccount op = UserRoleStore.AuthorizeAction(
                connection, operatorId, AppPermission.ManageAccounting, nameof(RecordDistributorSettlement), tx);

            RequireActiveDistributor(connection, tx, distributorId);

            InsertLedgerRow(
                connection,
                tx,
                LedgerEntryKind.DistributorSettlement,
                amount,
                description.Trim(),
                op.Id,
                op.Username,
                distributorId,
                referenceId: distributorId,
                recordedUtc ?? DateTimeOffset.UtcNow);
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    internal static VoucherPrintAuditEntry RecordVoucherPrintAudit(
        SqliteConnection connection,
        Guid operatorId,
        Guid voucherId,
        bool isReprint,
        bool spoolerSubmitted,
        string jobDescription,
        DateTimeOffset? occurredUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobDescription);

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            LocalOperatorAccount op = UserRoleStore.AuthorizeAction(
                connection, operatorId, AppPermission.PrintVouchers, nameof(RecordVoucherPrintAudit), tx);

            RequireVoucherExistsAndConfirmed(connection, tx, voucherId);

            using (SqliteCommand prior = connection.CreateCommand())
            {
                prior.Transaction = tx;
                prior.CommandText = "SELECT EXISTS(SELECT 1 FROM voucher_print_audit WHERE VoucherId = $id AND SpoolerSubmitted = 1);";
                prior.Parameters.AddWithValue("$id", voucherId);
                bool previouslySubmitted = (long)prior.ExecuteScalar()! == 1;
                if (previouslySubmitted != isReprint)
                    throw new InvalidOperationException("Print audit state differs from prior spooler submissions; review required.");
            }

            var entry = new VoucherPrintAuditEntry(
                Guid.NewGuid(),
                voucherId,
                op.Id,
                op.Username,
                isReprint,
                spoolerSubmitted,
                jobDescription.Trim(),
                occurredUtc ?? DateTimeOffset.UtcNow);

            using SqliteCommand cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO voucher_print_audit(
                    Id, VoucherId, OperatorId, OperatorName, IsReprint, SpoolerSubmitted, JobDescription, OccurredUtc)
                VALUES($id, $vid, $opId, $opName, $reprint, $spooler, $job, $utc);
                """;
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.Parameters.AddWithValue("$vid", entry.VoucherId);
            cmd.Parameters.AddWithValue("$opId", entry.OperatorId);
            cmd.Parameters.AddWithValue("$opName", entry.OperatorName);
            cmd.Parameters.AddWithValue("$reprint", entry.IsReprint ? 1 : 0);
            cmd.Parameters.AddWithValue("$spooler", entry.SpoolerSubmitted ? 1 : 0);
            cmd.Parameters.AddWithValue("$job", entry.JobDescription);
            cmd.Parameters.AddWithValue("$utc", entry.OccurredUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();

            tx.Commit();
            return entry;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    public static CashBoxSummary ReadAuthorizedCashBox(SqliteConnection connection,
        AuthenticatedOperatorSession session, string currencyCode = "YER")
    {
        ArgumentNullException.ThrowIfNull(session);
        // Financial reads require accounting permission, not merely permission to sell.
        session.Require(connection, AppPermission.ManageAccounting, nameof(ReadAuthorizedCashBox));
        return GetCashBoxSummary(connection, currencyCode);
    }

    internal static CashBoxSummary GetCashBoxSummary(SqliteConnection connection, string currencyCode = "YER")
    {
        ArgumentNullException.ThrowIfNull(connection);
        string currency = new MoneyAmount(0m, currencyCode).CurrencyCode;

        long revenue = 0;
        long expenses = 0;
        long refunds = 0;

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Kind, COALESCE(SUM(AmountMinor), 0)
            FROM accounting_ledger
            WHERE CurrencyCode = $cur
            GROUP BY Kind;
            """;
        cmd.Parameters.AddWithValue("$cur", currency);
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var kind = (LedgerEntryKind)reader.GetInt32(0);
            long total = reader.GetInt64(1);
            switch (kind)
            {
                case LedgerEntryKind.Revenue:
                case LedgerEntryKind.DistributorSettlement:
                    revenue += total;
                    break;
                case LedgerEntryKind.Expense:
                    expenses += total;
                    break;
                case LedgerEntryKind.Refund:
                    refunds += total;
                    break;
            }
        }

        return new CashBoxSummary(
            currency,
            FromMinorUnits(revenue),
            FromMinorUnits(expenses),
            FromMinorUnits(refunds),
            FromMinorUnits(revenue - expenses - refunds));
    }

    internal static DistributorBalanceSummary GetDistributorBalance(
        SqliteConnection connection,
        Guid distributorId,
        string currencyCode = "YER")
    {
        ArgumentNullException.ThrowIfNull(connection);
        string currency = new MoneyAmount(0m, currencyCode).CurrencyCode;

        string name;
        int commissionBp;
        using (SqliteCommand info = connection.CreateCommand())
        {
            info.CommandText = "SELECT Name, CommissionBasisPoints FROM distributors WHERE Id = $id LIMIT 1;";
            info.Parameters.AddWithValue("$id", distributorId);
            using SqliteDataReader r = info.ExecuteReader();
            if (!r.Read())
            {
                throw new InvalidOperationException("Distributor not found.");
            }

            name = r.GetString(0);
            commissionBp = r.GetInt32(1);
        }

        long activeSalesMinor;
        using (SqliteCommand sales = connection.CreateCommand())
        {
            sales.CommandText = """
                SELECT COALESCE(SUM(NetMinor), 0)
                FROM voucher_sales
                WHERE DistributorId = $id AND CurrencyCode = $cur AND IsRefunded = 0;
                """;
            sales.Parameters.AddWithValue("$id", distributorId);
            sales.Parameters.AddWithValue("$cur", currency);
            activeSalesMinor = Convert.ToInt64(sales.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        long paidMinor;
        using (SqliteCommand paid = connection.CreateCommand())
        {
            paid.CommandText = """
                SELECT COALESCE(SUM(AmountMinor), 0)
                FROM accounting_ledger
                WHERE DistributorId = $id AND CurrencyCode = $cur AND Kind = $kind;
                """;
            paid.Parameters.AddWithValue("$id", distributorId);
            paid.Parameters.AddWithValue("$cur", currency);
            paid.Parameters.AddWithValue("$kind", (int)LedgerEntryKind.DistributorSettlement);
            paidMinor = Convert.ToInt64(paid.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        decimal totalSales = FromMinorUnits(activeSalesMinor);
        decimal commission = decimal.Round(totalSales * (commissionBp / 10_000m), 2, MidpointRounding.AwayFromZero);
        decimal payments = FromMinorUnits(paidMinor);
        decimal remainingDebt = decimal.Round(totalSales - commission - payments, 2, MidpointRounding.AwayFromZero);

        return new DistributorBalanceSummary(
            distributorId,
            name,
            currency,
            totalSales,
            commission,
            payments,
            remainingDebt);
    }

    private static void RequireVoucherExistsAndConfirmed(
        SqliteConnection connection,
        SqliteTransaction tx,
        Guid voucherId)
    {
        using (SqliteCommand existsCmd = connection.CreateCommand())
        {
            existsCmd.Transaction = tx;
            existsCmd.CommandText = "SELECT count(*) FROM voucher_reservations WHERE Id = $vid;";
            existsCmd.Parameters.AddWithValue("$vid", voucherId);
            existsCmd.Parameters.AddWithValue("$vid", voucherId);
            if ((long)existsCmd.ExecuteScalar()! != 1)
            {
                throw new InvalidOperationException("Voucher does not exist in local reservations.");
            }
        }

        if (!IsVoucherConfirmedOnRouter(connection, voucherId, tx))
        {
            throw new InvalidOperationException(
                "Voucher is not confirmed on the target router; unconfirmed reservations cannot be sold or printed.");
        }
    }

    private static void RequireActiveDistributor(
        SqliteConnection connection,
        SqliteTransaction tx,
        Guid distributorId)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT IsActive FROM distributors WHERE Id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", distributorId);
        object? result = cmd.ExecuteScalar();
        if (result is null || Convert.ToInt32(result, CultureInfo.InvariantCulture) != 1)
        {
            throw new InvalidOperationException("Distributor is missing or inactive.");
        }
    }

    private static long GetCashBoxNetMinor(
        SqliteConnection connection,
        SqliteTransaction tx,
        string currency)
    {
        long revenue = 0;
        long expenses = 0;
        long refunds = 0;

        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT Kind, COALESCE(SUM(AmountMinor), 0)
            FROM accounting_ledger
            WHERE CurrencyCode = $cur
            GROUP BY Kind;
            """;
        cmd.Parameters.AddWithValue("$cur", currency);
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var kind = (LedgerEntryKind)reader.GetInt32(0);
            long total = reader.GetInt64(1);
            switch (kind)
            {
                case LedgerEntryKind.Revenue:
                case LedgerEntryKind.DistributorSettlement:
                    revenue += total;
                    break;
                case LedgerEntryKind.Expense:
                    expenses += total;
                    break;
                case LedgerEntryKind.Refund:
                    refunds += total;
                    break;
            }
        }

        return revenue - expenses - refunds;
    }

    private static void InsertLedgerRow(
        SqliteConnection connection,
        SqliteTransaction tx,
        LedgerEntryKind kind,
        MoneyAmount amount,
        string description,
        Guid operatorId,
        string operatorName,
        Guid? distributorId,
        Guid? referenceId,
        DateTimeOffset recordedUtc)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO accounting_ledger(
                Id, Kind, CurrencyCode, AmountMinor, Description,
                OperatorId, OperatorName, DistributorId, ReferenceId, RecordedUtc)
            VALUES($id, $kind, $cur, $amt, $desc, $opId, $op, $dist, $ref, $utc);
            """;
        cmd.Parameters.AddWithValue("$id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("$kind", (int)kind);
        cmd.Parameters.AddWithValue("$cur", amount.CurrencyCode);
        cmd.Parameters.AddWithValue("$amt", ToMinorUnits(amount.Amount));
        cmd.Parameters.AddWithValue("$desc", description);
        cmd.Parameters.AddWithValue("$opId", operatorId);
        cmd.Parameters.AddWithValue("$op", operatorName);
        cmd.Parameters.AddWithValue("$dist", distributorId.HasValue ? distributorId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$ref", referenceId.HasValue ? referenceId.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$utc", recordedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private static long ToMinorUnits(decimal amount) =>
        (long)decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);

    private static decimal FromMinorUnits(long minorUnits) =>
        decimal.Round(minorUnits / 100m, 2, MidpointRounding.AwayFromZero);
}
