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
