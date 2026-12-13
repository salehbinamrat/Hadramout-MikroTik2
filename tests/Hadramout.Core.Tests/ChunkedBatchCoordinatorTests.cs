using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class ChunkedBatchCoordinatorTests
{
    private static ChunkedBatchTarget CreateTarget() =>
        new(Guid.NewGuid(), BackendKind.Hotspot, Guid.NewGuid());

    [Theory]
    [InlineData(1, 100, 1)]
    [InlineData(100, 100, 1)]
    [InlineData(500, 100, 5)]
    [InlineData(1_000, 100, 10)]
    [InlineData(5_000, 100, 50)]
    [InlineData(10_000, 100, 100)]
    public void SplitsSupportedBatchSizesIntoBoundedChunksWithDeterministicIdempotencyKeys(
        int totalItems,
        int chunkSize,
        int expectedChunks)
    {
        Guid batchId = Guid.NewGuid();
        ChunkedBatchTarget target = CreateTarget();

        var c1 = new ChunkedBatchCoordinator(batchId, target, totalItems, chunkSize);
        var c2 = new ChunkedBatchCoordinator(batchId, target, totalItems, chunkSize);

        Assert.Equal(expectedChunks, c1.Chunks.Count);
        Assert.Equal(expectedChunks, c1.GetSafeResumableChunks().Count);
        Assert.Empty(c1.GetChunksRequiringReconciliation());
        Assert.Equal(totalItems, c1.Chunks.Sum(c => c.ItemCount));

        for (int i = 0; i < expectedChunks; i++)
        {
            Assert.Equal(c1.Chunks[i].IdempotencyKey, c2.Chunks[i].IdempotencyKey);
            Assert.Contains(batchId.ToString("N"), c1.Chunks[i].IdempotencyKey, StringComparison.Ordinal);
            Assert.Contains(target.RouterId.ToString("N"), c1.Chunks[i].IdempotencyKey, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void BlocksAutoResendAndIllegalDowngradeOfDispatchedOrUncertainChunks()
    {
        ChunkedBatchTarget target = CreateTarget();
        var coordinator = new ChunkedBatchCoordinator(Guid.NewGuid(), target, totalItems: 300, chunkSize: 100);

        // Chunk 0: Pending -> Prepared -> Dispatched -> Confirmed
        coordinator.TransitionChunk(0, BatchChunkStatus.Prepared);
        coordinator.TransitionChunk(0, BatchChunkStatus.Dispatched);
        coordinator.TransitionChunk(0, BatchChunkStatus.Confirmed);

        // Chunk 1: Pending -> Prepared -> Dispatched (simulated crash before response)
        coordinator.TransitionChunk(1, BatchChunkStatus.Prepared);
        coordinator.TransitionChunk(1, BatchChunkStatus.Dispatched);

        Assert.Single(coordinator.GetSafeResumableChunks());
        Assert.Equal(2, coordinator.GetSafeResumableChunks()[0].ChunkIndex);
        Assert.Single(coordinator.GetChunksRequiringReconciliation());
        Assert.Equal(1, coordinator.GetChunksRequiringReconciliation()[0].ChunkIndex);

        // Illegal transitions from Dispatched must throw
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(1, BatchChunkStatus.Pending));
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(1, BatchChunkStatus.Prepared));
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(1, BatchChunkStatus.FailedBeforeDispatch));

        // Transition to Uncertain, then verify illegal transitions from Uncertain also throw
        coordinator.TransitionChunk(1, BatchChunkStatus.Uncertain, "Timeout reading router reply");
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(1, BatchChunkStatus.Pending));
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(1, BatchChunkStatus.Prepared));
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(1, BatchChunkStatus.FailedBeforeDispatch));

        // Direct Pending -> Confirmed shortcut must throw
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(2, BatchChunkStatus.Confirmed));

        // Terminal Confirmed chunk cannot transition again
        Assert.Throws<InvalidOperationException>(() => coordinator.TransitionChunk(0, BatchChunkStatus.Uncertain));

        BatchProgressSnapshot progress = coordinator.GetProgress();
        Assert.Equal(100, progress.ConfirmedItems);
        Assert.Equal(100, progress.UncertainItems);
        Assert.Equal(100, progress.PendingItems);
        Assert.True(progress.RequiresManualReconciliation);
    }

    [Fact]
    public void AllowsExplicitReconciliationWithEvidenceAndRejectsDifferentRouterOnResume()
    {
        ChunkedBatchTarget target = CreateTarget();
        var coordinator = new ChunkedBatchCoordinator(Guid.NewGuid(), target, totalItems: 200, chunkSize: 100);

        coordinator.TransitionChunk(0, BatchChunkStatus.Prepared);
        coordinator.TransitionChunk(0, BatchChunkStatus.Dispatched);
        coordinator.TransitionChunk(0, BatchChunkStatus.Uncertain, "VPN drop");

        // ReconcileAbsent requires ReconcileChunk, not TransitionChunk
        Assert.Throws<InvalidOperationException>(() =>
            coordinator.TransitionChunk(0, BatchChunkStatus.ReconciledAbsent));

        BatchChunkDescriptor reconciled = coordinator.ReconcileChunk(
            0,
            confirmedOnRouter: false,
            reconciliationEvidenceId: "readback-2026-001",
            notes: "Verified absent on router");

        Assert.Equal(BatchChunkStatus.ReconciledAbsent, reconciled.Status);
        Assert.Equal("readback-2026-001", reconciled.ReconciliationEvidenceId);

        // Terminal ReconciledAbsent cannot be mutated
        Assert.Throws<InvalidOperationException>(() =>
            coordinator.TransitionChunk(0, BatchChunkStatus.Prepared));

        // Resuming against a different router must be refused
        var differentRouter = target with { RouterId = Guid.NewGuid() };
        Assert.Throws<InvalidOperationException>(() => coordinator.VerifyTargetForResume(differentRouter));
        coordinator.VerifyTargetForResume(target);
    }

    [Fact]
    public void HandlesConcurrentChunkTransitionsSafely()
    {
        ChunkedBatchTarget target = CreateTarget();
        var coordinator = new ChunkedBatchCoordinator(Guid.NewGuid(), target, totalItems: 2_000, chunkSize: 100);

        Parallel.For(0, 20, i =>
        {
            coordinator.TransitionChunk(i, BatchChunkStatus.Prepared);
            coordinator.TransitionChunk(i, BatchChunkStatus.Dispatched);
            coordinator.TransitionChunk(i, BatchChunkStatus.Confirmed);
        });

        BatchProgressSnapshot progress = coordinator.GetProgress();
        Assert.Equal(2_000, progress.ConfirmedItems);
        Assert.Equal(0, progress.PendingItems);
        Assert.False(progress.RequiresManualReconciliation);
    }
}
