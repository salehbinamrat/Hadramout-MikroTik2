using System.Globalization;
using Hadramout.Core;
using Microsoft.Data.Sqlite;

namespace Hadramout.Infrastructure;

/// <summary>
/// Durable SQLite persistence for <see cref="ChunkedBatchCoordinator"/> backed by centralized SchemaV43
/// (<c>chunked_batch_runs</c> and <c>chunked_batch_chunks</c>). Enforces atomic immediate transactions,
/// immutable Router/Backend/Plan binding, deterministic idempotency keys, and fail-closed state transitions.
/// </summary>
public static class ChunkedBatchStore
{
    public static ChunkedBatchCoordinator CreateRun(
        SqliteConnection connection,
        Guid batchId,
        ChunkedBatchTarget target,
        int totalItems,
        int chunkSize = ChunkedBatchCoordinator.DefaultChunkSize,
        DateTimeOffset? createdUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var coordinator = new ChunkedBatchCoordinator(batchId, target, totalItems, chunkSize);
        string timestamp = (createdUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture);

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            VerifyBatchScopeMatchesTarget(connection, tx, batchId, target);

            using (SqliteCommand insertRun = connection.CreateCommand())
            {
                insertRun.Transaction = tx;
                insertRun.CommandText = """
                    INSERT INTO chunked_batch_runs(BatchId, RouterId, BackendKind, PlanId, TotalItems, ChunkSize, CreatedUtc)
                    VALUES($batchId, $routerId, $backendKind, $planId, $totalItems, $chunkSize, $utc);
                    """;
                insertRun.Parameters.AddWithValue("$batchId", batchId);
                insertRun.Parameters.AddWithValue("$routerId", target.RouterId);
                insertRun.Parameters.AddWithValue("$backendKind", (int)target.Backend);
                insertRun.Parameters.AddWithValue("$planId", target.PlanId);
                insertRun.Parameters.AddWithValue("$totalItems", totalItems);
                insertRun.Parameters.AddWithValue("$chunkSize", chunkSize);
                insertRun.Parameters.AddWithValue("$utc", timestamp);
                insertRun.ExecuteNonQuery();
            }

            using (SqliteCommand insertChunk = connection.CreateCommand())
            {
                insertChunk.Transaction = tx;
                insertChunk.CommandText = """
                    INSERT INTO chunked_batch_chunks(
                        BatchId, ChunkIndex, StartItemIndex, ItemCount, IdempotencyKey,
                        Status, LastError, ReconciliationEvidenceId, UpdatedUtc)
                    VALUES($batchId, $idx, $start, $count, $key, $status, NULL, NULL, $utc);
                    """;
                insertChunk.Parameters.Add("$batchId", SqliteType.Text).Value = batchId;
                SqliteParameter idxParam = insertChunk.Parameters.Add("$idx", SqliteType.Integer);
                SqliteParameter startParam = insertChunk.Parameters.Add("$start", SqliteType.Integer);
                SqliteParameter countParam = insertChunk.Parameters.Add("$count", SqliteType.Integer);
                SqliteParameter keyParam = insertChunk.Parameters.Add("$key", SqliteType.Text);
                SqliteParameter statusParam = insertChunk.Parameters.Add("$status", SqliteType.Integer);
                insertChunk.Parameters.Add("$utc", SqliteType.Text).Value = timestamp;

                foreach (BatchChunkDescriptor chunk in coordinator.Chunks)
                {
                    idxParam.Value = chunk.ChunkIndex;
                    startParam.Value = chunk.StartItemIndex;
                    countParam.Value = chunk.ItemCount;
                    keyParam.Value = chunk.IdempotencyKey;
                    statusParam.Value = (int)chunk.Status;
                    insertChunk.ExecuteNonQuery();
                }
            }

            tx.Commit();
            return coordinator;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    public static ChunkedBatchCoordinator LoadForResume(
        SqliteConnection connection,
        Guid batchId,
        ChunkedBatchTarget expectedTarget)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(expectedTarget);
        expectedTarget.Validate();

        using SqliteTransaction tx = connection.BeginTransaction(deferred: true);
        VerifyBatchScopeMatchesTarget(connection, tx, batchId, expectedTarget);

        Guid persistedRouterId;
        BackendKind persistedBackend;
        Guid persistedPlanId;
        int totalItems;
        int chunkSize;

        using (SqliteCommand readRun = connection.CreateCommand())
        {
            readRun.Transaction = tx;
            readRun.CommandText = """
                SELECT RouterId, BackendKind, PlanId, TotalItems, ChunkSize
                FROM chunked_batch_runs
                WHERE BatchId = $batchId
                LIMIT 1;
                """;
            readRun.Parameters.AddWithValue("$batchId", batchId);
            using SqliteDataReader reader = readRun.ExecuteReader();
            if (!reader.Read())
            {
                throw new InvalidOperationException("Chunked batch run was not found.");
            }

            persistedRouterId = reader.GetGuid(0);
            persistedBackend = (BackendKind)reader.GetInt32(1);
            persistedPlanId = reader.GetGuid(2);
            totalItems = reader.GetInt32(3);
            chunkSize = reader.GetInt32(4);
        }

        var persistedTarget = new ChunkedBatchTarget(persistedRouterId, persistedBackend, persistedPlanId);
        if (persistedTarget != expectedTarget)
        {
            throw new InvalidOperationException(
                "Refused to resume batch: persisted RouterId/Backend/Plan does not match target.");
        }

        var chunks = new List<BatchChunkDescriptor>();
        using (SqliteCommand readChunks = connection.CreateCommand())
        {
            readChunks.Transaction = tx;
            readChunks.CommandText = """
                SELECT ChunkIndex, StartItemIndex, ItemCount, IdempotencyKey, Status, LastError, ReconciliationEvidenceId
                FROM chunked_batch_chunks
                WHERE BatchId = $batchId
                ORDER BY ChunkIndex ASC;
                """;
            readChunks.Parameters.AddWithValue("$batchId", batchId);
            using SqliteDataReader reader = readChunks.ExecuteReader();
            while (reader.Read())
            {
                chunks.Add(new BatchChunkDescriptor(
                    reader.GetInt32(0),
                    reader.GetInt32(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    (BatchChunkStatus)reader.GetInt32(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
        }

        ChunkedBatchCoordinator result = ChunkedBatchCoordinator.Rehydrate(batchId, persistedTarget, totalItems, chunkSize, chunks);
        tx.Commit();
        return result;
    }

    public static BatchChunkDescriptor TransitionChunk(
        SqliteConnection connection,
        Guid batchId,
        ChunkedBatchTarget expectedTarget,
        int chunkIndex,
        BatchChunkStatus nextStatus,
        string? error = null,
        DateTimeOffset? updatedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(expectedTarget);
        expectedTarget.Validate();

        if (!Enum.IsDefined(nextStatus))
        {
            throw new ArgumentOutOfRangeException(nameof(nextStatus));
        }

        if (nextStatus == BatchChunkStatus.ReconciledAbsent)
        {
            throw new InvalidOperationException(
                "ReconciledAbsent requires explicit independent router readback via ReconcileChunk.");
        }

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            VerifyBatchScopeMatchesTarget(connection, tx, batchId, expectedTarget);
            VerifyRunTarget(connection, tx, batchId, expectedTarget);
            BatchChunkDescriptor current = ReadChunkForUpdate(connection, tx, batchId, chunkIndex);

            if (current.Status is BatchChunkStatus.Confirmed or BatchChunkStatus.ReconciledAbsent)
            {
                throw new InvalidOperationException(
                    $"Chunk {chunkIndex} is already in terminal state '{current.Status}'.");
            }

            if (current.Status is BatchChunkStatus.Dispatched or BatchChunkStatus.Uncertain &&
                nextStatus is BatchChunkStatus.Pending or BatchChunkStatus.Prepared or BatchChunkStatus.FailedBeforeDispatch)
            {
                throw new InvalidOperationException(
                    $"Chunk {chunkIndex} is '{current.Status}' and cannot transition to '{nextStatus}'; independent router reconciliation is required.");
            }

            if (!ChunkedBatchCoordinator.IsLegalTransition(current.Status, nextStatus))
            {
                throw new InvalidOperationException(
                    $"Illegal chunk state transition from '{current.Status}' to '{nextStatus}' on chunk {chunkIndex}.");
            }

            using SqliteCommand update = connection.CreateCommand();
            update.Transaction = tx;
            update.CommandText = """
                UPDATE chunked_batch_chunks
                SET Status = $nextStatus, LastError = $err, UpdatedUtc = $utc
                WHERE BatchId = $batchId AND ChunkIndex = $idx AND Status = $currentStatus;
                """;
            update.Parameters.AddWithValue("$nextStatus", (int)nextStatus);
            update.Parameters.AddWithValue("$err", (object?)error ?? DBNull.Value);
            update.Parameters.AddWithValue("$utc", (updatedUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$batchId", batchId);
            update.Parameters.AddWithValue("$idx", chunkIndex);
            update.Parameters.AddWithValue("$currentStatus", (int)current.Status);

            if (update.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("Concurrent chunk transition conflict detected.");
            }

            tx.Commit();
            return current with { Status = nextStatus, LastError = error };
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    public static BatchChunkDescriptor ReconcileChunk(
        SqliteConnection connection,
        Guid batchId,
        ChunkedBatchTarget expectedTarget,
        int chunkIndex,
        bool confirmedOnRouter,
        string reconciliationEvidenceId,
        string? notes = null,
        DateTimeOffset? updatedUtc = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(expectedTarget);
        expectedTarget.Validate();
        ArgumentException.ThrowIfNullOrWhiteSpace(reconciliationEvidenceId);

        using SqliteTransaction tx = connection.BeginTransaction(deferred: false);
        try
        {
            VerifyBatchScopeMatchesTarget(connection, tx, batchId, expectedTarget);
            VerifyRunTarget(connection, tx, batchId, expectedTarget);
            BatchChunkDescriptor current = ReadChunkForUpdate(connection, tx, batchId, chunkIndex);

            if (current.Status is not (BatchChunkStatus.Dispatched or BatchChunkStatus.Uncertain))
            {
                throw new InvalidOperationException(
                    $"Only Dispatched or Uncertain chunks can be reconciled (chunk {chunkIndex} is '{current.Status}').");
            }

            BatchChunkStatus nextStatus = confirmedOnRouter
                ? BatchChunkStatus.Confirmed
                : BatchChunkStatus.ReconciledAbsent;
            string trimmedEvidence = reconciliationEvidenceId.Trim();

            using SqliteCommand update = connection.CreateCommand();
            update.Transaction = tx;
            update.CommandText = """
                UPDATE chunked_batch_chunks
                SET Status = $nextStatus, LastError = $err, ReconciliationEvidenceId = $ev, UpdatedUtc = $utc
                WHERE BatchId = $batchId AND ChunkIndex = $idx AND Status = $currentStatus;
                """;
            update.Parameters.AddWithValue("$nextStatus", (int)nextStatus);
            update.Parameters.AddWithValue("$err", (object?)notes ?? DBNull.Value);
            update.Parameters.AddWithValue("$ev", trimmedEvidence);
            update.Parameters.AddWithValue("$utc", (updatedUtc ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture));
            update.Parameters.AddWithValue("$batchId", batchId);
            update.Parameters.AddWithValue("$idx", chunkIndex);
            update.Parameters.AddWithValue("$currentStatus", (int)current.Status);

            if (update.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("Concurrent chunk reconciliation conflict detected.");
            }

            tx.Commit();
            return current with
            {
                Status = nextStatus,
                LastError = notes,
                ReconciliationEvidenceId = trimmedEvidence
            };
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private static void VerifyBatchScopeMatchesTarget(
        SqliteConnection connection,
        SqliteTransaction tx,
        Guid batchId,
        ChunkedBatchTarget target)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT count(*)
            FROM voucher_batches vb
            JOIN plans p ON p.Id = vb.PlanId AND p.BackendId = vb.BackendId
            JOIN backends b ON b.Id = vb.BackendId
            WHERE vb.Id = $batchId
              AND b.RouterId = $routerId
              AND b.Kind = $backendKind
              AND p.Id = $planId;
            """;
        cmd.Parameters.AddWithValue("$batchId", batchId);
        cmd.Parameters.AddWithValue("$routerId", target.RouterId);
        cmd.Parameters.AddWithValue("$backendKind", (int)target.Backend);
        cmd.Parameters.AddWithValue("$planId", target.PlanId);

        if ((long)cmd.ExecuteScalar()! != 1)
        {
            throw new InvalidOperationException(
                "Batch ID does not exist or does not match the specified RouterId, BackendKind, and PlanId.");
        }
    }

    private static void VerifyRunTarget(
        SqliteConnection connection,
        SqliteTransaction tx,
        Guid batchId,
        ChunkedBatchTarget expectedTarget)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT RouterId, BackendKind, PlanId
            FROM chunked_batch_runs
            WHERE BatchId = $batchId
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$batchId", batchId);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new InvalidOperationException("Chunked batch run was not found.");
        }

        var actual = new ChunkedBatchTarget(reader.GetGuid(0), (BackendKind)reader.GetInt32(1), reader.GetGuid(2));
        if (actual != expectedTarget)
        {
            throw new InvalidOperationException(
                "Target mismatch: operation rejected because RouterId, BackendKind, or PlanId does not match the batch run.");
        }
    }

    private static BatchChunkDescriptor ReadChunkForUpdate(
        SqliteConnection connection,
        SqliteTransaction tx,
        Guid batchId,
        int chunkIndex)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT ChunkIndex, StartItemIndex, ItemCount, IdempotencyKey, Status, LastError, ReconciliationEvidenceId
            FROM chunked_batch_chunks
            WHERE BatchId = $batchId AND ChunkIndex = $idx
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$batchId", batchId);
        cmd.Parameters.AddWithValue("$idx", chunkIndex);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read())
        {
            throw new ArgumentOutOfRangeException(nameof(chunkIndex), "Chunk index does not exist for this batch.");
        }

        return new BatchChunkDescriptor(
            reader.GetInt32(0),
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.GetString(3),
            (BatchChunkStatus)reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }
}
