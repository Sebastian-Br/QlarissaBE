using FluentResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Infrastructure.PyFinance.Options;
using System.Net.Http.Json;

namespace Qlarissa.Infrastructure.PyFinance;

public class PyFinanceClient(IHttpClientFactory httpClientFactory, IOptions<PyFinanceOptions> options, ILogger<PyFinanceClient> logger) : IMarketDataClient
{
    readonly HttpClient _searchClient = httpClientFactory.CreateClient("PyFinanceSearch");

    readonly HttpClient _marketDataClient = httpClientFactory.CreateClient("PyFinanceMarketData");

    private readonly PyFinanceOptions _options = options.Value;

    public async Task<IEnumerable<Domain.Securities.SearchResult>> SearchSecuritiesAsync(string userQuery, CancellationToken cancellationToken)
    {
       var response = await _searchClient.GetAsync($"search?q={Uri.EscapeDataString(userQuery)}", cancellationToken);
        response.EnsureSuccessStatusCode();
        var resultDtos = await response.Content.ReadFromJsonAsync<List<SearchResult>>(cancellationToken);
        return resultDtos?.Select(dto => dto.ToDomainEntity()) ?? [];
    }

    public Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> GetSecurityWithHistoryAsync(string tickerSymbol, CancellationToken cancellationToken)
        => FetchSecurityWithHistoryAsync(tickerSymbol, _options.MarketDataAPI.StartDate, cancellationToken);

    public async Task<Result<Domain.Securities.Base.PubliclyTradedSecurityBase?>> GetSecurityWithHistoryFromDateAsync(string tickerSymbol, DateOnly date, CancellationToken cancellationToken)
    {
        try
        {
            return Result.Ok(await FetchSecurityWithHistoryAsync(tickerSymbol, date, cancellationToken));
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null)
        {
            // No status code: the request never got an HTTP answer (connection failure), or the upstream outage reported below.
            return Result.Fail(new MarketDataUnreachableError(ex.Message));
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Cancelled although the caller did not cancel: the HTTP client timed out.
            return Result.Fail(new MarketDataTimedOutError(ex.Message));
        }
    }

    private async Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> FetchSecurityWithHistoryAsync(string tickerSymbol, DateOnly date, CancellationToken cancellationToken)
    {
        var response = await _marketDataClient.GetAsync($"security?symbol={Uri.EscapeDataString(tickerSymbol)}&startdate={date:yyyy-MM-dd}", cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.ServiceUnavailable && await IsUpstreamUnavailableAsync(response, cancellationToken))
        {
            // marketdata_api.py reports transport failures towards Yahoo this way; surfaced like a connection failure (no status code).
            throw new HttpRequestException($"The market data provider is unreachable from the local market data service (symbol {tickerSymbol}).", null, null);
        }

        response.EnsureSuccessStatusCode();
        var resultDto = await response.Content.ReadFromJsonAsync<Security>(cancellationToken);

        if (resultDto == null)
        {
            return null;
        }

        // Order matters: an unfinished last row is dropped silently, before rows with non-finite values are removed (with a warning).
        if (resultDto.Info.MarketState == RegularMarketState)
            DropUnfinishedLastRow(resultDto);
        RemoveRowsWithNonFinitePriceOrPayout(resultDto, tickerSymbol);

        return resultDto.ToDomainEntity();
    }

    /// <summary>The provider's market state while the market is open; only then is the last history row still changing.</summary>
    private const string RegularMarketState = "REGULAR";

    /// <summary>
    /// Removes today's unfinished row: its price and payout are not final yet. A split on it is already a fact, so the row is kept as a
    /// split source.
    /// </summary>
    private static void DropUnfinishedLastRow(Security security)
    {
        if (security.History.Count == 0)
            return;

        security.DroppedSplitRows.Add(security.History[^1]);
        security.History.RemoveAt(security.History.Count - 1);
    }

    /// <summary>
    /// Removes rows whose price or payout is not a finite number, with a warning per row. A split on such a row is still an event and
    /// is kept. The split value itself is deliberately not checked here: an invalid ratio must reach the domain validation and fail
    /// the request.
    /// </summary>
    private void RemoveRowsWithNonFinitePriceOrPayout(Security security, string tickerSymbol)
    {
        foreach (var row in security.History.Where(row => !row.HasFinitePriceAndPayout()))
        {
            if (row.StockSplits != 0)
                security.DroppedSplitRows.Add(row);

            logger.LogWarning("Discarding non-finite history entry for {TickerSymbol} on {Date}", tickerSymbol, row.Date);
        }

        security.History.RemoveAll(row => !row.HasFinitePriceAndPayout());
    }

    private static async Task<bool> IsUpstreamUnavailableAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("error_kind", out var kind)
                && kind.ValueKind == System.Text.Json.JsonValueKind.String
                && kind.GetString() == "upstream_unavailable";
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}