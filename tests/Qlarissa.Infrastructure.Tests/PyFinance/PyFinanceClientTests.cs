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
    [InlineData("Stock Splits")]
    public async Task GetSecurityWithHistory_DiscardsNaNInAnyHistoryField(string field)
    {
        var invalid = Price("2025-01-02").Replace($"\"{field}\": 1", $"\"{field}\": \"NaN\"");
        var logger = new RecordingLogger();
        var client = CreateClient(Response("POST", Price("2025-01-01"), invalid, Price("2025-01-03")), logger);

        var security = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);

        Assert.NotNull(security);
        Assert.Equal(new[] { new DateOnly(2025, 1, 1), new DateOnly(2025, 1, 3) }, security.PriceHistory.Select(p => p.Date));
        var stock = Assert.IsType<Qlarissa.Domain.Securities.Stock>(security);
        Assert.Equal(2, stock.DividendPayouts.Count);
        Assert.Equal(2, stock.Splits.Count());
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

        var security = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);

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

        var security = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);

        Assert.NotNull(security);
        Assert.Equal(new DateOnly(2025, 1, 1), Assert.Single(security.PriceHistory).Date);
        Assert.Single(logger.Warnings);
    }

    [Fact]
    public async Task GetSecurityWithHistory_OpenMarketWithEmptyHistorySucceeds()
    {
        var client = CreateClient(Response("REGULAR"), new RecordingLogger());

        var security = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);

        Assert.NotNull(security);
        Assert.Empty(security.PriceHistory);
    }

    [Fact]
    public async Task GetSecurityWithHistory_DiscardsInfinity()
    {
        var invalid = Price("2025-01-01").Replace("\"Close\": 1", "\"Close\": \"Infinity\"");
        var logger = new RecordingLogger();
        var client = CreateClient(Response("POST", invalid), logger);

        var security = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);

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

    private static PyFinanceClient CreateClient(string json, ILogger<PyFinanceClient> logger)
    {
        var httpClient = new HttpClient(new ResponseHandler(json)) { BaseAddress = new Uri("http://localhost/") };
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);
        return new PyFinanceClient(factory.Object, Options.Create(new PyFinanceOptions()), logger);
    }

    private sealed class ResponseHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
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
