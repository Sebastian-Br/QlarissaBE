using FluentResults;
using System.Diagnostics.CodeAnalysis;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Updates;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Securities.MarketData;
using Qlarissa.Domain.Settings;
using Qlarissa.Domain.Settings.Graph;

namespace Qlarissa.Application;

public sealed class SecurityManager(
    ISecurityRepository securityRepository,
    ICurrencyRepository currencyRepository,
    IMarketDataClient marketDataClient,
    ILivePriceService livePriceService,
    ISecurityUpdateLock updateLock,
    INetworkConnectivityMonitor connectivity) : ISecurityManager
{
    readonly ISecurityUpdateLock _updateLock = updateLock ?? throw new ArgumentNullException(nameof(updateLock));

    readonly INetworkConnectivityMonitor _connectivity = connectivity ?? throw new ArgumentNullException(nameof(connectivity));

    readonly ISecurityRepository _securityRepository = securityRepository ?? throw new ArgumentNullException(nameof(securityRepository));

    readonly ICurrencyRepository _currencyRepository = currencyRepository ?? throw new ArgumentNullException(nameof(currencyRepository));

    readonly IMarketDataClient _marketDataClient = marketDataClient ?? throw new ArgumentNullException(nameof(marketDataClient));

    readonly ILivePriceService _livePriceService = livePriceService ?? throw new ArgumentNullException(nameof(livePriceService));

    public async Task<Result<PubliclyTradedSecurityBase>> GetSecurityAsync(int id, SecurityGraphSettings? settings, CancellationToken cancellationToken)
    {
        if (settings?.AsTotalReturn == true)
            return await GetSecurityAsTotalReturnAsync(id, settings, cancellationToken);

        return await GetSecurityWithinBoundsAsync(id, settings?.Bounds, cancellationToken);
    }

    private async Task<Result<PubliclyTradedSecurityBase>> GetSecurityAsTotalReturnAsync(int id, SecurityGraphSettings settings, CancellationToken cancellationToken)
    {
        if (!double.IsFinite(settings.TotalReturnBaseValue) || settings.TotalReturnBaseValue <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "TotalReturnBaseValue must be a finite number greater than 0.");

        var cached = await _securityRepository.GetSecurityAsTotalReturnFromCacheAsync(id, cancellationToken);
        if (cached is null)
            return SecurityNotFound(id);

        // The cached instance is shared across users and settings: scale into new points and return a copy.
        return cached.WithPriceHistory([], TotalReturnCalculator.FilterAndScale(cached.PriceHistoryAsTotalReturns, settings));
    }

    private async Task<Result<PubliclyTradedSecurityBase>> GetSecurityWithinBoundsAsync(int id, Bounds? bounds, CancellationToken cancellationToken)
    {
        var security = await _securityRepository.GetSecurityFromCacheAsync(id, cancellationToken);
        if (security is null)
            return SecurityNotFound(id);

        if (!HasDateBounds(bounds))
            return security;

        // Must return a new instance of the security, otherwise the cached security will be modified.
        return security.WithPriceHistory(FilterPriceHistory(security.PriceHistory, bounds));
    }

    private static bool HasDateBounds([NotNullWhen(true)] Bounds? bounds)
        => bounds is not null && (bounds.StartDate is not null || bounds.EndDate is not null);

    /// <summary>Keeps the points between the start and end date (both inclusive, each optional) in their original order.</summary>
    private static DailyPrice[] FilterPriceHistory(IEnumerable<DailyPrice> priceHistory, Bounds bounds)
        => priceHistory
            .Where(point => (bounds.StartDate is null || point.Date >= bounds.StartDate.Value)
                && (bounds.EndDate is null || point.Date <= bounds.EndDate.Value))
            .ToArray();

    private static Result<PubliclyTradedSecurityBase> SecurityNotFound(int id) =>
        Result.Fail(new NotFoundError($"Security with ID '{id}' not found."));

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
        var addResult = await _securityRepository.AddSecurityAsync(domainEntity, cancellationToken);
        if (addResult.IsFailed)
            return addResult.ToResult<string>();

        await _livePriceService.SubscribeAsync([domainEntity.Symbol], CancellationToken.None);

        return Result.Ok(domainEntity.Symbol);
    }

    public Task<bool> SecurityExistsAsync(string securityTickerSymbol)
        => _securityRepository.SecurityExistsAsync(securityTickerSymbol);

    public Task<IEnumerable<SearchResult>> SearchSecuritiesExternallyAsync(string userQuery, CancellationToken cancellationToken)
        => _marketDataClient.SearchSecuritiesAsync(userQuery, cancellationToken);

    public Task<IEnumerable<SearchResult>> SearchSecuritiesInternallyAsync(string userQuery, CancellationToken cancellationToken)
        => _securityRepository.SearchSecuritiesAsync(userQuery, cancellationToken);

    public async Task<Result> UpdateSecurityAsync(int id, OutboxProgress? progress, CancellationToken cancellationToken)
    {
        using var _ = await _updateLock.AcquireAsync(id, cancellationToken);

        var stored = await _securityRepository.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(id);
        if (stored == null)
        {
            return Result.Fail($"Most recent price history entry for Security with ID '{id}' could not be found.");
        }

        var lastDate = stored.PriceHistoryLastDataPointDate;
        if (lastDate == default || lastDate >= DateOnly.MaxValue)
        {
            return Result.Fail($"Security with ID '{id}' has no usable last price history date ({lastDate:yyyy-MM-dd}); it can not be updated incrementally.");
        }

        if (!await _connectivity.IsOnlineAsync(cancellationToken))
        {
            return Result.Fail(new NetworkUnavailableError($"The external API is not reachable; security with ID '{id}' was not updated."));
        }

        var fetchResult = await FetchIncrementalHistoryAsync(id, stored.Symbol, lastDate, cancellationToken);
        if (fetchResult.IsFailed)
            return fetchResult.ToResult();

        var fetched = fetchResult.Value;
        if (!HasNewHistoryAfter(fetched, lastDate))
        {
            return Result.Fail(new NoNewHistoryError($"The external API returned no price history after {lastDate:yyyy-MM-dd} for security with ID '{id}'; nothing was updated."));
        }

        fetched.Id = id;
        return await _securityRepository.UpdateSecurityAsync(fetched, cancellationToken, progress);
    }

    /// <summary>Fetches the history after <paramref name="lastDate"/>. An unreachable provider is reported to the connectivity monitor.</summary>
    private async Task<Result<PubliclyTradedSecurityBase>> FetchIncrementalHistoryAsync(int id, string symbol, DateOnly lastDate, CancellationToken cancellationToken)
    {
        var fetchResult = await _marketDataClient.GetSecurityWithHistoryFromDateAsync(symbol, lastDate.AddDays(1), cancellationToken);
        if (fetchResult.HasError<MarketDataUnreachableError>())
            return ReportNetworkUnavailable($"The external API could not be reached for security with ID '{id}'.");
        if (fetchResult.HasError<MarketDataTimedOutError>())
            return ReportNetworkUnavailable($"The external API timed out for security with ID '{id}'.");
        if (fetchResult.IsFailed)
            return fetchResult.ToResult<PubliclyTradedSecurityBase>();

        if (fetchResult.Value is not PubliclyTradedSecurityBase fetched)
            return Result.Fail($"Security with ticker symbol '{symbol}' could not be fetched from the external API.");

        return fetched;
    }

    private Result ReportNetworkUnavailable(string message)
    {
        _connectivity.ReportFailure();
        return Result.Fail(new NetworkUnavailableError(message));
    }

    // A split after the marker is a meaningful change even without a new final price; whether it is new is decided against the stored splits.
    private static bool HasNewHistoryAfter(PubliclyTradedSecurityBase fetched, DateOnly lastDate)
        => fetched.PriceHistory.Any(p => p.Date > lastDate) || SecurityHistoryValidator.GetSplits(fetched).Any(s => s.Date > lastDate);
}