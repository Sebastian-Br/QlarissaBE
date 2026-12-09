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
        => GetSecurityWithHistoryFromDateAsync(tickerSymbol, _options.MarketDataAPI.StartDate, cancellationToken);

    public async Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> GetSecurityWithHistoryFromDateAsync(string tickerSymbol, DateOnly date, CancellationToken cancellationToken)
    {
        var response = await _marketDataClient.GetAsync($"security?symbol={Uri.EscapeDataString(tickerSymbol)}&startdate={date:yyyy-MM-dd}", cancellationToken);
        response.EnsureSuccessStatusCode();
        var resultDto = await response.Content.ReadFromJsonAsync<Security>(cancellationToken);

        if (resultDto == null)
        {
            return null;
        }

        if (resultDto.Info.MarketState == "REGULAR" && resultDto.History.Count > 0)
        {
            resultDto.History.RemoveAt(resultDto.History.Count - 1);
        }

        resultDto.History.RemoveAll(price =>
        {
            if (double.IsFinite(price.High) && double.IsFinite(price.Low) && double.IsFinite(price.Open)
                && double.IsFinite(price.Close) && double.IsFinite(price.Dividends) && double.IsFinite(price.StockSplits))
            {
                return false;
            }

            logger.LogWarning("Discarding non-finite history entry for {TickerSymbol} on {Date}", tickerSymbol, price.Date);
            return true;
        });

        return resultDto.ToDomainEntity();
    }
}