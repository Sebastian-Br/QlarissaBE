using FluentResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Qlarissa.Application.Repositories;
using Qlarissa.Infrastructure.DB.Entities;
using Qlarissa.Infrastructure.DB.Entities.Base;
using ZiggyCreatures.Caching.Fusion;

namespace Qlarissa.Infrastructure.DB.Repositories;

public sealed class SecurityRepository(ILogger<SecurityRepository> logger, IFusionCache cache, ApplicationDbContext context) : ISecurityRepository
{
    private readonly ILogger<SecurityRepository> _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    private readonly IFusionCache _cache = cache ?? throw new ArgumentNullException(nameof(cache));

    private readonly ApplicationDbContext _context = context ?? throw new ArgumentNullException(nameof(context));

    public async Task<Result> AddSecurityAsync(Domain.Securities.Base.PubliclyTradedSecurityBase security, CancellationToken cancellationToken)
    {
        var errors = Domain.Securities.SecurityHistoryValidator.GetErrors(security);
        if (errors.Count > 0)
            return Result.Fail(errors.Select(error => $"Security '{security.Symbol}' was not added: {error}"));

        if (security.PriceHistory.Count == 0)
            return Result.Fail($"Security '{security.Symbol}' was not added: it has no price history.");

        PubliclyTradedSecurityBase dbEntity = PubliclyTradedSecurityBase.FromDomainEntity(security);
        dbEntity.Exchange = await GetOrUpdateExchangeAsync(security.Exchange, cancellationToken);
        _context.Set<PubliclyTradedSecurityBase>().Add(dbEntity);
        await _context.SaveChangesAsync(cancellationToken);
        return Result.Ok();
    }

    private async Task<Exchange> GetOrUpdateExchangeAsync(Domain.Securities.Exchange exchange, CancellationToken cancellationToken)
    {
        // Atomic insert-if-missing: the range lock (HOLDLOCK) plus the unique ShortName index make concurrent
        // get-or-create calls for the same exchange converge on a single row instead of failing.
        await _context.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO [Exchanges] ([Name], [ShortName])
SELECT {exchange.Name}, {exchange.ShortName}
WHERE NOT EXISTS (SELECT 1 FROM [Exchanges] WITH (UPDLOCK, HOLDLOCK) WHERE [ShortName] = {exchange.ShortName})", cancellationToken);

        var dbExchange = await _context.Exchanges.FirstAsync(e => e.ShortName == exchange.ShortName, cancellationToken);
        // ShortName is the unique identifier for an exchange and can not be updated / the Exchange would not be found anyways in that case.
        dbExchange.Name = exchange.Name;
        return dbExchange;
    }

    public async Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> GetSecurityFromCacheAsync(int id, CancellationToken cancellationToken)
    {
        return await _cache.GetOrSetAsync(
                Key.FullSecurityKey(id),
                async token => await GetSecurityAsync(id, token),
                tags: [Tag.Security(id)],
                token: cancellationToken
            );
    }

    public async Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> GetSecurityAsync(int id, CancellationToken cancellationToken)
    {
        var dbEntity = await LoadSecurityWithHistoriesAsync(id, cancellationToken);

        // No validation required here - securities are validated on Add / Update.
        return dbEntity?.ToDomainEntity();
    }

    public async Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> GetSecurityAsTotalReturnFromCacheAsync(int id, CancellationToken cancellationToken)
    {
        return await _cache.GetOrSetAsync(
                Key.FullSecurityAsTotalReturnKey(id),
                async token => await GetSecurityAsTotalReturnAsync(id, token),
                tags: [Tag.Security(id)],
                token: cancellationToken
            );
    }

    private async Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> GetSecurityAsTotalReturnAsync(int id, CancellationToken cancellationToken)
    {
        var dbEntity = await LoadSecurityWithHistoriesAsync(id, cancellationToken);
        if (dbEntity == null)
        {
            return null;
        }

        // No validation required here - securities are validated on Add / Update.
        var domainEntity = dbEntity.ToDomainEntity();
        domainEntity.PriceHistoryAsTotalReturns = Application.TotalReturnCalculator.CalculateWithBase100(domainEntity);
        // Only the total-return series is served from this cache entry.
        domainEntity.PriceHistory = [];
        return domainEntity;
    }

    /// <summary>
    /// Read-only load of a security with its histories (each ordered by date), currency and exchange.
    /// Split queries avoid multiplying the history rows in a single joined result.
    /// </summary>
    private Task<PubliclyTradedSecurityBase?> LoadSecurityWithHistoriesAsync(int id, CancellationToken cancellationToken)
        => _context.Set<PubliclyTradedSecurityBase>()
            .AsNoTracking()
            .Include(s => s.PriceHistory.OrderBy(p => p.Date))
            .Include(s => s.DividendPayouts.OrderBy(p => p.PayoutDate))
            .Include(s => s.Splits.OrderBy(p => p.Date))
            .Include(s => s.Currency)
            .Include(s => s.Exchange)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    public async Task<Domain.Securities.Base.PubliclyTradedSecurityBase?> GetSecurityBasicAsync(int id, CancellationToken cancellationToken)
    {
        var result = await _context.Set<PubliclyTradedSecurityBase>()
            .AsNoTracking()
            .Include(s => s.Currency)
            // not sure yet if Exchange should be included here
            .Include(s => s.Exchange)
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (result == null)
        {
            return null;
        }

        return result.ToDomainEntity();
    }

    public async Task<ISecurityRepository.SecuritySymbolAndLastDataPointDate?> GetSecuritySymbolAndPriceHistoryLastDataPointDateAsync(int id)
    {
        var result = await _context.Set<PubliclyTradedSecurityBase>()
            .Where(s => s.Id == id)
            .Select(s => new ISecurityRepository.SecuritySymbolAndLastDataPointDate(s.Symbol, s.PriceHistoryLastDataPointDate))
            .FirstOrDefaultAsync();
        return result;
    }

    public async Task<IEnumerable<Domain.Securities.SearchResult>> SearchSecuritiesAsync(string userQuery, CancellationToken cancellationToken)
    {
        var pattern = $"%{userQuery}%";

        var result = await _context.Set<PubliclyTradedSecurityBase>()
            .Where(s => EF.Functions.Like(s.Name, pattern) || EF.Functions.Like(s.Symbol, pattern))
            .Select(s => new Domain.Securities.SearchResult
            {
                Id = s.Id,
                Name = s.Name,
                Symbol = s.Symbol,
                SecurityType = s.SecurityType,
                Exchange = s.Exchange.Name,
                ExchangeShortName = s.Exchange.ShortName
            })
            .ToListAsync(cancellationToken);

        return result;
    }

    public Task<bool> SecurityExistsAsync(string tickerSymbol)
        => _context.Set<PubliclyTradedSecurityBase>().AnyAsync(s => s.Symbol == tickerSymbol);

    public async Task<Result> UpdateSecurityAsync(Domain.Securities.Base.PubliclyTradedSecurityBase security, CancellationToken cancellationToken, Application.Updates.OutboxProgress? progress = null)
    {
        var invalid = Domain.Securities.SecurityHistoryValidator.GetErrors(security);
        if (invalid.Count > 0)
            return Result.Fail(invalid.Select(error => $"Security with ID {security.Id} was not updated: {error}"));

        // The security row lock serializes this update with data correction approvals of the same security (see SecurityRowLock).
        // It joins the caller's transaction if there is one.
        var ownTransaction = _context.Database.CurrentTransaction is null
            ? await _context.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            if (!await SecurityRowLock.AcquireAsync(_context, security.Id, cancellationToken))
            {
                return Result.Fail($"Security with ID {security.Id} not found.");
            }

            return await UpdateLockedSecurityAsync(security, ownTransaction, cancellationToken, progress);
        }
        finally
        {
            if (ownTransaction is not null)
                await ownTransaction.DisposeAsync();
        }
    }

    private async Task<Result> UpdateLockedSecurityAsync(
        Domain.Securities.Base.PubliclyTradedSecurityBase security,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? ownTransaction,
        CancellationToken cancellationToken,
        Application.Updates.OutboxProgress? progress)
    {
        var dbEntity = await LoadSecurityForUpdateAsync(security.Id, cancellationToken);
        if (dbEntity == null)
        {
            return Result.Fail($"Security with ID {security.Id} not found.");
        }

        try
        {
            // throws before modifying anything if incoming data is inconsistent (e.g. a conflicting split ratio)
            var kind = dbEntity.UpdateFromDomainEntity(security);
            if (kind == SecurityUpdateKind.NoChange)
            {
                return Result.Fail(new Application.Updates.NoNewHistoryError($"Security with ID {security.Id} has no new prices and no new splits; nothing was updated."));
            }

            if (kind == SecurityUpdateKind.Full)
            {
                dbEntity.Exchange = await GetOrUpdateExchangeAsync(security.Exchange, cancellationToken);
            }

            if (progress is not null)
            {
                await AdvanceOutboxCursorAsync(progress, security.Id, cancellationToken);
            }

            // The only save: the security update and the outbox cursor are committed together, or not at all.
            await _context.SaveChangesAsync(cancellationToken);
            if (ownTransaction is not null)
                await ownTransaction.CommitAsync(cancellationToken);
            // Removes all security cache entries (full, total return, basic), as well as cached watchlists that watch this security.
            await cache.RemoveByTagAsync(Tag.Security(security.Id), token: cancellationToken);
            return Result.Ok();
        }
        catch (InvalidOperationException ex)
        {
            DiscardRejectedUpdate();
            _logger.LogError(ex, "Security with ID {SecurityId} was not updated: inconsistent incoming data", security.Id);
            return Result.Fail($"Security with ID {security.Id} was not updated: {ex.Message}");
        }
        catch (DbUpdateException ex)
        {
            DiscardRejectedUpdate();
            _logger.LogError(ex, "Error updating security with ID {SecurityId}", security.Id);
            return Result.Fail($"Error updating security with ID {security.Id}.");
        }
    }

    /// <summary>
    /// Detaches everything a failed update loaded or staged (the merged histories and the outbox cursor), so no part of it can be
    /// persisted by a later SaveChanges on the same context. Today every update runs in its own context (one per HTTP request and one
    /// per automatic update attempt) and nothing is saved after a failure; this keeps a failed update harmless even if that changes.
    /// </summary>
    private void DiscardRejectedUpdate() => _context.ChangeTracker.Clear();

    /// <summary>Tracked load of the security with the histories the update merges into. The currency never changes, so it is not loaded.</summary>
    private Task<PubliclyTradedSecurityBase?> LoadSecurityForUpdateAsync(int id, CancellationToken cancellationToken)
        => _context.Set<PubliclyTradedSecurityBase>()
            .Include(s => s.PriceHistory)
            .Include(s => s.DividendPayouts)
            .Include(s => s.Splits)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

    /// <summary>
    /// Stages the outbox cursor move to this security; it is saved by the caller's SaveChanges together with the security update.
    /// The cursor only moves forward, and a record that no longer exists is ignored.
    /// </summary>
    private async Task AdvanceOutboxCursorAsync(Application.Updates.OutboxProgress progress, int securityId, CancellationToken cancellationToken)
    {
        var entry = await _context.ExchangeTransitionOutbox.FirstOrDefaultAsync(e => e.Id == progress.OutboxId, cancellationToken);
        if (entry is not null && entry.LastProcessedSecurityId < securityId)
            entry.LastProcessedSecurityId = securityId;
    }

    public async Task<IReadOnlyList<int>> GetSecurityIdsOfExchangeAsync(int exchangeId, int afterSecurityId, int take, CancellationToken cancellationToken)
    {
        return await _context.Set<PubliclyTradedSecurityBase>()
            .AsNoTracking()
            .Where(s => s.ExchangeId == exchangeId && s.Id > afterSecurityId)
            .OrderBy(s => s.Id)
            .Take(take)
            .Select(s => s.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<IEnumerable<string>> GetAllSecuritySymbolsAsync()
    {
        return await _context.Set<PubliclyTradedSecurityBase>().Select(x => x.Symbol).ToListAsync();
    }

    
}