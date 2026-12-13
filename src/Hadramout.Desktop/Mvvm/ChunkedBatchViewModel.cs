using System.Collections.ObjectModel;
using Hadramout.Core;
using Hadramout.Infrastructure;
using Microsoft.Data.Sqlite;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// ViewModel for UI-09 (Chunked Batch Execution, Safe Resume, and Independent Router Reconciliation).
/// </summary>
public sealed class ChunkedBatchViewModel : ObservableObject
{
    private readonly Func<SqliteConnection> openConnection;
    private BatchProgressSnapshot? progress;
    private string statusMessage = "لم تُحمّل دفعة مجزأة بعد.";

    public ChunkedBatchViewModel(Func<SqliteConnection> openConnection)
    {
        ArgumentNullException.ThrowIfNull(openConnection);
        this.openConnection = openConnection;
    }

    public ObservableCollection<BatchChunkDescriptor> Chunks { get; } = [];

    public BatchProgressSnapshot? Progress
    {
        get => progress;
        private set => SetProperty(ref progress, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public ChunkedBatchCoordinator LoadForResume(Guid batchId, ChunkedBatchTarget expectedTarget)
    {
        using SqliteConnection connection = openConnection();
        ChunkedBatchCoordinator coordinator = ChunkedBatchStore.LoadForResume(connection, batchId, expectedTarget);
        SyncFromCoordinator(coordinator);
        StatusMessage = coordinator.GetProgress().RequiresManualReconciliation
            ? "توجد أجزاء مرسلة أو غير مؤكدة تتطلب مصالحة مستقلة من الراوتر قبل الاستئناف."
            : "الدفعة جاهزة للاستئناف الآمن.";
        return coordinator;
    }

    public BatchChunkDescriptor ReconcileChunk(
        Guid batchId,
        ChunkedBatchTarget expectedTarget,
        int chunkIndex,
        bool confirmedOnRouter,
        string evidenceId,
        string? notes = null)
    {
        using SqliteConnection connection = openConnection();
        BatchChunkDescriptor updated = ChunkedBatchStore.ReconcileChunk(
            connection, batchId, expectedTarget, chunkIndex, confirmedOnRouter, evidenceId, notes);
        ChunkedBatchCoordinator reloaded = ChunkedBatchStore.LoadForResume(connection, batchId, expectedTarget);
        SyncFromCoordinator(reloaded);
        StatusMessage = $"تمت مصالحة الجزء #{chunkIndex} بحالة {updated.Status}.";
        return updated;
    }

    private void SyncFromCoordinator(ChunkedBatchCoordinator coordinator)
    {
        Chunks.Clear();
        foreach (BatchChunkDescriptor chunk in coordinator.Chunks)
        {
            Chunks.Add(chunk);
        }

        Progress = coordinator.GetProgress();
    }
}
