using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class ChunkedBatchStoreTests
{
    [Fact]
    public void PersistsBatchStateAcrossCrashReopenBlocksCrossRouterResumeAndEnforcesSqliteTriggers()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"hm-batch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "hadramout.db");
        string backupPath = Path.Combine(tempDir, "hadramout.bak.db");

        try
        {
            Guid routerId;
            Guid planId;
            Guid batchId;
            ChunkedBatchTarget target;

            using (SqliteConnection c = DatabaseStore.Open(dbPath))
            {
                (routerId, planId, batchId) = SeedBatchScope(c);
                target = new ChunkedBatchTarget(routerId, BackendKind.Hotspot, planId);

                ChunkedBatchCoordinator created = ChunkedBatchStore.CreateRun(c, batchId, target, totalItems: 300, chunkSize: 100);
                Assert.Equal(3, created.Chunks.Count);

                // Chunk 0 -> Confirmed
                ChunkedBatchStore.TransitionChunk(c, batchId, target, 0, BatchChunkStatus.Prepared);
                ChunkedBatchStore.TransitionChunk(c, batchId, target, 0, BatchChunkStatus.Dispatched);
                ChunkedBatchStore.TransitionChunk(c, batchId, target, 0, BatchChunkStatus.Confirmed);

                // Chunk 1 -> Dispatched (simulate sudden power loss before router response)
                ChunkedBatchStore.TransitionChunk(c, batchId, target, 1, BatchChunkStatus.Prepared);
                ChunkedBatchStore.TransitionChunk(c, batchId, target, 1, BatchChunkStatus.Dispatched);

                // Chunk 2 remains Pending
            }

            // Simulate process restart and reopen SQLite database
            using (SqliteConnection reopened = DatabaseStore.Open(dbPath))
            {
                // Cross-router resume must be rejected
                var wrongRouter = target with { RouterId = Guid.NewGuid() };
                Assert.Throws<InvalidOperationException>(() =>
                    ChunkedBatchStore.LoadForResume(reopened, batchId, wrongRouter));

                ChunkedBatchCoordinator resumed = ChunkedBatchStore.LoadForResume(reopened, batchId, target);
                Assert.Equal(BatchChunkStatus.Confirmed, resumed.Chunks[0].Status);
                Assert.Equal(BatchChunkStatus.Dispatched, resumed.Chunks[1].Status);
                Assert.Equal(BatchChunkStatus.Pending, resumed.Chunks[2].Status);

                Assert.Single(resumed.GetSafeResumableChunks());
                Assert.Equal(2, resumed.GetSafeResumableChunks()[0].ChunkIndex);
                Assert.Single(resumed.GetChunksRequiringReconciliation());
                Assert.Equal(1, resumed.GetChunksRequiringReconciliation()[0].ChunkIndex);

                // Service-layer blocks Dispatched -> FailedBeforeDispatch
                Assert.Throws<InvalidOperationException>(() =>
                    ChunkedBatchStore.TransitionChunk(reopened, batchId, target, 1, BatchChunkStatus.FailedBeforeDispatch));

                // Direct SQLite trigger also blocks downgrading Dispatched -> Pending or FailedBeforeDispatch
                using (SqliteCommand raw = reopened.CreateCommand())
                {
                    raw.CommandText = "UPDATE chunked_batch_chunks SET Status = 0 WHERE BatchId = $b AND ChunkIndex = 1;";
                    raw.Parameters.AddWithValue("$b", batchId);
                    Assert.Throws<SqliteException>(() => raw.ExecuteNonQuery());
                }

                // Explicit independent reconciliation succeeds and records evidence
                BatchChunkDescriptor reconciled = ChunkedBatchStore.ReconcileChunk(
                    reopened,
                    batchId,
                    target,
                    chunkIndex: 1,
                    confirmedOnRouter: true,
                    reconciliationEvidenceId: "router-audit-991",
                    notes: "Confirmed present via Hotspot print");
                Assert.Equal(BatchChunkStatus.Confirmed, reconciled.Status);
                Assert.Equal("router-audit-991", reconciled.ReconciliationEvidenceId);
            }

            // Verify SchemaV43 database passes full backup creation & snapshot validation
            BackupReceipt receipt = DatabaseBackup.Create(dbPath, backupPath);
            Assert.True(File.Exists(backupPath)); Assert.True(receipt.Bytes > 0); Assert.Equal(64, receipt.Sha256.Length);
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

    [Fact]
    public void RejectsResumeAndMutationWhenLiveBackendScopeChanges()
    {
        string directory = Directory.CreateTempSubdirectory("hm-scope-").FullName;
        try
        {
            using var c = DatabaseStore.Open(Path.Combine(directory, "test.db"));
            var (router, plan, batch) = SeedBatchScope(c);
            var target = new ChunkedBatchTarget(router, BackendKind.Hotspot, plan);
            ChunkedBatchStore.CreateRun(c, batch, target, 200);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 0, BatchChunkStatus.Prepared);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 0, BatchChunkStatus.Dispatched);
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "UPDATE backends SET Kind=2 WHERE RouterId=$router;";
                cmd.Parameters.AddWithValue("$router", router);
                Assert.Equal(1, cmd.ExecuteNonQuery());
            }
            Assert.Throws<InvalidOperationException>(() => ChunkedBatchStore.LoadForResume(c, batch, target));
            Assert.Throws<InvalidOperationException>(() => ChunkedBatchStore.TransitionChunk(c, batch, target, 1, BatchChunkStatus.Prepared));
            Assert.Throws<InvalidOperationException>(() => ChunkedBatchStore.ReconcileChunk(c, batch, target, 0, true, "test-evidence"));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void TechnicalReportCountsOnlyUncertainChunksAndNonterminalRuns()
    {
        string directory = Directory.CreateTempSubdirectory("hm-report-").FullName;
        try
        {
            using var c = DatabaseStore.Open(Path.Combine(directory, "test.db"));
            var (router, plan, batch) = SeedBatchScope(c);
            var target = new ChunkedBatchTarget(router, BackendKind.Hotspot, plan);
            ChunkedBatchStore.CreateRun(c, batch, target, 300);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 0, BatchChunkStatus.Prepared);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 0, BatchChunkStatus.Dispatched);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 0, BatchChunkStatus.Uncertain);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 1, BatchChunkStatus.FailedBeforeDispatch);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 2, BatchChunkStatus.Prepared);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 2, BatchChunkStatus.Dispatched);
            Assert.Equal(2, ReportingStore.GetTechnicalInventoryReport(c).ChunksRequiringReconciliation);
            ChunkedBatchStore.ReconcileChunk(c, batch, target, 0, false, "test-absent");
            Assert.Equal(1, ReportingStore.GetTechnicalInventoryReport(c).ChunksRequiringReconciliation);
            ChunkedBatchStore.ReconcileChunk(c, batch, target, 2, true, "test-present");
            Assert.Equal(0, ReportingStore.GetTechnicalInventoryReport(c).ChunksRequiringReconciliation);
            Assert.Equal(1, ReportingStore.GetTechnicalInventoryReport(c).ActiveChunkedBatchRuns);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 1, BatchChunkStatus.Prepared);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 1, BatchChunkStatus.Dispatched);
            ChunkedBatchStore.TransitionChunk(c, batch, target, 1, BatchChunkStatus.Confirmed);
            Assert.Equal(0, ReportingStore.GetTechnicalInventoryReport(c).ActiveChunkedBatchRuns);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static (Guid RouterId, Guid PlanId, Guid BatchId) SeedBatchScope(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<NetworkDbContext>()
            .UseSqlite(connection)
            .Options;

        using var db = new NetworkDbContext(options);
        var site = new Site { Name = "Sayun-Main" };
        var router = new Router { SiteId = site.Id, Name = "RB1100AHx4" };
        var backend = new Backend { RouterId = router.Id, Kind = BackendKind.Hotspot };
        var plan = new Plan { BackendId = backend.Id, Name = "2GB-Daily" };
        var batch = new VoucherBatch { BackendId = backend.Id, PlanId = plan.Id };

        db.Sites.Add(site);
        db.Routers.Add(router);
        db.Backends.Add(backend);
        db.Plans.Add(plan);
        db.Batches.Add(batch);
        db.SaveChanges();

        return (router.Id, plan.Id, batch.Id);
    }
}
