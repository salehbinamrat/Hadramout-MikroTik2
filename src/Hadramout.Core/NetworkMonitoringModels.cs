namespace Hadramout.Core;

public enum RouterReachabilityStatus
{
    Unknown = 0,
    Reachable = 1,
    Degraded = 2,
    Unreachable = 3
}

public sealed record RouterHealthSnapshot(
    Guid SiteId,
    Guid RouterId,
    string RouterName,
    RouterReachabilityStatus Reachability,
    int? LatencyMs,
    int? CpuPercent,
    int? MemoryUsedPercent,
    int? ActiveSessions,
    long? RxBitsPerSecond,
    long? TxBitsPerSecond,
    DateTimeOffset ObservedUtc,
    string? FailureReason = null);

public sealed record TopologyNode(
    Guid NodeId,
    string Label,
    string NodeKind,
    string? Address,
    RouterReachabilityStatus Status,
    DateTimeOffset LastSeenUtc);

public sealed record TopologyLink(
    Guid SourceNodeId,
    Guid TargetNodeId,
    string InterfaceName,
    bool IsVerified);

/// <summary>
/// Stores only verified network nodes and links discovered within authorized scopes.
/// Never invents unconfirmed links.
/// </summary>
public sealed class NetworkTopologyGraph
{
    private readonly Dictionary<Guid, TopologyNode> nodes = [];
    private readonly List<TopologyLink> links = [];

    public IReadOnlyCollection<TopologyNode> Nodes => nodes.Values;
    public IReadOnlyList<TopologyLink> Links => links.AsReadOnly();

    public void UpsertNode(TopologyNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.NodeId == Guid.Empty)
        {
            throw new ArgumentException("Node ID must not be empty.", nameof(node));
        }

        nodes[node.NodeId] = node;
    }

    public void AddVerifiedLink(TopologyLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        if (!link.IsVerified)
        {
            throw new InvalidOperationException("Unverified topology links are prohibited.");
        }

        if (!nodes.ContainsKey(link.SourceNodeId) || !nodes.ContainsKey(link.TargetNodeId))
        {
            throw new InvalidOperationException("Both endpoints must exist in the topology graph.");
        }

        if (link.SourceNodeId == link.TargetNodeId)
        {
            throw new InvalidOperationException("Self-loop topology links are not allowed.");
        }

        bool duplicate = links.Any(l =>
            l.SourceNodeId == link.SourceNodeId &&
            l.TargetNodeId == link.TargetNodeId &&
            string.Equals(l.InterfaceName, link.InterfaceName, StringComparison.OrdinalIgnoreCase));

        if (!duplicate)
        {
            links.Add(link);
        }
    }
}

/// <summary>
/// Executes bounded-concurrency health probes across multiple routers without overwhelming network or UI threads.
/// </summary>
public sealed class MultiRouterMonitorScheduler
{
    private int polling;

    public int MaxConcurrency { get; }

    public MultiRouterMonitorScheduler(int maxConcurrency = 4)
    {
        if (maxConcurrency is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "Max concurrency must be between 1 and 16.");
        }

        MaxConcurrency = maxConcurrency;
    }

    public async Task<IReadOnlyList<RouterHealthSnapshot>> PollAsync<TTarget>(
        IEnumerable<TTarget> targets,
        Func<TTarget, CancellationToken, Task<RouterHealthSnapshot>> probeAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(probeAsync);

        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref polling, 1, 0) != 0)
        {
            throw new InvalidOperationException("A monitoring cycle is already running.");
        }

        try
        {
            List<TTarget> list = [.. targets];
            var results = new RouterHealthSnapshot[list.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, list.Count), new ParallelOptions
            {
                MaxDegreeOfParallelism = MaxConcurrency,
                CancellationToken = cancellationToken
            }, async (idx, token) =>
            {
                results[idx] = await probeAsync(list[idx], token).ConfigureAwait(false);
            }).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return results;
        }
        finally
        {
            Volatile.Write(ref polling, 0);
        }
    }
}
