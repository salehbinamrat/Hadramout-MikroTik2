using System.Globalization;

namespace Hadramout.Core;

public enum BatchChunkStatus
{
    Pending = 0,
    Prepared = 1,
    Dispatched = 2,
    Confirmed = 3,
    Uncertain = 4,
    FailedBeforeDispatch = 5,
    ReconciledAbsent = 6
}

public sealed record ChunkedBatchTarget(
    Guid RouterId,
    BackendKind Backend,
    Guid PlanId)
{
    public void Validate()
    {
        if (RouterId == Guid.Empty)
        {
            throw new ArgumentException("Router ID must not be empty.", nameof(RouterId));
        }

        if (Backend is not (BackendKind.Hotspot or BackendKind.UserManager6 or BackendKind.UserManager7))
        {
            throw new ArgumentOutOfRangeException(
                nameof(Backend),
                Backend,
                "Chunked voucher batches are only supported for Hotspot, UserManager6, and UserManager7.");
        }

        if (PlanId == Guid.Empty)
        {
            throw new ArgumentException("Plan ID must not be empty.", nameof(PlanId));
        }
    }
}

public sealed record BatchChunkDescriptor(
    int ChunkIndex,
    int StartItemIndex,
    int ItemCount,
    string IdempotencyKey,
    BatchChunkStatus Status,
    string? LastError = null,
    string? ReconciliationEvidenceId = null);

public sealed record BatchProgressSnapshot(
    Guid BatchId,
    Guid RouterId,
    BackendKind Backend,
    Guid PlanId,
    int TotalItems,
    int ConfirmedItems,
    int UncertainItems,
    int PendingItems,
    int FailedBeforeDispatchItems,
    int ReconciledAbsentItems,
    bool RequiresManualReconciliation)
{
    public double ConfirmedPercentage =>
        TotalItems == 0 ? 0d : Math.Round(ConfirmedItems * 100d / TotalItems, 2);
}

/// <summary>
/// Plans and coordinates bounded chunked voucher batches (1 to 10,000 items) with a strict fail-closed
/// state machine, target binding (Router/Backend/Plan), deterministic per-chunk idempotency keys,
/// and crash-safe resume semantics. Dispatched or Uncertain chunks can NEVER transition to Pending,
/// Prepared, or FailedBeforeDispatch and require independent router readback reconciliation.
/// </summary>
public sealed class ChunkedBatchCoordinator
{
    public const int MaxSupportedBatchSize = 10_000;
    public const int DefaultChunkSize = 100;
    public const int MaxChunkSize = 200;

    private readonly Lock sync = new();
    private readonly List<BatchChunkDescriptor> chunks;

    public Guid BatchId { get; }
    public ChunkedBatchTarget Target { get; }
    public int TotalItems { get; }
    public int ChunkSize { get; }

    public IReadOnlyList<BatchChunkDescriptor> Chunks
    {
        get
        {
            lock (sync)
            {
                return chunks.ToArray();
            }
        }
    }

    public ChunkedBatchCoordinator(
        Guid batchId,
        ChunkedBatchTarget target,
        int totalItems,
        int chunkSize = DefaultChunkSize)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("Batch ID must not be empty.", nameof(batchId));
        }

        ArgumentNullException.ThrowIfNull(target);
        target.Validate();

        if (totalItems is < 1 or > MaxSupportedBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalItems),
                $"Total items must be between 1 and {MaxSupportedBatchSize}.");
        }

        if (chunkSize is < 1 or > MaxChunkSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(chunkSize),
                $"Chunk size must be between 1 and {MaxChunkSize}.");
        }

        BatchId = batchId;
        Target = target;
        TotalItems = totalItems;
        ChunkSize = chunkSize;
        chunks = BuildChunks(batchId, target, totalItems, chunkSize);
    }

    private ChunkedBatchCoordinator(
        Guid batchId,
        ChunkedBatchTarget target,
        int totalItems,
        int chunkSize,
        List<BatchChunkDescriptor> restoredChunks)
    {
        BatchId = batchId;
        Target = target;
        TotalItems = totalItems;
        ChunkSize = chunkSize;
        chunks = restoredChunks;
    }

    public static ChunkedBatchCoordinator Rehydrate(
        Guid batchId,
        ChunkedBatchTarget target,
        int totalItems,
        int chunkSize,
        IReadOnlyList<BatchChunkDescriptor> persistedChunks)
    {
        if (batchId == Guid.Empty)
        {
            throw new ArgumentException("Batch ID must not be empty.", nameof(batchId));
        }

        ArgumentNullException.ThrowIfNull(target);
        target.Validate();
        ArgumentNullException.ThrowIfNull(persistedChunks);

        if (totalItems is < 1 or > MaxSupportedBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(totalItems));
        }

        if (chunkSize is < 1 or > MaxChunkSize)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize));
        }

        List<BatchChunkDescriptor> expected = BuildChunks(batchId, target, totalItems, chunkSize);
        if (persistedChunks.Count != expected.Count)
        {
            throw new InvalidDataException("Persisted chunk count does not match batch plan.");
        }

        var restored = new List<BatchChunkDescriptor>(expected.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            BatchChunkDescriptor item = persistedChunks[i];
            BatchChunkDescriptor template = expected[i];
            if (item.ChunkIndex != template.ChunkIndex ||
                item.StartItemIndex != template.StartItemIndex ||
                item.ItemCount != template.ItemCount ||
                !string.Equals(item.IdempotencyKey, template.IdempotencyKey, StringComparison.Ordinal) ||
                !Enum.IsDefined(item.Status))
            {
                throw new InvalidDataException($"Persisted chunk {i} violates immutable batch identity or bounds.");
            }

            if (item.Status == BatchChunkStatus.ReconciledAbsent &&
                string.IsNullOrWhiteSpace(item.ReconciliationEvidenceId))
            {
                throw new InvalidDataException($"Persisted chunk {i} is ReconciledAbsent without reconciliation evidence.");
            }

            restored.Add(item);
        }

        return new ChunkedBatchCoordinator(batchId, target, totalItems, chunkSize, restored);
    }

    public void VerifyTargetForResume(ChunkedBatchTarget expectedTarget)
    {
        ArgumentNullException.ThrowIfNull(expectedTarget);
        expectedTarget.Validate();

        if (Target != expectedTarget)
        {
            throw new InvalidOperationException(
                "Cannot resume batch on a different router, backend, or plan than originally bound.");
        }
    }

    public static bool IsLegalTransition(BatchChunkStatus current, BatchChunkStatus next) =>
        (current, next) switch
        {
            (BatchChunkStatus.Pending, BatchChunkStatus.Prepared) => true,
            (BatchChunkStatus.Pending, BatchChunkStatus.FailedBeforeDispatch) => true,
            (BatchChunkStatus.Prepared, BatchChunkStatus.Dispatched) => true,
            (BatchChunkStatus.Prepared, BatchChunkStatus.FailedBeforeDispatch) => true,
            (BatchChunkStatus.FailedBeforeDispatch, BatchChunkStatus.Prepared) => true,
            (BatchChunkStatus.Dispatched, BatchChunkStatus.Confirmed) => true,
            (BatchChunkStatus.Dispatched, BatchChunkStatus.Uncertain) => true,
            _ => false
        };

    public IReadOnlyList<BatchChunkDescriptor> GetSafeResumableChunks()
    {
        lock (sync)
        {
            return chunks
                .Where(c => c.Status is BatchChunkStatus.Pending or BatchChunkStatus.Prepared or BatchChunkStatus.FailedBeforeDispatch)
                .ToArray();
        }
    }

    public IReadOnlyList<BatchChunkDescriptor> GetChunksRequiringReconciliation()
    {
        lock (sync)
        {
            return chunks
                .Where(c => c.Status is BatchChunkStatus.Dispatched or BatchChunkStatus.Uncertain)
                .ToArray();
        }
    }

    public BatchChunkDescriptor TransitionChunk(int chunkIndex, BatchChunkStatus nextStatus, string? error = null)
    {
        if (!Enum.IsDefined(nextStatus))
        {
            throw new ArgumentOutOfRangeException(nameof(nextStatus));
        }

        if (nextStatus == BatchChunkStatus.ReconciledAbsent)
        {
            throw new InvalidOperationException(
                "ReconciledAbsent requires explicit independent router readback via ReconcileChunk.");
        }

        lock (sync)
        {
            ValidateIndex(chunkIndex);
            BatchChunkDescriptor current = chunks[chunkIndex];

            if (current.Status is BatchChunkStatus.Confirmed or BatchChunkStatus.ReconciledAbsent)
            {
                throw new InvalidOperationException(
                    $"Chunk {chunkIndex} is already in terminal state '{current.Status}' and is immutable.");
            }

            if (current.Status is BatchChunkStatus.Dispatched or BatchChunkStatus.Uncertain &&
                nextStatus is BatchChunkStatus.Pending or BatchChunkStatus.Prepared or BatchChunkStatus.FailedBeforeDispatch)
            {
                throw new InvalidOperationException(
                    $"Chunk {chunkIndex} is '{current.Status}' and cannot transition to '{nextStatus}'; independent router reconciliation is required.");
            }

            if (!IsLegalTransition(current.Status, nextStatus))
            {
                throw new InvalidOperationException(
                    $"Illegal chunk state transition from '{current.Status}' to '{nextStatus}' on chunk {chunkIndex}.");
            }

            BatchChunkDescriptor updated = current with { Status = nextStatus, LastError = error };
            chunks[chunkIndex] = updated;
            return updated;
        }
    }

    /// <summary>
    /// Resolves a Dispatched or Uncertain chunk only after an independent router readback verification.
    /// Never automatically re-dispatches or resets the chunk to Pending/Prepared/FailedBeforeDispatch.
    /// </summary>
    public BatchChunkDescriptor ReconcileChunk(
        int chunkIndex,
        bool confirmedOnRouter,
        string reconciliationEvidenceId,
        string? notes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reconciliationEvidenceId);

        lock (sync)
        {
            ValidateIndex(chunkIndex);
            BatchChunkDescriptor current = chunks[chunkIndex];

            if (current.Status is not (BatchChunkStatus.Dispatched or BatchChunkStatus.Uncertain))
            {
                throw new InvalidOperationException(
                    $"Only Dispatched or Uncertain chunks can be reconciled (chunk {chunkIndex} is '{current.Status}').");
            }

            BatchChunkStatus nextStatus = confirmedOnRouter
                ? BatchChunkStatus.Confirmed
                : BatchChunkStatus.ReconciledAbsent;

            BatchChunkDescriptor updated = current with
            {
                Status = nextStatus,
                LastError = notes,
                ReconciliationEvidenceId = reconciliationEvidenceId.Trim()
            };
            chunks[chunkIndex] = updated;
            return updated;
        }
    }

    public BatchProgressSnapshot GetProgress()
    {
        lock (sync)
        {
            int confirmed = 0;
            int uncertain = 0;
            int pending = 0;
            int failed = 0;
            int reconciledAbsent = 0;

            foreach (BatchChunkDescriptor chunk in chunks)
            {
                switch (chunk.Status)
                {
                    case BatchChunkStatus.Confirmed:
                        confirmed += chunk.ItemCount;
                        break;
                    case BatchChunkStatus.Dispatched:
                    case BatchChunkStatus.Uncertain:
                        uncertain += chunk.ItemCount;
                        break;
                    case BatchChunkStatus.FailedBeforeDispatch:
                        failed += chunk.ItemCount;
                        break;
                    case BatchChunkStatus.ReconciledAbsent:
                        reconciledAbsent += chunk.ItemCount;
                        break;
                    default:
                        pending += chunk.ItemCount;
                        break;
                }
            }

            return new BatchProgressSnapshot(
                BatchId,
                Target.RouterId,
                Target.Backend,
                Target.PlanId,
                TotalItems,
                confirmed,
                uncertain,
                pending,
                failed,
                reconciledAbsent,
                RequiresManualReconciliation: uncertain > 0);
        }
    }

    public static string BuildIdempotencyKey(Guid batchId, ChunkedBatchTarget target, int chunkIndex) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{batchId:N}:{target.RouterId:N}:{(int)target.Backend}:{target.PlanId:N}:chunk:{chunkIndex:D4}");

    private void ValidateIndex(int chunkIndex)
    {
        if (chunkIndex < 0 || chunkIndex >= chunks.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkIndex));
        }
    }

    private static List<BatchChunkDescriptor> BuildChunks(
        Guid batchId,
        ChunkedBatchTarget target,
        int totalItems,
        int chunkSize)
    {
        var result = new List<BatchChunkDescriptor>((totalItems + chunkSize - 1) / chunkSize);
        int start = 0;
        int index = 0;
        while (start < totalItems)
        {
            int count = Math.Min(chunkSize, totalItems - start);
            string idempotencyKey = BuildIdempotencyKey(batchId, target, index);
            result.Add(new BatchChunkDescriptor(index, start, count, idempotencyKey, BatchChunkStatus.Pending));
            start += count;
            index++;
        }

        return result;
    }
}
