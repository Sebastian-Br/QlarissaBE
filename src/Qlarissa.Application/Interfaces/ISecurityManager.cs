using Qlarissa.Domain.Securities;
using Qlarissa.Domain.Securities.Base;
using Qlarissa.Domain.Settings.Graph;

namespace Qlarissa.Application.Interfaces;

public interface ISecurityManager
{
    /// <summary>Fails with <see cref="NotFoundError"/> when no security has the given id.</summary>
    public Task<FluentResults.Result<PubliclyTradedSecurityBase>> GetSecurityAsync(int id, SecurityGraphSettings? settings, CancellationToken cancellationToken);

    /// <summary>
    /// Adds a security from an external API to the database. The currency of that security must already exist.
    /// </summary>
    /// <param name="securityTickerSymbol">The ticker symbol, e.g. "MSFT".</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Returns an Ok() result on success where the content is the added ticker symbol.</returns>
    public Task<FluentResults.Result<string>> AddSecurityAsync(string securityTickerSymbol, CancellationToken cancellationToken);

    /// <summary>
    /// Attempts to update the security from the external API.
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>Result.Ok if the security was updated successfully. Fails with <see cref="Updates.NoNewHistoryError"/> when the upstream had no
    /// newer history (nothing changed) and with <see cref="Updates.NetworkUnavailableError"/> when the upstream could not be reached.</returns>
    public Task<FluentResults.Result> UpdateSecurityAsync(int id, CancellationToken cancellationToken)
        => UpdateSecurityAsync(id, null, cancellationToken);

    /// <summary>As above; with <paramref name="progress"/> the outbox cursor is advanced in the same transaction as the update.</summary>
    public Task<FluentResults.Result> UpdateSecurityAsync(int id, Updates.OutboxProgress? progress, CancellationToken cancellationToken);

    public Task<bool> SecurityExistsAsync(string securityTickerSymbol);
    public Task<IEnumerable<SearchResult>> SearchSecuritiesInternallyAsync(string userQuery, CancellationToken cancellationToken);
    public Task<IEnumerable<SearchResult>> SearchSecuritiesExternallyAsync(string userQuery, CancellationToken cancellationToken);
}