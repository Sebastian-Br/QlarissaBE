using System.Net;
using Qlarissa.Infrastructure.PyFinance;
using static Qlarissa.Infrastructure.Tests.PyFinance.PyFinanceTestClients;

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

    private static string Price(string date) => $$"""
        { "Date": "{{date}}", "High": 1, "Low": 1, "Open": 1, "Close": 1, "Dividends": 1, "Stock Splits": 1 }
        """;

    private static string Response(string marketState, params string[] prices) => $$"""
        { "info": { "quoteType": "EQUITY", "symbol": "TEST", "marketState": "{{marketState}}" },
          "history": [{{string.Join(",", prices)}}] }
        """;

    private static async Task<Qlarissa.Domain.Securities.Base.PubliclyTradedSecurityBase?> FetchAsync(PyFinanceClient client)
    {
        var result = await client.GetSecurityWithHistoryFromDateAsync("TEST", new DateOnly(2025, 1, 1), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }
}
