using FluentResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Application.Tests;

/// <summary>A DI scope factory resolving the mocked services; every scope resolves the same mocks.</summary>
internal sealed class FakeScopeFactory : IUpdateScopeFactory, IUpdateScope
{
    public Mock<ISecurityManager> Manager { get; } = new(); public ISecurityManager? ManagerOverride { get; set; }
    public Mock<ISecurityRepository> Securities { get; } = new();
    public Mock<IExchangeRepository> Exchanges { get; } = new();
    public Mock<IExchangeTransitionOutboxRepository> Outbox { get; } = new();

    public IUpdateScope CreateScope() => this;
    ISecurityManager IUpdateScope.Manager => ManagerOverride ?? Manager.Object;
    ISecurityRepository IUpdateScope.Securities => Securities.Object;
    IExchangeRepository IUpdateScope.Exchanges => Exchanges.Object;
    IExchangeTransitionOutboxRepository IUpdateScope.Outbox => Outbox.Object;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
public class AutomaticUpdateOrchestrationTests
{
    private static readonly AutomaticSecurityUpdateOptions Options = new() { BatchSize = 2 };

    /// <summary>How long a test waits before asserting that something did not happen.</summary>
    private static readonly TimeSpan TimeToShowThatNothingElseHappens = TimeSpan.FromMilliseconds(100);

    /// <summary>Polls every 10 ms until the condition holds, failing after 3 seconds.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    /// <summary>
    /// Lets the code under test run for 10 ms, then moves the fake clock 30 seconds forward (past any retry backoff),
    /// until the task completes or <paramref name="maxSteps"/> steps were taken. The caller awaits the task afterwards.
    /// </summary>
    private static async Task AdvanceTimeUntilCompletedAsync(Task task, FakeTimeProvider time, int maxSteps)
    {
        for (var i = 0; i < maxSteps && !task.IsCompleted; i++)
        {
            await Task.Delay(10);
            time.Advance(TimeSpan.FromSeconds(30));
        }
    }

    private static (FakeScopeFactory scopes, Mock<INetworkConnectivityMonitor> net, AutomaticSecurityUpdateRunner runner, FakeTimeProvider time) Create()
    {
        var scopes = new FakeScopeFactory();
        var net = new Mock<INetworkConnectivityMonitor>();
        net.Setup(n => n.WaitForConnectivityAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 14, 10, 0, 0, TimeSpan.Zero));
        var runner = new AutomaticSecurityUpdateRunner(scopes, net.Object, Options, NullLogger<AutomaticSecurityUpdateRunner>.Instance, time);
        return (scopes, net, runner, time);
    }

    private static void SetupIds(FakeScopeFactory scopes, int exchangeId, params int[] all)
        => scopes.Securities
            .Setup(r => r.GetSecurityIdsOfExchangeAsync(exchangeId, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int _, int after, int take, CancellationToken _) => all.Where(i => i > after).Take(take).ToList());

    [Fact]
    public async Task Runner_MapsResultsToOutcomes()
    {
        var (scopes, _, runner, _) = Create();
        scopes.Manager.SetupSequence(m => m.UpdateSecurityAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Ok())
            .ReturnsAsync(Result.Fail(new NoNewHistoryError("none")))
            .ReturnsAsync(Result.Fail("bad"))
            .ThrowsAsync(new InvalidOperationException("boom"));

        Assert.Equal(SecurityUpdateOutcome.Updated, await runner.UpdateAsync(1, null, default));
        Assert.Equal(SecurityUpdateOutcome.NoNewHistory, await runner.UpdateAsync(1, null, default));
        Assert.Equal(SecurityUpdateOutcome.Failed, await runner.UpdateAsync(1, null, default));
        Assert.Equal(SecurityUpdateOutcome.Failed, await runner.UpdateAsync(1, null, default));
    }

    [Fact]
    public async Task Runner_RetriesNetworkFailuresWithBackoffUntilSuccess()
    {
        var (scopes, net, runner, time) = Create();
        scopes.Manager.SetupSequence(m => m.UpdateSecurityAsync(1, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Fail(new NetworkUnavailableError("down")))
            .ReturnsAsync(Result.Fail(new NetworkUnavailableError("down")))
            .ReturnsAsync(Result.Ok());

        var task = runner.UpdateAsync(1, null, default);
        await AdvanceTimeUntilCompletedAsync(task, time, maxSteps: 20);

        Assert.Equal(SecurityUpdateOutcome.Updated, await task.WaitAsync(TimeSpan.FromSeconds(5)));
        scopes.Manager.Verify(m => m.UpdateSecurityAsync(1, null, It.IsAny<CancellationToken>()), Times.Exactly(3));
        net.Verify(n => n.ReportFailure(), Times.Exactly(2));
    }

    [Fact]
    public async Task Runner_UpdatesOfDistinctSecuritiesAreIndependent()
    {
        var (scopes, _, runner, _) = Create();
        var running = 0;
        var maxRunning = 0;
        scopes.Manager.Setup(m => m.UpdateSecurityAsync(It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                var now = Interlocked.Increment(ref running);
                int seen;
                while ((seen = maxRunning) < now && Interlocked.CompareExchange(ref maxRunning, now, seen) != seen) { }
                await Task.Delay(50);
                Interlocked.Decrement(ref running);
                return Result.Ok();
            });

        await Task.WhenAll(Enumerable.Range(1, 5).Select(i => runner.UpdateAsync(i, null, default)));
        Assert.True(maxRunning > 1, "distinct securities must not be serialized by a global gate");
    }

    [Fact]
    public async Task SameSecurity_ManualAndAutomaticUpdatesAreSerializedWhileOthersProceed()
    {
        var (scopes, net, runner, _) = Create();
        net.Setup(n => n.IsOnlineAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var inside = new Dictionary<int, int>();
        var maxInside = new Dictionary<int, int>();
        var entered1 = new TaskCompletionSource();
        var release1 = new TaskCompletionSource();
        var repo = new Mock<ISecurityRepository>();
        repo.Setup(r => r.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(It.IsAny<int>()))
            .Returns(async (int id) =>
            {
                lock (inside) { inside[id] = inside.GetValueOrDefault(id) + 1; maxInside[id] = Math.Max(maxInside.GetValueOrDefault(id), inside[id]); }
                if (id == 1) { entered1.TrySetResult(); await release1.Task; }
                lock (inside) inside[id]--;
                return new ISecurityRepository.SecuritySymbolAndLastDataPointDate("S" + id, new DateOnly(2026, 1, 1));
            });
        var client = new Mock<Qlarissa.Application.Interfaces.ExternalAPI.IMarketDataClient>();
        client.Setup(c => c.GetSecurityWithHistoryFromDateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string s, DateOnly _, CancellationToken _) => new Stock { Symbol = s, PriceHistory = [] });
        var manager = SecurityManagerTests.CreateManager(repo.Object, client.Object, net.Object, new SecurityUpdateLock());
        scopes.ManagerOverride = manager;

        var manual = manager.UpdateSecurityAsync(1, null, default); // e.g. the manual POST, holding the lock for security 1
        await entered1.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var automatic1 = runner.UpdateAsync(1, new OutboxProgress(5), default); // outbox path, same security
        var automatic2 = runner.UpdateAsync(2, null, default); // another security

        Assert.Equal(SecurityUpdateOutcome.NoNewHistory, await automatic2.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.Delay(TimeToShowThatNothingElseHappens);
        Assert.False(automatic1.IsCompleted);
        lock (inside) Assert.Equal(1, inside[1]);

        release1.SetResult();
        await manual.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(SecurityUpdateOutcome.NoNewHistory, await automatic1.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, maxInside[1]);
    }
    [Fact]
    public async Task Outbox_ProcessesInBatches_ResumesFromCursor_AndCompletesRecord()
    {
        var (scopes, _, runner, _) = Create();
        var processor = new ExchangeTransitionOutboxProcessor(scopes, runner, Options, NullLogger<ExchangeTransitionOutboxProcessor>.Instance);
        SetupIds(scopes, 7, 10, 11, 12, 13, 14);
        scopes.Outbox.SetupSequence(o => o.GetOldestPendingAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingExchangeTransition(5, 7, "NMS", 11)) // 10 and 11 were done before a restart
            .ReturnsAsync((PendingExchangeTransition?)null);
        var updated = new List<int>();
        scopes.Manager.Setup(m => m.UpdateSecurityAsync(It.IsAny<int>(), It.IsAny<OutboxProgress?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, OutboxProgress? p, CancellationToken _) =>
            {
                Assert.Equal(5, p!.OutboxId);
                updated.Add(id);
                return id == 13 ? Result.Fail(new NoNewHistoryError("none")) : Result.Ok();
            });

        var completed = await processor.ProcessPendingAsync(default);

        Assert.Equal(1, completed);
        Assert.Equal([12, 13, 14], updated);
        // Only the intentional no-op advances the cursor separately; a successful update persists it in its own transaction.
        scopes.Outbox.Verify(o => o.AdvanceAsync(5, 12, It.IsAny<CancellationToken>()), Times.Never);
        scopes.Outbox.Verify(o => o.AdvanceAsync(5, 13, It.IsAny<CancellationToken>()), Times.Once);
        scopes.Outbox.Verify(o => o.AdvanceAsync(5, 14, It.IsAny<CancellationToken>()), Times.Never);
        scopes.Outbox.Verify(o => o.CompleteAsync(5, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Outbox_FailedUpdate_KeepsTheRecordPendingAndRetriesTheSameSecurityBeforeAnyLaterOne()
    {
        var (scopes, _, runner, time) = Create();
        var processor = new ExchangeTransitionOutboxProcessor(scopes, runner, Options, NullLogger<ExchangeTransitionOutboxProcessor>.Instance, time);
        SetupIds(scopes, 7, 10, 11, 12);
        scopes.Outbox.SetupSequence(o => o.GetOldestPendingAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingExchangeTransition(5, 7, "NMS", 0))
            .ReturnsAsync((PendingExchangeTransition?)null);
        var calls = new List<int>();
        var failuresOf11 = 2; // a DB error, then a failed result, then recovery
        scopes.Manager.Setup(m => m.UpdateSecurityAsync(It.IsAny<int>(), It.IsAny<OutboxProgress?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, OutboxProgress? _, CancellationToken _) =>
            {
                calls.Add(id);
                if (id == 11 && failuresOf11-- > 0)
                {
                    if (failuresOf11 == 1)
                        throw new InvalidOperationException("db down");
                    return Result.Fail("write failed");
                }
                return Result.Ok();
            });

        var task = processor.ProcessPendingAsync(default);
        // While the failure persists, the record is neither advanced past nor completed.
        await WaitUntilAsync(() => calls.Count(c => c == 11) >= 1);
        scopes.Outbox.Verify(o => o.CompleteAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.DoesNotContain(12, calls);
        await AdvanceTimeUntilCompletedAsync(task, time, maxSteps: 100);

        Assert.Equal(1, await task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal([10, 11, 11, 11, 12], calls);
        scopes.Outbox.Verify(o => o.AdvanceAsync(It.IsAny<long>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        scopes.Outbox.Verify(o => o.CompleteAsync(5, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Outbox_ShutdownDuringFailureBackoff_LeavesRecordPending_AndRestartResumesAtTheFailedSecurity()
    {
        var (scopes, _, runner, time) = Create();
        var processor = new ExchangeTransitionOutboxProcessor(scopes, runner, Options, NullLogger<ExchangeTransitionOutboxProcessor>.Instance, time);
        SetupIds(scopes, 7, 10, 11, 12);
        var cursor = 10; // 10 committed together with its update before the failure
        scopes.Outbox.Setup(o => o.GetOldestPendingAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new PendingExchangeTransition(5, 7, "NMS", cursor));
        var calls = new List<int>();
        var fail11 = true;
        scopes.Manager.Setup(m => m.UpdateSecurityAsync(It.IsAny<int>(), It.IsAny<OutboxProgress?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, OutboxProgress? _, CancellationToken _) =>
            {
                calls.Add(id);
                return id == 11 && fail11 ? Result.Fail("write failed") : Result.Ok();
            });

        using var cts = new CancellationTokenSource();
        var first = processor.ProcessPendingAsync(cts.Token);
        await WaitUntilAsync(() => calls.Contains(11));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        scopes.Outbox.Verify(o => o.CompleteAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.DoesNotContain(12, calls);

        // "Restart": a new processor reads the unchanged durable cursor and resumes at the failed security, not after it.
        fail11 = false;
        scopes.Outbox.SetupSequence(o => o.GetOldestPendingAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingExchangeTransition(5, 7, "NMS", cursor))
            .ReturnsAsync((PendingExchangeTransition?)null);
        calls.Clear();
        var restarted = new ExchangeTransitionOutboxProcessor(scopes, runner, Options, NullLogger<ExchangeTransitionOutboxProcessor>.Instance, time);

        Assert.Equal(1, await restarted.ProcessPendingAsync(default));
        Assert.Equal([11, 12], calls);
        scopes.Outbox.Verify(o => o.CompleteAsync(5, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConnectivityMonitor_LogsUnexpectedProbeExceptionsAndTreatsThemAsOffline()
    {
        var probe = new Mock<IConnectivityProbe>();
        probe.Setup(p => p.IsReachableAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("bug"));
        var logger = new Mock<Microsoft.Extensions.Logging.ILogger<NetworkConnectivityMonitor>>();
        logger.Setup(l => l.IsEnabled(It.IsAny<Microsoft.Extensions.Logging.LogLevel>())).Returns(true);
        var monitor = new NetworkConnectivityMonitor(probe.Object, Options, null, logger.Object);

        Assert.False(await monitor.IsOnlineAsync(default));

        logger.Verify(l => l.Log(Microsoft.Extensions.Logging.LogLevel.Error, It.IsAny<Microsoft.Extensions.Logging.EventId>(), It.IsAny<It.IsAnyType>(),
            It.Is<Exception>(e => e is InvalidOperationException), It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }
    [Fact]
    public async Task Outbox_CancellationLeavesRecordPending()
    {
        var (scopes, _, runner, _) = Create();
        var processor = new ExchangeTransitionOutboxProcessor(scopes, runner, Options, NullLogger<ExchangeTransitionOutboxProcessor>.Instance);
        SetupIds(scopes, 7, 10, 11);
        scopes.Outbox.Setup(o => o.GetOldestPendingAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingExchangeTransition(5, 7, "NMS", 0));
        using var cts = new CancellationTokenSource();
        scopes.Manager.Setup(m => m.UpdateSecurityAsync(It.IsAny<int>(), It.IsAny<OutboxProgress?>(), It.IsAny<CancellationToken>()))
            .Returns(() => { cts.Cancel(); throw new OperationCanceledException(cts.Token); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.ProcessPendingAsync(cts.Token));
        scopes.Outbox.Verify(o => o.CompleteAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Updater_UpdatesOnlyQualifyingExchanges_WithoutOutboxProgress()
    {
        var (scopes, net, runner, time) = Create();
        var updater = new AlwaysOpenExchangeUpdater(scopes, runner, net.Object, Options, NullLogger<AlwaysOpenExchangeUpdater>.Instance, time);
        DateTime? cutoff = null;
        scopes.Exchanges.Setup(e => e.GetStateSummariesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback((DateTime c, CancellationToken _) => cutoff = c)
            .ReturnsAsync(new List<ExchangeStateSummary>
            {
                new(1, "CLOSEDX", MarketState.Closed, false, MarketState.Closed),
                new(2, "CRYPTO", MarketState.Regular, false, MarketState.Regular),
                new(3, "NEW", null, false, MarketState.Regular),
                new(4, "FLAP", MarketState.Regular, true, MarketState.Regular),
            });
        SetupIds(scopes, 2, 20, 21, 22);
        SetupIds(scopes, 3, 30);
        scopes.Manager.Setup(m => m.UpdateSecurityAsync(It.IsAny<int>(), null, It.IsAny<CancellationToken>())).ReturnsAsync(Result.Ok());

        await updater.EvaluateAsync(default);

        foreach (var id in new[] { 20, 21, 22, 30 })
            scopes.Manager.Verify(m => m.UpdateSecurityAsync(id, null, It.IsAny<CancellationToken>()), Times.Once);
        scopes.Manager.Verify(m => m.UpdateSecurityAsync(It.IsAny<int>(), It.IsAny<OutboxProgress?>(), It.IsAny<CancellationToken>()), Times.Exactly(4));
        Assert.Equal(time.GetUtcNow().UtcDateTime - TimeSpan.FromDays(5), cutoff);
    }

    [Fact]
    public async Task Updater_UpdatesExchangesInIdOrder_AndTheirSecuritiesSequentiallyInBatches()
    {
        var (scopes, net, runner, time) = Create();
        var updater = new AlwaysOpenExchangeUpdater(scopes, runner, net.Object, Options, NullLogger<AlwaysOpenExchangeUpdater>.Instance, time);
        scopes.Exchanges.Setup(e => e.GetStateSummariesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ExchangeStateSummary>
            {
                new(3, "LATER", MarketState.Regular, false, MarketState.Regular),
                new(1, "CLOSEDX", MarketState.Closed, false, MarketState.Closed),
                new(2, "EARLIER", MarketState.Regular, false, MarketState.Regular),
            });
        SetupIds(scopes, 2, 20, 21, 22);
        SetupIds(scopes, 3, 5, 30);
        var updated = new List<int>();
        scopes.Manager.Setup(m => m.UpdateSecurityAsync(It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((int securityId, OutboxProgress? _, CancellationToken _) =>
            {
                updated.Add(securityId);
                return securityId == 21 ? Result.Fail("write failed") : Result.Ok();
            });

        await updater.EvaluateAsync(default);

        // A failed security is not retried by the interval fallback; the next slot covers it.
        Assert.Equal([20, 21, 22, 5, 30], updated);
        scopes.Securities.Verify(r => r.GetSecurityIdsOfExchangeAsync(2, 0, 2, It.IsAny<CancellationToken>()), Times.Once);
        scopes.Securities.Verify(r => r.GetSecurityIdsOfExchangeAsync(2, 21, 2, It.IsAny<CancellationToken>()), Times.Once);
        scopes.Securities.Verify(r => r.GetSecurityIdsOfExchangeAsync(2, 22, 2, It.IsAny<CancellationToken>()), Times.Once);
        scopes.Securities.Verify(r => r.GetSecurityIdsOfExchangeAsync(1, It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Scheduler_RunsImmediately_ThenAtNextUtcSlot_SkippingMissedSlots_AndSurvivesFailures()
    {
        var (scopes, net, runner, time) = Create(); // 10:00:00 UTC
        var evaluations = new List<DateTimeOffset>();
        var failFirst = true;
        scopes.Exchanges.Setup(e => e.GetStateSummariesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                evaluations.Add(time.GetUtcNow());
                if (failFirst) { failFirst = false; throw new InvalidOperationException("db down"); }
                return new List<ExchangeStateSummary>();
            });
        var updater = new AlwaysOpenExchangeUpdater(scopes, runner, net.Object, Options, NullLogger<AlwaysOpenExchangeUpdater>.Instance, time);
        using var cts = new CancellationTokenSource();

        var run = updater.RunAsync(cts.Token);
        await WaitUntilAsync(() => evaluations.Count == 1);
        Assert.Equal(time.GetUtcNow(), evaluations[0]); // immediate, despite the failure the loop continues

        time.Advance(TimeSpan.FromMinutes(5)); // 10:05 slot
        await WaitUntilAsync(() => evaluations.Count == 2);

        // Jump past two slots at once (11:05 and 12:05 are missed): only one evaluation happens.
        time.Advance(TimeSpan.FromHours(2));
        await WaitUntilAsync(() => evaluations.Count == 3);
        await Task.Delay(TimeToShowThatNothingElseHappens);
        Assert.Equal(3, evaluations.Count);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }
}
