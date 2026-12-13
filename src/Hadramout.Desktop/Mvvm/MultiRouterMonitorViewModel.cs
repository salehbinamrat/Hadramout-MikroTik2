using System.Collections.ObjectModel;
using Hadramout.Core;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// ViewModel for UI-02 / UI-14 bounded concurrent multi-router health monitoring.
/// </summary>
public sealed class MultiRouterMonitorViewModel : ObservableObject, IDisposable
{
    private readonly MultiRouterMonitorScheduler scheduler;
    private readonly Func<CancellationToken, Task<IReadOnlyList<RouterHealthSnapshot>>> pollAllAsync;
    private DateTimeOffset? lastUpdatedUtc;
    private string statusMessage = "المراقبة متوقفة.";

    public MultiRouterMonitorViewModel(
        Func<CancellationToken, Task<IReadOnlyList<RouterHealthSnapshot>>> pollAllAsync,
        int maxConcurrency = 4)
    {
        ArgumentNullException.ThrowIfNull(pollAllAsync);
        this.pollAllAsync = pollAllAsync;
        scheduler = new MultiRouterMonitorScheduler(maxConcurrency);
        PollCommand = new AsyncRelayCommand(PollOnceAsync, onError: HandleError, onCanceled: () => StatusMessage = "تم إلغاء دورة المراقبة.");
    }

    public int MaxConcurrency => scheduler.MaxConcurrency;

    public ObservableCollection<RouterHealthSnapshot> Snapshots { get; } = [];

    public DateTimeOffset? LastUpdatedUtc
    {
        get => lastUpdatedUtc;
        private set => SetProperty(ref lastUpdatedUtc, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        private set => SetProperty(ref statusMessage, value);
    }

    public AsyncRelayCommand PollCommand { get; }

    public async Task PollOnceAsync(CancellationToken cancellationToken = default)
    {
        StatusMessage = "جارٍ فحص حالة الراوترات...";
        IReadOnlyList<RouterHealthSnapshot> results = await pollAllAsync(cancellationToken).ConfigureAwait(true);

        Snapshots.Clear();
        foreach (RouterHealthSnapshot snapshot in results)
        {
            Snapshots.Add(snapshot);
        }

        LastUpdatedUtc = DateTimeOffset.UtcNow;
        int reachable = results.Count(r => r.Reachability == RouterReachabilityStatus.Reachable);
        StatusMessage = $"تم تحديث {results.Count} راوتر ({reachable} متاح).";
    }

    private void HandleError(Exception ex) =>
        StatusMessage = "تعذر إكمال دورة المراقبة: " + ex.Message;

    public void Dispose() => PollCommand.Dispose();
}
