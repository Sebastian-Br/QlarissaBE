using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Settings.Graph;

namespace Qlarissa.Application.Repositories;

public interface ISecurityRepository
{
    /// <summary>
    /// Gets a security by its ID. Returns null if the security does not exist.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    Task<PubliclyTradedSecurityBase?> GetSecurityFromCacheAsync(int id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the cached, settings-independent security with its full-history total-return series (base 100) and an empty PriceHistory.
    /// The returned instance is shared and must not be modified. Invalidated together with the normal entry when the security is updated.
    /// </summary>
    Task<PubliclyTradedSecurityBase?> GetSecurityAsTotalReturnFromCacheAsync(int id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets a security with its currency by ID, but does not load navigation collections. 
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>Returns null if the security does not exist.</returns>
    Task<PubliclyTradedSecurityBase?> GetSecurityBasicAsync(int id, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the date of the last data point in the price history for a security.
    /// </summary>
    /// <param name="id"></param>
    /// <returns>Returns null if the security does not exist.</returns>
    Task<SecuritySymbolAndLastDataPointDate?> GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(int id);

    /// <summary>
    /// Adds a security to the database. The currency of that security must already exist.
    /// The repository keeps its state clean: histories are stored in chronological order, and securities violating the value
    /// invariants (see SecurityHistoryValidator) are rejected with a failed result. Reads return histories in chronological order.
    /// </summary>
    /// <param name="security"></param>
    /// <returns></returns>
    Task<FluentResults.Result> AddSecurityAsync(PubliclyTradedSecurityBase security, CancellationToken cancellationToken);

    Task<bool> SecurityExistsAsync(string tickerSymbol);

    /// <summary>
    /// Searches for securities based on the user query. The search will be performed on the name and symbol of the security.
    /// </summary>
    /// <param name="userQuery">E.g. "Micros"</param>
    /// <param name="cancellationToken"></param>
    /// <returns>SearchResults, containing e.g. { Name = "Microsoft Corporation", ... }</returns>
    Task<IEnumerable<SearchResult>> SearchSecuritiesAsync(string userQuery, CancellationToken cancellationToken);

    /// <summary>
    /// Updates the properties of a security.
    /// Must automatically detect split events and update existing price history accordingly.
    /// </summary>
    /// <param name="security"></param>
    /// <param name="cancellationToken"></param>
    /// <param name="progress">When set, the outbox cursor is advanced to this security in the same transaction as the update.</param>
    /// <returns></returns>
    Task<FluentResults.Result> UpdateSecurityAsync(PubliclyTradedSecurityBase security, CancellationToken cancellationToken, Updates.OutboxProgress? progress = null);

    /// <summary>Ids of the securities of an exchange with an id greater than <paramref name="afterSecurityId"/>, ascending.</summary>
    Task<IReadOnlyList<int>> GetSecurityIdsOfExchangeAsync(int exchangeId, int afterSecurityId, int take, CancellationToken cancellationToken);

    Task<IEnumerable<string>> GetAllSecuritySymbolsAsync();

    public record SecuritySymbolAndLastDataPointDate(string Symbol, DateOnly PriceHistoryLastDataPointDate);
}