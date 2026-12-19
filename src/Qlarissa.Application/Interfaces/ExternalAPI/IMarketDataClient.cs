using FluentResults;
using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;

namespace Qlarissa.Application.Interfaces.ExternalAPI;

public interface IMarketDataClient
{
    /// <summary>
    /// Searches for a security via an external API.
    /// </summary>
    /// <param name="userQuery"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>SearchResult collection</returns>
    public Task<IEnumerable<SearchResult>> SearchSecuritiesAsync(string userQuery, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the security with its price, dividend, and split history for the given ticker symbol.
    /// Drops the last history entry if its Close price is 0, since that indicates the market is still open and the price is not final.
    /// Live price data must be used to reconstruct the current price of the security, for which a manager is more appropriate instead of persisting that data and hitting the DB each time.
    /// </summary>
    /// <param name="tickerSymbol"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public Task<PubliclyTradedSecurityBase?> GetSecurityWithHistoryAsync(string tickerSymbol, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the security with its history starting at <paramref name="date"/>, for incremental updates.
    /// The value is null when the provider returned no security.
    /// </summary>
    /// <returns>
    /// A failed result with <see cref="MarketDataUnreachableError"/> or <see cref="MarketDataTimedOutError"/> when the provider could not be
    /// reached. Any other failure, such as an HTTP error status, is thrown as before.
    /// </returns>
    public Task<Result<PubliclyTradedSecurityBase?>> GetSecurityWithHistoryFromDateAsync(string tickerSymbol, DateOnly date, CancellationToken cancellationToken);
}