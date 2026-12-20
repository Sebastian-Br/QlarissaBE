using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Infrastructure.PyFinance.Options;
using Qlarissa.WebAPI.LivePrices;
using System.Collections.Concurrent;

namespace Qlarissa.WebAPI.Tests;

public sealed class LivePriceBroadcasterTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task EachPriceIsSentToItsSymbolGroupAsSingleItemPriceBatch()
    {
        var apple = CreatePrice("AAPL", 101);
        var microsoft = CreatePrice("MSFT", 202);
        var hub = new RecordingHub(expectedSendCount: 2);
        var broadcaster = CreateBroadcaster(new[] { apple, microsoft }, hub);

        await broadcaster.StartAsync(CancellationToken.None);
        await hub.ExpectedSendsReached.WaitAsync(WaitTimeout);
        await broadcaster.StopAsync(CancellationToken.None);

        var firstSendPerGroup = hub.Sends.GroupBy(send => send.Group).ToDictionary(group => group.Key, group => group.First());
        Assert.Equal(new[] { "live-price:AAPL", "live-price:MSFT" }, firstSendPerGroup.Keys.Order());
        Assert.All(firstSendPerGroup.Values, send => Assert.Equal("PriceBatch", send.Method));
        Assert.Same(apple, Assert.Single(Assert.IsType<LivePrice[]>(Assert.Single(firstSendPerGroup["live-price:AAPL"].Arguments))));
        Assert.Same(microsoft, Assert.Single(Assert.IsType<LivePrice[]>(Assert.Single(firstSendPerGroup["live-price:MSFT"].Arguments))));
    }

    [Fact]
    public async Task NoPrices_SendsNothing()
    {
        var hub = new RecordingHub(expectedSendCount: 1);
        var livePriceService = new Mock<ILivePriceService>();
        var ticks = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tickCount = 0;
        livePriceService.Setup(service => service.GetLatestPrices()).Returns(() =>
        {
            if (Interlocked.Increment(ref tickCount) == 3)
            {
                ticks.TrySetResult();
            }

            return Array.Empty<LivePrice>();
        });
        var broadcaster = CreateBroadcaster(livePriceService.Object, hub);

        await broadcaster.StartAsync(CancellationToken.None);
        await ticks.Task.WaitAsync(WaitTimeout);
        await broadcaster.StopAsync(CancellationToken.None);

        Assert.Empty(hub.Sends);
    }

    [Fact]
    public async Task FailedSend_StillAttemptsOtherSendsAndKeepsBroadcastingOnLaterTicks()
    {
        var hub = new RecordingHub(expectedSendCount: 4)
        {
            FailingGroup = "live-price:AAPL"
        };
        var broadcaster = CreateBroadcaster(new[] { CreatePrice("AAPL", 1), CreatePrice("MSFT", 2) }, hub);

        await broadcaster.StartAsync(CancellationToken.None);
        await hub.ExpectedSendsReached.WaitAsync(WaitTimeout);
        await broadcaster.StopAsync(CancellationToken.None);

        Assert.True(hub.Sends.Count(send => send.Group == "live-price:MSFT") >= 2);
    }

    [Fact]
    public async Task SendThatThrowsSynchronously_SkipsTheRemainingSendsOfThatTick()
    {
        // Pins current behavior: the send tasks are created lazily while Task.WhenAll enumerates them,
        // so a synchronous throw prevents the later sends of the same tick from starting.
        var hub = new RecordingHub(expectedSendCount: 2)
        {
            SynchronouslyThrowingGroup = "live-price:AAPL"
        };
        var broadcaster = CreateBroadcaster(new[] { CreatePrice("AAPL", 1), CreatePrice("MSFT", 2) }, hub);

        await broadcaster.StartAsync(CancellationToken.None);
        await hub.ExpectedSendsReached.WaitAsync(WaitTimeout);
        await broadcaster.StopAsync(CancellationToken.None);

        Assert.All(hub.Sends, send => Assert.Equal("live-price:AAPL", send.Group));
    }

    [Fact]
    public async Task Stop_CancelsPendingSendAndCompletes()
    {
        var hub = new RecordingHub(expectedSendCount: 1)
        {
            SendsWaitForCancellation = true
        };
        var broadcaster = CreateBroadcaster(new[] { CreatePrice("AAPL", 1) }, hub);

        await broadcaster.StartAsync(CancellationToken.None);
        await hub.ExpectedSendsReached.WaitAsync(WaitTimeout);
        await broadcaster.StopAsync(CancellationToken.None).WaitAsync(WaitTimeout);

        var executeTask = Assert.IsAssignableFrom<Task>(broadcaster.ExecuteTask);
        Assert.True(executeTask.IsCompletedSuccessfully);
        Assert.True(Assert.Single(hub.Sends).CancellationToken.IsCancellationRequested);
    }

    private static LivePrice CreatePrice(string symbol, double price) => new()
    {
        Symbol = symbol,
        Price = price,
        Timestamp = new DateTime(2025, 1, 2, 15, 30, 0, DateTimeKind.Utc)
    };

    private static LivePriceBroadcaster CreateBroadcaster(IReadOnlyList<LivePrice> prices, RecordingHub hub)
    {
        var livePriceService = new Mock<ILivePriceService>();
        livePriceService.Setup(service => service.GetLatestPrices()).Returns(prices);
        return CreateBroadcaster(livePriceService.Object, hub);
    }

    private static LivePriceBroadcaster CreateBroadcaster(ILivePriceService livePriceService, RecordingHub hub)
    {
        var options = Options.Create(new LivePriceOptions { BatchInterval = TimeSpan.FromMilliseconds(10) });
        return new LivePriceBroadcaster(livePriceService, hub.Context, options, NullLogger<LivePriceBroadcaster>.Instance);
    }

    private sealed record RecordedSend(string Group, string Method, object?[] Arguments, CancellationToken CancellationToken);

    private sealed class RecordingHub
    {
        private readonly int _expectedSendCount;
        private readonly TaskCompletionSource _expectedSendsReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<RecordedSend> _sends = new();

        public RecordingHub(int expectedSendCount)
        {
            _expectedSendCount = expectedSendCount;

            var clients = new Mock<IHubClients>();
            clients
                .Setup(hubClients => hubClients.Group(It.IsAny<string>()))
                .Returns((string group) => CreateGroupProxy(group));

            var context = new Mock<IHubContext<LivePriceHub>>();
            context.Setup(hubContext => hubContext.Clients).Returns(clients.Object);
            Context = context.Object;
        }

        public IHubContext<LivePriceHub> Context { get; }

        public string? FailingGroup { get; init; }

        public string? SynchronouslyThrowingGroup { get; init; }

        public bool SendsWaitForCancellation { get; init; }

        public Task ExpectedSendsReached => _expectedSendsReached.Task;

        public IReadOnlyList<RecordedSend> Sends => _sends.ToArray();

        private IClientProxy CreateGroupProxy(string group)
        {
            var proxy = new Mock<IClientProxy>();
            proxy
                .Setup(clientProxy => clientProxy.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                .Returns((string method, object?[] arguments, CancellationToken cancellationToken) =>
                    RecordSend(new RecordedSend(group, method, arguments, cancellationToken)));
            return proxy.Object;
        }

        private Task RecordSend(RecordedSend send)
        {
            _sends.Enqueue(send);
            if (_sends.Count >= _expectedSendCount)
            {
                _expectedSendsReached.TrySetResult();
            }

            if (send.Group == SynchronouslyThrowingGroup)
            {
                throw new InvalidOperationException("Synchronous send failure.");
            }

            if (send.Group == FailingGroup)
            {
                return Task.FromException(new InvalidOperationException("Asynchronous send failure."));
            }

            if (SendsWaitForCancellation)
            {
                return Task.Delay(Timeout.Infinite, send.CancellationToken);
            }

            return Task.CompletedTask;
        }
    }
}
