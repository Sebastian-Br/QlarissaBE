using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Application.Updates;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Application.Tests;

public class UpdateScheduleTests
{
    private static DateTime Utc(int y, int mo, int d, int h, int mi, int s = 0) => new(y, mo, d, h, mi, s, DateTimeKind.Utc);

    [Theory]
    [InlineData(10, 0, 0, 10, 5)] // before HH:05
    [InlineData(10, 4, 59, 10, 5)]
    [InlineData(10, 5, 0, 11, 5)] // exactly on a slot: the next one is strictly later
    [InlineData(10, 5, 1, 11, 5)]
    [InlineData(23, 6, 0, 0, 5)]  // day rollover (next day)
    public void NextSlot_HourlyWithFiveMinuteDelay_IsAlignedToUtc(int h, int mi, int s, int expectedH, int expectedMi)
    {
        var next = UpdateSchedule.NextSlot(Utc(2026, 3, 14, h, mi, s), TimeSpan.FromHours(1), TimeSpan.FromMinutes(5));
        Assert.Equal(expectedH, next.Hour);
        Assert.Equal(expectedMi, next.Minute);
        Assert.Equal(DateTimeKind.Utc, next.Kind);
        Assert.True(next > Utc(2026, 3, 14, h, mi, s));
    }

    [Fact]
    public void NextSlot_DayRollover_MovesToNextDay()
    {
        var next = UpdateSchedule.NextSlot(Utc(2026, 12, 31, 23, 30), TimeSpan.FromHours(1), TimeSpan.FromMinutes(5));
        Assert.Equal(Utc(2027, 1, 1, 0, 5), next);
    }

    [Fact]
    public void NextSlot_DoesNotDependOnStartTime_AndSkipsMissedSlots()
    {
        // Evaluation that started before 10:05 and ended at 12:40 continues with the 13:05 slot, not 11:05 or 12:05.
        Assert.Equal(Utc(2026, 3, 14, 13, 5), UpdateSchedule.NextSlot(Utc(2026, 3, 14, 12, 40), TimeSpan.FromHours(1), TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void NextSlot_OtherIntervalsAreCountedFromTheEpoch()
    {
        // 6h from 2000-01-01T00:00Z: 00, 06, 12, 18 (+ delay 0)
        Assert.Equal(Utc(2026, 3, 14, 18, 0), UpdateSchedule.NextSlot(Utc(2026, 3, 14, 12, 0, 1), TimeSpan.FromHours(6), TimeSpan.Zero));
    }

    [Fact]
    public void NextSlot_RejectsInvalidInput()
    {
        var now = Utc(2026, 1, 1, 0, 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => UpdateSchedule.NextSlot(now, TimeSpan.Zero, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => UpdateSchedule.NextSlot(now, TimeSpan.FromHours(1), TimeSpan.FromHours(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => UpdateSchedule.NextSlot(now, TimeSpan.FromHours(1), TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => UpdateSchedule.NextSlot(DateTime.SpecifyKind(now, DateTimeKind.Local), TimeSpan.FromHours(1), TimeSpan.Zero));
    }
}

public class AutomaticSecurityUpdateOptionsTests
{
    [Fact]
    public void Defaults_AreValid_OneHourPlusFiveMinutes()
    {
        var options = new AutomaticSecurityUpdateOptions();
        Assert.Empty(options.GetErrors());
        Assert.Equal(TimeSpan.FromHours(1), options.AlwaysOpenExchangeSecurityUpdateInterval);
        Assert.Equal(TimeSpan.FromMinutes(5), options.AlwaysOpenExchangeSecurityUpdateDelay);
    }

    [Theory]
    [InlineData("0:00:00", "0:00:00")]
    [InlineData("-1:00:00", "0:00:00")]
    [InlineData("24:00:00", "0:05:00")]
    [InlineData("1:00:00", "-0:00:01")]
    [InlineData("1:00:00", "1:00:00")]
    [InlineData("0:10:00", "0:10:00")]
    public void InvalidTiming_IsRejected(string interval, string delay)
    {
        var options = new AutomaticSecurityUpdateOptions
        {
            AlwaysOpenExchangeSecurityUpdateInterval = TimeSpan.Parse(interval),
            AlwaysOpenExchangeSecurityUpdateDelay = TimeSpan.Parse(delay)
        };
        Assert.NotEmpty(options.GetErrors());
    }

    [Fact]
    public void InvalidOtherSettings_AreRejected()
    {
        Assert.NotEmpty(new AutomaticSecurityUpdateOptions { BatchSize = 0 }.GetErrors());
        Assert.NotEmpty(new AutomaticSecurityUpdateOptions { ConnectivityProbeUrl = "not a url" }.GetErrors());
        Assert.NotEmpty(new AutomaticSecurityUpdateOptions { ConnectivityProbeUrl = "ftp://x/" }.GetErrors());
        Assert.NotEmpty(new AutomaticSecurityUpdateOptions { RetryInitialDelay = TimeSpan.Zero }.GetErrors());
    }
}

public class ExchangeClassifierTests
{
    private static ExchangeStateSummary S(MarketState? baseline, bool nonRegularInWindow, MarketState? latest)
        => new(1, "X", baseline, nonRegularInWindow, latest);

    [Fact]
    public void SingleLongstandingRegularEntry_IsAlwaysOpen()
        => Assert.Equal(ExchangeOpenness.AlwaysOpen, ExchangeClassifier.Classify(S(MarketState.Regular, false, MarketState.Regular)));

    [Fact]
    public void RecentRegularWithoutBaseline_IsProvisionallyAlwaysOpen()
        => Assert.Equal(ExchangeOpenness.ProvisionallyAlwaysOpen, ExchangeClassifier.Classify(S(null, false, MarketState.Regular)));

    [Fact]
    public void NonRegularWithinWindow_PreventsProvisionalClassification()
        => Assert.Equal(ExchangeOpenness.NotAlwaysOpen, ExchangeClassifier.Classify(S(null, true, MarketState.Regular)));

    [Fact]
    public void RegularBaselineButNonRegularInWindow_IsNotAlwaysOpen()
        => Assert.Equal(ExchangeOpenness.NotAlwaysOpen, ExchangeClassifier.Classify(S(MarketState.Regular, true, MarketState.Regular)));

    [Theory]
    [InlineData(MarketState.Closed)]
    [InlineData(MarketState.Post)]
    public void NonRegularBaseline_IsNotAlwaysOpen(MarketState state)
        => Assert.Equal(ExchangeOpenness.NotAlwaysOpen, ExchangeClassifier.Classify(S(state, false, state)));

    [Fact]
    public void FirstAndOnlyNonRegularObservation_IsNotAlwaysOpen()
        => Assert.Equal(ExchangeOpenness.NotAlwaysOpen, ExchangeClassifier.Classify(S(null, true, MarketState.Closed)));

    [Fact]
    public void NoKnownState_IsNotAlwaysOpen()
        => Assert.Equal(ExchangeOpenness.NotAlwaysOpen, ExchangeClassifier.Classify(S(null, false, null)));
}

public class NetworkConnectivityMonitorTests
{
    private sealed class ScriptedProbe(params bool[] results) : IConnectivityProbe
    {
        private int _calls;
        public int Calls => _calls;

        public Task<bool> IsReachableAsync(CancellationToken cancellationToken)
        {
            var i = Interlocked.Increment(ref _calls) - 1;
            return Task.FromResult(results[Math.Min(i, results.Length - 1)]);
        }
    }

    [Fact]
    public async Task OnlineVerdictIsCachedBriefly_AndForgottenOnReportedFailure()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var probe = new ScriptedProbe(true);
        var monitor = new NetworkConnectivityMonitor(probe, new AutomaticSecurityUpdateOptions(), time);

        Assert.True(await monitor.IsOnlineAsync(CancellationToken.None));
        Assert.True(await monitor.IsOnlineAsync(CancellationToken.None));
        Assert.Equal(1, probe.Calls);

        monitor.ReportFailure();
        Assert.True(await monitor.IsOnlineAsync(CancellationToken.None));
        Assert.Equal(2, probe.Calls);

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await monitor.IsOnlineAsync(CancellationToken.None));
        Assert.Equal(3, probe.Calls);
    }

    [Fact]
    public async Task WaitForConnectivity_BlocksWhileOfflineAndResumesWithBoundedBackoff()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var probe = new ScriptedProbe(false, false, true);
        var monitor = new NetworkConnectivityMonitor(probe, new AutomaticSecurityUpdateOptions(), time);

        var wait = monitor.WaitForConnectivityAsync(CancellationToken.None);
        await Task.Yield();
        Assert.False(wait.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(10)); // first backoff
        await Task.Delay(50);
        Assert.False(wait.IsCompleted);
        time.Advance(TimeSpan.FromSeconds(20)); // doubled
        await wait.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, probe.Calls);
    }

    [Fact]
    public async Task WaitForConnectivity_ThrowsOnlyOnCancellation()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var monitor = new NetworkConnectivityMonitor(new ScriptedProbe(false), new AutomaticSecurityUpdateOptions(), time);
        using var cts = new CancellationTokenSource();
        var wait = monitor.WaitForConnectivityAsync(cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
    }
}
