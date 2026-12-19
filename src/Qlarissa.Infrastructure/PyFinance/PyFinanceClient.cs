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

        if (resultDto.Info.MarketState == "REGULAR" && resultDto.History.Count > 0)
        {
            // The unfinished row's price and payout are not final, but a split on it is already a fact.
            resultDto.DroppedSplitRows.Add(resultDto.History[^1]);
            resultDto.History.RemoveAt(resultDto.History.Count - 1);
        }

        // Non-finite split values are deliberately not filtered here: they must reach the domain validation and fail the request.
        resultDto.History.RemoveAll(price =>
        {
            if (double.IsFinite(price.High) && double.IsFinite(price.Low) && double.IsFinite(price.Open)
                && double.IsFinite(price.Close) && double.IsFinite(price.Dividends))
            {
                return false;
            }

            // The price and payout of the row are unusable, but a split on it is still an event and must not be lost or hidden.
            if (price.StockSplits != 0)
                resultDto.DroppedSplitRows.Add(price);

            logger.LogWarning("Discarding non-finite history entry for {TickerSymbol} on {Date}", tickerSymbol, price.Date);
            return true;
        });

        return resultDto.ToDomainEntity();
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