using FluentResults;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Settings.Graph;

namespace Qlarissa.Application;

public sealed class SecurityManager(
    ISecurityRepository securityRepository,
    ICurrencyRepository currencyRepository,
    IMarketDataClient marketDataClient,
    ILivePriceService livePriceService) : ISecurityManager
{
    readonly ISecurityRepository _securityRepository = securityRepository ?? throw new ArgumentNullException(nameof(securityRepository));

    readonly ICurrencyRepository _currencyRepository = currencyRepository ?? throw new ArgumentNullException(nameof(currencyRepository));

    readonly IMarketDataClient _marketDataClient = marketDataClient ?? throw new ArgumentNullException(nameof(marketDataClient));

    readonly ILivePriceService _livePriceService = livePriceService ?? throw new ArgumentNullException(nameof(livePriceService));

    public async Task<PubliclyTradedSecurityBase?> GetSecurityAsync(int id, SecurityGraphSettings? settings, CancellationToken cancellationToken)
    {
        var security = await _securityRepository.GetSecurityFromCacheAsync(id, cancellationToken);
        if (security is null)
            return null;

        var asTotalReturn = settings?.AsTotalReturn == true;
        if (asTotalReturn && (!double.IsFinite(settings!.TotalReturnBaseValue) || settings.TotalReturnBaseValue <= 0))
            throw new ArgumentOutOfRangeException(nameof(settings), "TotalReturnBaseValue must be a finite number greater than 0.");

        var bounds = settings?.Bounds;
        var hasBounds = bounds is not null && (bounds.StartDate is not null || bounds.EndDate is not null);
        if (!asTotalReturn && !hasBounds)
            return security;

        var history = hasBounds
            ? security.PriceHistory
                .Where(point => (bounds!.StartDate is null || point.Date >= bounds.StartDate.Value)
                    && (bounds.EndDate is null || point.Date <= bounds.EndDate.Value))
                .ToArray()
            : security.PriceHistory;

        // Must return a new instance of the security, otherwise the cached security will be modified.
        if (!asTotalReturn)
            return security.WithPriceHistory(history);

        var totalReturns = TotalReturnCalculator.Calculate(history, TotalReturnCalculator.GetPayouts(security), settings!.TotalReturnBaseValue);
        return security.WithPriceHistory([], totalReturns);
    }
    public async Task<Result<string>> AddSecurityAsync(string securityTickerSymbol, CancellationToken cancellationToken)
    {
        if (await _securityRepository.SecurityExistsAsync(securityTickerSymbol))
        {
            return Result.Fail($"Security with ticker symbol '{securityTickerSymbol}' already exists.");
        }

        var domainEntity = await _marketDataClient.GetSecurityWithHistoryAsync(securityTickerSymbol, cancellationToken);
        if (domainEntity == null)
        {
            return Result.Fail($"Security with ticker symbol '{securityTickerSymbol}' could not be found.");
        }

        var currency = await _currencyRepository.GetCurrencyAsync(domainEntity.Currency.Symbol);

        if (currency == null)
        {
            return Result.Fail($"Currency with symbol '{domainEntity.Currency.Symbol}' does not exist.");
        }

        domainEntity.Currency = currency;
        await _securityRepository.AddSecurityAsync(domainEntity, cancellationToken);
        await _livePriceService.SubscribeAsync([domainEntity.Symbol], CancellationToken.None);

        return Result.Ok(domainEntity.Symbol);
    }

    public Task<bool> SecurityExistsAsync(string securityTickerSymbol)
        => _securityRepository.SecurityExistsAsync(securityTickerSymbol);

    public Task<IEnumerable<SearchResult>> SearchSecuritiesExternallyAsync(string userQuery, CancellationToken cancellationToken)
        => _marketDataClient.SearchSecuritiesAsync(userQuery, cancellationToken);

    public Task<IEnumerable<SearchResult>> SearchSecuritiesInternallyAsync(string userQuery, CancellationToken cancellationToken)
        => _securityRepository.SearchSecuritiesAsync(userQuery, cancellationToken);

    public async Task<Result> UpdateSecurityAsync(int id, CancellationToken cancellationToken)
    {
        var symbolWithLastDataPointDate = await _securityRepository.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(id);
        if (symbolWithLastDataPointDate == null)
        {
            return Result.Fail($"Most recent price history entry for Security with ID '{id}' could not be found.");
        }

        var domainEntity = await _marketDataClient.GetSecurityWithHistoryFromDateAsync(symbolWithLastDataPointDate.Symbol, symbolWithLastDataPointDate.PriceHistoryLastDataPointDate.AddDays(1), cancellationToken);
        if (domainEntity == null)
        {
            return Result.Fail($"Security with ticker symbol '{symbolWithLastDataPointDate.Symbol}' could not be fetched from the external API.");
        }

        domainEntity.Id = id;
        return await _securityRepository.UpdateSecurityAsync(domainEntity, cancellationToken);
    }
}