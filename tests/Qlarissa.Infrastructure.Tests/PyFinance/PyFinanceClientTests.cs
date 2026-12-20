using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Qlarissa.Infrastructure.PyFinance;
using Qlarissa.Infrastructure.PyFinance.Options;

namespace Qlarissa.Infrastructure.Tests.PyFinance;

public class PyFinanceClientTests
{
    [Theory]
    [InlineData("High")]
    [InlineData("Low")]
    [InlineData("Open")]
    [InlineData("Close")]
    [InlineData("Dividends")]
    public async Task GetSecurityWithHistory_DiscardsNaNInAnyHistoryField(string field)
    {
        var invalid = Price("2025-01-02").Replace($"\"{field}\": 1", $"\"{field}\": \"NaN\"");
        var logger = new RecordingLogger();
        var client = CreateClient(Response("POST", Price("2025-01-01"), invalid, Price("2025-01-03")), logger);

        var security = await FetchAsync(client);

        Assert.NotNull(security);
        Assert.Equal(new[] { new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3) }, security.PriceHistory.Select(p => p.Date));
        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(security);
        Assert.Equal(2, stock.DividendPayouts.Count);
        Assert.Equal(3, stock.Splits.Count()); // the discarded row's split event is kept
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains("TEST", warning);
        Assert.Contains("2025", warning);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetSecurityWithHistory_OpenMarketRemovesOnlyOriginalLastEntry(bool lastIsInvalid)
    {
        var last = Price("2025-01-03");
        if (lastIsInvalid)
        {
            last = last.Replace("\"Close\": 1", "\"Close\": \"NaN\"");
        }
        var logger = new RecordingLogger();
        var client = CreateClient(Response("REGULAR", Price("2025-01-01"), Price("2025-01-02"), last), logger);

        var security = await FetchAsync(client);

        Assert.NotNull(security);
        Assert.Equal(new[] { new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 2) }, security.PriceHistory.Select(p => p.Date));
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task GetSecurityWithHistory_OpenMarketStillWarnsForInvalidFinishedEntry()
    {
        var invalid = Price("2025-01-02").Replace("\"Close\": 1", "\"Close\": \"NaN\"");
        var unfinished = Price("2025-01-03").Replace("\"Close\": 1", "\"Close\": \"NaN\"");
        var logger = new RecordingLogger();
        var client = CreateClient(Response("REGULAR", Price("2025-01-01"), invalid, unfinished), logger);

        var security = await FetchAsync(client);

        Assert.NotNull(security);
        Assert.Equal(new DateOnly(2025, 1, 1), Assert.Single(security.PriceHistory).Date);
        Assert.Single(logger.Warnings);
    }

    [Theory]
    [InlineData("-2")]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    public async Task GetSecurityWithHistory_InvalidSplitValuesAreNotDiscardedAndFailDomainValidation(string splitValue)
    {
        var invalid = Price("2025-01-02").Replace("\"Stock Splits\": 1", $"\"Stock Splits\": {splitValue}");
        var client = CreateClient(Response("POST", Price("2025-01-01"), invalid), new RecordingLogger());

        var security = await FetchAsync(client);

        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(security);
        Assert.Equal(2, stock.Splits.Count());
        Assert.Contains(Qlarissa.Domain.Securities.SecurityHistoryValidator.GetErrors(stock), e => e.Contains("split ratio on 2025-01-02"));
    }

    [Theory]
    [InlineData("High")]
    [InlineData("Dividends")]
    public async Task GetSecurityWithHistory_SplitOnRowWithNonFinitePriceOrPayoutIsKeptWithoutThatRowsPrice(string field)
    {
        var row = Price("2025-01-02").Replace($"\"{field}\": 1", $"\"{field}\": \"NaN\"").Replace("\"Stock Splits\": 1", "\"Stock Splits\": 4");
        var client = CreateClient(Response("POST", Price("2025-01-01"), row, Price("2025-01-03")), new RecordingLogger());

        var security = await FetchAsync(client);

        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(security);
        Assert.Equal(new[] { new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3) }, stock.PriceHistory.Select(p => p.Date));
        Assert.Contains(stock.Splits, s => s.Date == new DateOnly(2025, 1, 2) && s.SplitRatio == 4);
    }

    [Fact]
    public async Task GetSecurityWithHistory_InvalidSplitOnRowWithNonFinitePrice_ReachesValidation()
    {
        var row = Price("2025-01-02").Replace("\"High\": 1", "\"High\": \"NaN\"").Replace("\"Stock Splits\": 1", "\"Stock Splits\": -3");
        var client = CreateClient(Response("POST", Price("2025-01-01"), row), new RecordingLogger());

        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(await FetchAsync(client));

        Assert.Contains(Qlarissa.Domain.Securities.SecurityHistoryValidator.GetErrors(stock), e => e.Contains("split ratio on 2025-01-02"));
    }
    [Fact]
    public async Task GetSecurityWithHistory_ZeroSplitIsNoEvent_AndDuplicateDatesFromDroppedRowAreNotMerged()
    {
        string Row(string date, double splits) =>
            $$"""{ "Date": "{{date}}", "High": 1, "Low": 1, "Open": 1, "Close": 1, "Dividends": 0, "Stock Splits": {{splits.ToString(System.Globalization.CultureInfo.InvariantCulture)}} }""";
        var client = CreateClient(Response("REGULAR", Row("2025-01-01", 0), Row("2025-01-02", 2), Row("2025-01-02", 3)), new RecordingLogger());

        var security = await FetchAsync(client);

        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(security);
        Assert.Equal([2.0, 3.0], stock.Splits.Select(s => s.SplitRatio));
        Assert.Contains(Qlarissa.Domain.Securities.SecurityHistoryValidator.GetErrors(stock), e => e.Contains("more than one split entry for 2025-01-02"));
    }
    [Fact]
    public async Task GetSecurityWithHistory_OpenMarketKeepsSplitOfUnfinishedRowButNotItsPriceOrPayout()
    {
        string Row(string date, double dividends, double splits) =>
            $$"""{ "Date": "{{date}}", "High": 1, "Low": 1, "Open": 1, "Close": 1, "Dividends": {{dividends.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "Stock Splits": {{splits.ToString(System.Globalization.CultureInfo.InvariantCulture)}} }""";
        var client = CreateClient(Response("REGULAR", Row("2025-01-01", 0, 0), Row("2025-01-02", 0.5, 2)), new RecordingLogger());

        var security = await FetchAsync(client);

        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(security);
        Assert.Equal(new DateOnly(2025, 1, 1), Assert.Single(stock.PriceHistory).Date);
        Assert.Empty(stock.DividendPayouts);
        var split = Assert.Single(stock.Splits);
        Assert.Equal((new DateOnly(2025, 1, 2), 2.0), (split.Date, split.SplitRatio));
    }

    [Theory]
    [InlineData("PREPRE")]
    [InlineData("PRE")]
    [InlineData("POST")]
    [InlineData("POSTPOST")]
    [InlineData("CLOSED")]
    [InlineData("")]
    [InlineData("regular")]
    public async Task GetSecurityWithHistory_OnlyExactRegularMarksTheLastRowAsUnfinished(string marketState)
    {
        string Row(string date, double splits) =>
            $$"""{ "Date": "{{date}}", "High": 1, "Low": 1, "Open": 1, "Close": 1, "Dividends": 0.5, "Stock Splits": {{splits.ToString(System.Globalization.CultureInfo.InvariantCulture)}} }""";
        var client = CreateClient(Response(marketState, Row("2025-01-01", 0), Row("2025-01-02", 2)), new RecordingLogger());

        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(await FetchAsync(client));

        Assert.Equal([new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 2)], stock.PriceHistory.Select(p => p.Date));
        Assert.Equal(2, stock.DividendPayouts.Count);
        var split = Assert.Single(stock.Splits);
        Assert.Equal((new DateOnly(2025, 1, 2), 2.0), (split.Date, split.SplitRatio));
    }

    [Fact]
    public async Task GetSecurityWithHistory_OpenMarketWithEmptyHistorySucceeds()
    {
        var client = CreateClient(Response("REGULAR"), new RecordingLogger());

        var security = await FetchAsync(client);

        Assert.NotNull(security);
        Assert.Empty(security.PriceHistory);
    }

    [Fact]
    public async Task GetSecurityWithHistory_DiscardsInfinity()
    {
        var invalid = Price("2025-01-01").Replace("\"Close\": 1", "\"Close\": \"Infinity\"");
        var logger = new RecordingLogger();
        var client = CreateClient(Response("POST", invalid), logger);

        var security = await FetchAsync(client);

        Assert.NotNull(security);
        Assert.Empty(security.PriceHistory);
        Assert.Single(logger.Warnings);
    }

    private static string Price(string date) => $$"""
        { "Date": "{{date}}", "High": 1, "Low": 1, "Open": 1, "Close": 1, "Dividends": 1, "Stock Splits": 1 }
        """;

    private static string Response(string marketState, params string[] prices) => $$"""
        { "info": { "quoteType": "EQUITY", "symbol": "TEST", "marketState": "{{marketState}}" },
          "history": [{{string.Join(",", prices)}}] }
        """;

    private static PyFinanceClient CreateClient(string json, ILogger<PyFinanceClient> logger, HttpStatusCode status = HttpStatusCode.OK)
        => CreateClient(new ResponseHandler(json, status), logger);

    private static PyFinanceClient CreateClient(HttpMessageHandler handler, ILogger<PyFinanceClient> logger)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);
        return new PyFinanceClient(factory.Object, Options.Create(new PyFinanceOptions { MarketDataAPI = new MarketDataApiOptions { StartDate = new DateOnly(2000, 1, 1) } }), logger);
    }

    private const string UpstreamUnavailableBody = """{ "error": "Failed to resolve host", "error_kind": "upstream_unavailable" }""";

    [Fact]
    public async Task GetSecurityWithHistory_UpstreamUnavailableResponse_ThrowsConnectionStyleException()
    {
        var client = CreateClient(UpstreamUnavailableBody, new RecordingLogger(), HttpStatusCode.ServiceUnavailable);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetSecurityWithHistoryAsync("TEST", CancellationToken.None));
        Assert.Null(ex.StatusCode);
    }

    [Fact]
    public async Task GetSecurityWithHistoryFromDate_UpstreamUnavailableResponse_IsAnUnreachableError()
    {
        var client = CreateClient(UpstreamUnavailableBody, new RecordingLogger(), HttpStatusCode.ServiceUnavailable);

        var result = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);

        Assert.IsType<Qlarissa.Application.Interfaces.ExternalAPI.MarketDataUnreachableError>(Assert.Single(result.Errors));
    }

    private static async Task<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase?> FetchAsync(PyFinanceClient client)
    {
        var result = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, UpstreamUnavailableBody)]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{ "error": "overloaded" }""")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<html>proxy</html>")]
    [InlineData(HttpStatusCode.InternalServerError, """{ "error": "bad data" }""")]
    public async Task GetSecurityWithHistory_OtherFailuresKeepTheirStatusCode(HttpStatusCode status, string body)
    {
        var client = CreateClient(body, new RecordingLogger(), status);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None));
        Assert.Equal(status, ex.StatusCode);
    }

    [Fact]
    public async Task SecurityManager_TreatsAPythonUpstreamOutageAsNetworkUnavailableAndBusinessErrorsAsFailures()
    {
        var repo = new Mock<Qlarissa.Application.Repositories.ISecurityRepository>();
        repo.Setup(r => r.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(1))
            .ReturnsAsync(new Qlarissa.Application.Repositories.ISecurityRepository.SecuritySymbolAndLastDataPointDate("TEST", new DateOnly(2025, 1, 1)));
        var net = new Mock<Qlarissa.Application.Updates.INetworkConnectivityMonitor>();
        net.Setup(n => n.IsOnlineAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Qlarissa.Application.SecurityManager Manager(PyFinanceClient client) => new(repo.Object, Mock.Of<Qlarissa.Application.Repositories.ICurrencyRepository>(),
            client, Mock.Of<Qlarissa.Application.Interfaces.ExternalAPI.ILivePriceService>(), new Qlarissa.Application.Updates.SecurityUpdateLock(), net.Object);

        var outage = await Manager(CreateClient(UpstreamUnavailableBody, new RecordingLogger(), HttpStatusCode.ServiceUnavailable)).UpdateSecurityAsync(1, null, CancellationToken.None);
        Assert.True(outage.HasError<Qlarissa.Application.Updates.NetworkUnavailableError>());
        net.Verify(n => n.ReportFailure(), Times.Once);

        // A data/business failure still surfaces as an exception (not a network outage) and is not paused-and-retried.
        await Assert.ThrowsAsync<HttpRequestException>(() => Manager(CreateClient("""{ "error": "bad data" }""", new RecordingLogger(), HttpStatusCode.InternalServerError)).UpdateSecurityAsync(1, null, CancellationToken.None));
    }

    private static (Qlarissa.Application.SecurityManager manager, Mock<Qlarissa.Application.Updates.INetworkConnectivityMonitor> net) ManagerWith(HttpMessageHandler handler)
    {
        var repo = new Mock<Qlarissa.Application.Repositories.ISecurityRepository>();
        repo.Setup(r => r.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(1))
            .ReturnsAsync(new Qlarissa.Application.Repositories.ISecurityRepository.SecuritySymbolAndLastDataPointDate("TEST", new DateOnly(2025, 1, 1)));
        var net = new Mock<Qlarissa.Application.Updates.INetworkConnectivityMonitor>();
        net.Setup(n => n.IsOnlineAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var manager = new Qlarissa.Application.SecurityManager(repo.Object, Mock.Of<Qlarissa.Application.Repositories.ICurrencyRepository>(),
            CreateClient(handler, new RecordingLogger()), Mock.Of<Qlarissa.Application.Interfaces.ExternalAPI.ILivePriceService>(),
            new Qlarissa.Application.Updates.SecurityUpdateLock(), net.Object);
        return (manager, net);
    }

    public static TheoryData<string, string> NetworkFailures => new()
    {
        { "connection", "The external API could not be reached for security with ID '1'." },
        { "upstream", "The external API could not be reached for security with ID '1'." },
        { "timeout", "The external API timed out for security with ID '1'." },
    };

    [Theory]
    [MemberData(nameof(NetworkFailures))]
    public async Task SecurityManager_UpdateTranslatesNetworkFailuresIntoNetworkUnavailable(string failure, string expectedMessage)
    {
        HttpMessageHandler handler = failure switch
        {
            "connection" => new ThrowingHandler(_ => new HttpRequestException("refused")),
            "upstream" => new ResponseHandler(UpstreamUnavailableBody, HttpStatusCode.ServiceUnavailable),
            _ => new ThrowingHandler(_ => new TaskCanceledException("timeout", new TimeoutException())),
        };
        var (manager, net) = ManagerWith(handler);

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        var error = Assert.Single(result.Errors);
        Assert.IsType<Qlarissa.Application.Updates.NetworkUnavailableError>(error);
        Assert.Equal(expectedMessage, error.Message);
        net.Verify(n => n.ReportFailure(), Times.Once);
    }

    [Fact]
    public async Task SecurityManager_UpdateCancelledByTheCaller_IsNotANetworkFailure()
    {
        using var cts = new CancellationTokenSource();
        var (manager, net) = ManagerWith(new ThrowingHandler(token => { cts.Cancel(); return new TaskCanceledException("cancelled", null, cts.Token); }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.UpdateSecurityAsync(1, null, cts.Token));
        net.Verify(n => n.ReportFailure(), Times.Never);
    }

    [Fact]
    public async Task SecurityManager_UpdateWithoutSecurityInTheResponse_FailsWithItsMessage()
    {
        var (manager, net) = ManagerWith(new ResponseHandler("null"));

        var result = await manager.UpdateSecurityAsync(1, null, CancellationToken.None);

        var error = Assert.Single(result.Errors);
        Assert.Equal("Security with ticker symbol 'TEST' could not be fetched from the external API.", error.Message);
        Assert.False(result.HasError<Qlarissa.Application.Updates.NetworkUnavailableError>());
        net.Verify(n => n.ReportFailure(), Times.Never);
    }

    [Fact]
    public async Task SecurityManager_AddSecurity_DoesNotTranslateConnectionFailures()
    {
        var (manager, net) = ManagerWith(new ThrowingHandler(_ => new HttpRequestException("refused")));

        await Assert.ThrowsAsync<HttpRequestException>(() => manager.AddSecurityAsync("TEST", CancellationToken.None));
        net.Verify(n => n.ReportFailure(), Times.Never);
    }

    private sealed class ThrowingHandler(Func<CancellationToken, Exception> createException) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromException<HttpResponseMessage>(createException(cancellationToken));
    }

    private sealed class ResponseHandler(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    private sealed class RecordingLogger : ILogger<PyFinanceClient>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
