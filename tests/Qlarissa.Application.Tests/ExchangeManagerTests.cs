using Moq;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Settings;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Application.Tests;

public class ExchangeManagerTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static (ExchangeManager Manager, Mock<IExchangeRepository> Repo) Create(ExchangeHistoryOptions? options = null)
    {
        var repo = new Mock<IExchangeRepository>();
        return (new ExchangeManager(repo.Object, options ?? new ExchangeHistoryOptions(), new FixedTime(Now)), repo);
    }

    [Fact]
    public async Task Record_PassesConfiguredRetentionToRepository()
    {
        var (manager, repo) = Create(new ExchangeHistoryOptions { MaxObservationsPerExchange = 77 });
        repo.Setup(r => r.RecordMarketStateAsync("NMS", MarketState.PostPost, Now, 77, default)).ReturnsAsync(RecordObservationOutcome.Recorded);

        var result = await manager.RecordMarketStateAsync("NMS", "POSTPOST", Now, default);

        Assert.True(result.IsSuccess);
        repo.VerifyAll();
    }

    [Theory]
    [InlineData(null, "REGULAR")]
    [InlineData("", "REGULAR")]
    [InlineData(" NMS", "REGULAR")]
    [InlineData("NMS", "Regular")]
    [InlineData("NMS", "1")]
    [InlineData("NMS", null)]
    public async Task Record_RejectsInvalidNamesAndStates(string? exchange, string? state)
    {
        var (manager, repo) = Create();

        Assert.True((await manager.RecordMarketStateAsync(exchange, state, Now, default)).IsFailed);
        repo.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Record_RejectsNonUtcDefaultAndFutureTimestamps_ButToleratesSmallSkew()
    {
        var (manager, repo) = Create();
        repo.Setup(r => r.RecordMarketStateAsync(It.IsAny<string>(), It.IsAny<MarketState>(), It.IsAny<DateTime>(), It.IsAny<int>(), default))
            .ReturnsAsync(RecordObservationOutcome.Recorded);

        Assert.True((await manager.RecordMarketStateAsync("NMS", "PRE", DateTime.SpecifyKind(Now, DateTimeKind.Unspecified), default)).IsFailed);
        Assert.True((await manager.RecordMarketStateAsync("NMS", "PRE", default, default)).IsFailed);
        Assert.True((await manager.RecordMarketStateAsync("NMS", "PRE", Now.AddMinutes(10), default)).IsFailed);
        Assert.True((await manager.RecordMarketStateAsync("NMS", "PRE", Now.AddMinutes(2), default)).IsSuccess);
    }

    [Theory]
    [InlineData(RecordObservationOutcome.Unchanged)]
    [InlineData(RecordObservationOutcome.Stale)]
    [InlineData(RecordObservationOutcome.UnknownExchange)]
    public async Task Record_PassesRepositoryOutcomeThroughAsSuccessfulResult(RecordObservationOutcome outcome)
    {
        var (manager, repo) = Create();
        repo.Setup(r => r.RecordMarketStateAsync("NMS", It.IsAny<MarketState>(), It.IsAny<DateTime>(), It.IsAny<int>(), default))
            .ReturnsAsync(outcome);

        var result = await manager.RecordMarketStateAsync("NMS", "PRE", Now, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(outcome, result.Value);
    }

    [Fact]
    public async Task GetRecent_UnknownExchangeFailsWithNotFound()
    {
        var (manager, repo) = Create();
        repo.Setup(r => r.GetRecentMarketStatesAsync("XXX", 10, default)).ReturnsAsync((IReadOnlyList<ExchangeMarketObservation>?)null);

        var result = await manager.GetRecentMarketStatesAsync("XXX", null, default);

        Assert.True(result.HasError<NotFoundError>());
        Assert.Equal("Exchange 'XXX' does not exist.", Assert.Single(result.Errors).Message);
    }

    [Fact]
    public async Task GetRecent_InvalidInputIsNotNotFound()
    {
        var (manager, _) = Create();

        var result = await manager.GetRecentMarketStatesAsync(" XXX", null, default);

        Assert.True(result.IsFailed);
        Assert.False(result.HasError<NotFoundError>());
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(1, 1)]
    [InlineData(100, 100)]
    public async Task GetRecent_DefaultsAndBoundsCount(int? requested, int expected)
    {
        var (manager, repo) = Create();
        repo.Setup(r => r.GetRecentMarketStatesAsync("NMS", expected, default)).ReturnsAsync(new List<ExchangeMarketObservation>());

        Assert.True((await manager.GetRecentMarketStatesAsync("NMS", requested, default)).IsSuccess);
        repo.VerifyAll();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(-5)]
    public async Task GetRecent_RejectsOutOfRangeCount(int requested)
    {
        var (manager, repo) = Create();

        Assert.True((await manager.GetRecentMarketStatesAsync("NMS", requested, default)).IsFailed);
        repo.VerifyNoOtherCalls();
    }
}
