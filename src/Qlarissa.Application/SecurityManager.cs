using FluentResults;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Interfaces.ExternalAPI;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Updates;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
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
        {
            if (!double.IsFinite(settings.TotalReturnBaseValue) || settings.TotalReturnBaseValue <= 0)
                throw new ArgumentOutOfRangeException(nameof(settings), "TotalReturnBaseValue must be a finite number greater than 0.");

            var cached = await _securityRepository.GetSecurityAsTotalReturnFromCacheAsync(id, cancellationToken);
            if (cached is null)
                return SecurityNotFound(id);

            // The cached instance is shared across users and settings: scale into new points and return a copy.
            return cached.WithPriceHistory([], TotalReturnCalculator.Scale(cached.PriceHistoryAsTotalReturns, settings));
        }

        var security = await _securityRepository.GetSecurityFromCacheAsync(id, cancellationToken);
        if (security is null)
            return SecurityNotFound(id);

        var bounds = settings?.Bounds;
        if (bounds is null || (bounds.StartDate is null && bounds.EndDate is null))
            return security;

        var history = security.PriceHistory
            .Where(point => (bounds.StartDate is null || point.Date >= bounds.StartDate.Value)
                && (bounds.EndDate is null || point.Date <= bounds.EndDate.Value))
            .ToArray();

        // Must return a new instance of the security, otherwise the cached security will be modified.
        return security.WithPriceHistory(history);
    }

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

        var symbolWithLastDataPointDate = await _securityRepository.GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(id);
        if (symbolWithLastDataPointDate == null)
        {
            return Result.Fail($"Most recent price history entry for Security with ID '{id}' could not be found.");
        }

        var lastDate = symbolWithLastDataPointDate.PriceHistoryLastDataPointDate;
        if (lastDate == default || lastDate >= DateOnly.MaxValue)
        {
            return Result.Fail($"Security with ID '{id}' has no usable last price history date ({lastDate:yyyy-MM-dd}); it can not be updated incrementally.");
        }

        if (!await _connectivity.IsOnlineAsync(cancellationToken))
        {
            return Result.Fail(new NetworkUnavailableError($"The external API is not reachable; security with ID '{id}' was not updated."));
        }

        Domain.Securities.Base.PubliclyTradedSecurityBase? domainEntity;
        try
        {
            domainEntity = await _marketDataClient.GetSecurityWithHistoryFromDateAsync(symbolWithLastDataPointDate.Symbol, lastDate.AddDays(1), cancellationToken);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null)
        {
            _connectivity.ReportFailure();
            return Result.Fail(new NetworkUnavailableError($"The external API could not be reached for security with ID '{id}'."));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _connectivity.ReportFailure();
            return Result.Fail(new NetworkUnavailableError($"The external API timed out for security with ID '{id}'."));
        }

        if (domainEntity == null)
        {
            return Result.Fail($"Security with ticker symbol '{symbolWithLastDataPointDate.Symbol}' could not be fetched from the external API.");
        }

        // A split after the marker is a meaningful change even without a new final price; whether it is new is decided against the stored splits.
        if (!domainEntity.PriceHistory.Any(p => p.Date > lastDate) && !Domain.Securities.SecurityHistoryValidator.GetSplits(domainEntity).Any(s => s.Date > lastDate))
        {
            return Result.Fail(new NoNewHistoryError($"The external API returned no price history after {lastDate:yyyy-MM-dd} for security with ID '{id}'; nothing was updated."));
        }
        domainEntity.Id = id;
        return await _securityRepository.UpdateSecurityAsync(domainEntity, cancellationToken, progress);
    }
}