using Microsoft.EntityFrameworkCore;
using Qlarissa.Application.Repositories;
using Qlarissa.Domain.Securities;

namespace Qlarissa.Infrastructure.DB.Repositories;

public sealed class ExchangeRepository(ApplicationDbContext context) : IExchangeRepository
{
    private readonly ApplicationDbContext _context = context;

    public async Task<RecordObservationOutcome> RecordMarketStateAsync(
        string exchangeShortName,
        MarketState state,
        DateTime observedAtUtc,
        int maxObservations,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxObservations, 1);

        await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        // The update lock on the exchange row serializes every writer of this exchange until commit,
        // so compare-then-insert and pruning cannot interleave with another poller.
        var exchangeId = (await _context.Database
            .SqlQuery<int>($"SELECT [Id] AS [Value] FROM [Exchanges] WITH (UPDLOCK, ROWLOCK) WHERE [ShortName] = {exchangeShortName}")
            .ToListAsync(cancellationToken))
            .Select(id => (int?)id)
            .FirstOrDefault();
        if (exchangeId is null)
            return RecordObservationOutcome.UnknownExchange;

        var latest = await _context.ExchangeHistories
            .AsNoTracking()
            .Where(h => h.ExchangeId == exchangeId)
            .OrderByDescending(h => h.ObservedAtUtc).ThenByDescending(h => h.Id)
            .Select(h => new { h.State, h.ObservedAtUtc })
            .FirstOrDefaultAsync(cancellationToken);

        if (latest is not null && latest.State == state)
            return RecordObservationOutcome.Unchanged;
        if (latest is not null && observedAtUtc < latest.ObservedAtUtc)
            return RecordObservationOutcome.Stale;

        _context.ExchangeHistories.Add(new Entities.ExchangeHistory
        {
            ExchangeId = exchangeId.Value,
            State = state,
            ObservedAtUtc = observedAtUtc
        });
        // No event for an unknown prior state or for entering REGULAR; the record shares this transaction, so a rollback drops it too.
        if (latest is not null && latest.State == MarketState.Regular && state != MarketState.Regular)
        {
            _context.ExchangeTransitionOutbox.Add(new Entities.ExchangeTransitionOutboxEntry
            {
                ExchangeId = exchangeId.Value,
                ObservedAtUtc = observedAtUtc,
                CreatedAtUtc = DateTime.UtcNow
            });
        }
        await _context.SaveChangesAsync(cancellationToken);

        var excess = await _context.ExchangeHistories.CountAsync(h => h.ExchangeId == exchangeId, cancellationToken) - maxObservations;
        if (excess > 0)
        {
            var oldest = _context.ExchangeHistories
                .Where(h => h.ExchangeId == exchangeId)
                .OrderBy(h => h.ObservedAtUtc).ThenBy(h => h.Id)
                .Take(excess)
                .Select(h => h.Id);
            await _context.ExchangeHistories
                .Where(h => oldest.Contains(h.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return RecordObservationOutcome.Recorded;
    }

    public async Task<IReadOnlyList<ExchangeStateSummary>> GetStateSummariesAsync(DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        var exchanges = await _context.Exchanges
            .AsNoTracking()
            .Where(e => _context.Set<Entities.Base.PubliclyTradedSecurityBase>().Any(s => s.ExchangeId == e.Id))
            .Select(e => new { e.Id, e.ShortName })
            .ToListAsync(cancellationToken);
        var ids = exchanges.Select(e => e.Id).ToList();

        // Rows after the cutoff are few (only state changes are stored), so they are read directly.
        var windowRows = await _context.ExchangeHistories
            .AsNoTracking()
            .Where(h => ids.Contains(h.ExchangeId) && h.ObservedAtUtc > cutoffUtc)
            .Select(h => new { h.ExchangeId, h.State, h.ObservedAtUtc, h.Id })
            .ToListAsync(cancellationToken);

        var baselines = new Dictionary<int, MarketState>();
        foreach (var id in ids)
        {
            var baseline = await _context.ExchangeHistories
                .AsNoTracking()
                .Where(h => h.ExchangeId == id && h.ObservedAtUtc <= cutoffUtc)
                .OrderByDescending(h => h.ObservedAtUtc).ThenByDescending(h => h.Id)
                .Select(h => (MarketState?)h.State)
                .FirstOrDefaultAsync(cancellationToken);
            if (baseline is not null)
                baselines[id] = baseline.Value;
        }

        return exchanges.Select(e =>
        {
            var rows = windowRows.Where(r => r.ExchangeId == e.Id).OrderBy(r => r.ObservedAtUtc).ThenBy(r => r.Id).ToList();
            MarketState? baseline = baselines.TryGetValue(e.Id, out var b) ? b : null;
            MarketState? latest = rows.Count > 0 ? rows[^1].State : baseline;
            return new ExchangeStateSummary(e.Id, e.ShortName, baseline, rows.Any(r => r.State != MarketState.Regular), latest);
        }).ToList();
    }

    public async Task<IReadOnlyList<ExchangeMarketObservation>?> GetRecentMarketStatesAsync(
        string exchangeShortName,
        int count,
        CancellationToken cancellationToken)
    {
        var exchangeId = await _context.Exchanges
            .AsNoTracking()
            .Where(e => e.ShortName == exchangeShortName)
            .Select(e => (int?)e.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (exchangeId is null)
            return null;

        var rows = await _context.ExchangeHistories
            .AsNoTracking()
            .Where(h => h.ExchangeId == exchangeId)
            .OrderByDescending(h => h.ObservedAtUtc).ThenByDescending(h => h.Id)
            .Take(count)
            .Select(h => new { h.Id, h.State, h.ObservedAtUtc })
            .ToListAsync(cancellationToken);
        return rows.Select(h => new ExchangeMarketObservation
        {
            Id = h.Id,
            ExchangeShortName = exchangeShortName,
            State = h.State,
            ObservedAtUtc = DateTime.SpecifyKind(h.ObservedAtUtc, DateTimeKind.Utc)
        }).ToList();
    }
}
