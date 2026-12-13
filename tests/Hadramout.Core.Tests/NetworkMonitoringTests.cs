using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class NetworkMonitoringTests
{
    [Fact]
    public async Task EnforcesBoundedConcurrencyAcrossRouterProbes()
    {
        var scheduler = new MultiRouterMonitorScheduler(maxConcurrency: 2);
        int active = 0;
        int peak = 0;
        Guid siteId = Guid.NewGuid();
        Guid[] routers = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

        IReadOnlyList<RouterHealthSnapshot> snapshots = await scheduler.PollAsync(
            routers,
            async (routerId, token) =>
            {
                int current = Interlocked.Increment(ref active);
                int observed;
                do
                {
                    observed = Volatile.Read(ref peak);
                    if (current <= observed) break;
                }
                while (Interlocked.CompareExchange(ref peak, current, observed) != observed);

                await Task.Delay(15, token);
                Interlocked.Decrement(ref active);

                return new RouterHealthSnapshot(
                    siteId,
                    routerId,
                    "R-" + routerId.ToString("N")[..4],
                    RouterReachabilityStatus.Reachable,
                    LatencyMs: 12,
                    CpuPercent: 18,
                    MemoryUsedPercent: 34,
                    ActiveSessions: 42,
                    RxBitsPerSecond: 12_000_000,
                    TxBitsPerSecond: 3_000_000,
                    DateTimeOffset.UtcNow);
            });

        Assert.Equal(routers.Length, snapshots.Count);
        Assert.InRange(peak, 1, 2);
    }

    [Fact]
    public async Task RejectsOverlappingCyclesAndReleasesGateAfterCancellation()
    {
        var scheduler = new MultiRouterMonitorScheduler(maxConcurrency: 1);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        Guid router = Guid.NewGuid();
        Task<IReadOnlyList<RouterHealthSnapshot>> running = scheduler.PollAsync(new[] { router },
            async (id, token) =>
            {
                entered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return CreateSnapshot(id);
            }, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.PollAsync(new[] { router },
                (id, _) => Task.FromResult(CreateSnapshot(id))));
        }
        finally
        {
            cancellation.Cancel();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        var result = await scheduler.PollAsync(new[] { router }, (id, _) => Task.FromResult(CreateSnapshot(id)));
        Assert.Equal(router, Assert.Single(result).RouterId);
    }

    [Fact]
    public async Task ReleasesGateAfterProbeFailureAndPreservesTargetOrder()
    {
        var scheduler = new MultiRouterMonitorScheduler(maxConcurrency: 2);
        Guid[] routers = [Guid.NewGuid(), Guid.NewGuid()];
        await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.PollAsync(routers,
            (_, _) => Task.FromException<RouterHealthSnapshot>(new InvalidOperationException("synthetic failure"))));
        var result = await scheduler.PollAsync(routers, (id, _) => Task.FromResult(CreateSnapshot(id)));
        Assert.Equal(routers, result.Select(snapshot => snapshot.RouterId).ToArray());
    }

    private static RouterHealthSnapshot CreateSnapshot(Guid router) => new(
        Guid.Empty, router, "synthetic", RouterReachabilityStatus.Unknown,
        null, null, null, null, null, null, DateTimeOffset.UtcNow);

    [Fact]
    public void TopologyGraphRejectsUnverifiedLinksAndSelfLoops()
    {
        var graph = new NetworkTopologyGraph();
        Guid n1 = Guid.NewGuid();
        Guid n2 = Guid.NewGuid();
        graph.UpsertNode(new TopologyNode(n1, "Core-RB1100", "Router", "192.168.220.1", RouterReachabilityStatus.Reachable, DateTimeOffset.UtcNow));
        graph.UpsertNode(new TopologyNode(n2, "Sector-1", "AP", "192.168.220.10", RouterReachabilityStatus.Reachable, DateTimeOffset.UtcNow));

        Assert.Throws<InvalidOperationException>(() =>
            graph.AddVerifiedLink(new TopologyLink(n1, n2, "ether3", IsVerified: false)));
        Assert.Throws<InvalidOperationException>(() =>
            graph.AddVerifiedLink(new TopologyLink(n1, n1, "ether3", IsVerified: true)));

        graph.AddVerifiedLink(new TopologyLink(n1, n2, "ether3", IsVerified: true));
        Assert.Single(graph.Links);
        Assert.Throws<NotSupportedException>(() => ((IList<TopologyLink>)graph.Links).Clear());
        Assert.Single(graph.Links);
    }
}
