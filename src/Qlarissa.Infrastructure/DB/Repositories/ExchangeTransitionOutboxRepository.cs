using Microsoft.EntityFrameworkCore;
using Qlarissa.Application.Repositories;

namespace Qlarissa.Infrastructure.DB.Repositories;

public sealed class ExchangeTransitionOutboxRepository(ApplicationDbContext context) : IExchangeTransitionOutboxRepository
{
    public Task<PendingExchangeTransition?> GetOldestPendingAsync(CancellationToken cancellationToken)
        => context.ExchangeTransitionOutbox
            .AsNoTracking()
            .OrderBy(e => e.Id)
            .Select(e => new PendingExchangeTransition(e.Id, e.ExchangeId, e.Exchange.ShortName, e.LastProcessedSecurityId))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task AdvanceAsync(long id, int securityId, CancellationToken cancellationToken)
        => await context.ExchangeTransitionOutbox
            .Where(e => e.Id == id && e.LastProcessedSecurityId < securityId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.LastProcessedSecurityId, securityId), cancellationToken);

    public async Task CompleteAsync(long id, CancellationToken cancellationToken)
        => await context.ExchangeTransitionOutbox.Where(e => e.Id == id).ExecuteDeleteAsync(cancellationToken);
}
