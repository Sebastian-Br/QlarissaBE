using Microsoft.EntityFrameworkCore;
using Qlarissa.Infrastructure.DB.Entities.Base;

namespace Qlarissa.Infrastructure.DB.Repositories;

/// <summary>
/// Serializes writers of one security's stored histories: the automatic update of a security and the approval of a data
/// correction both take an update lock on the security's row inside their transaction before they read the histories they
/// change. The second writer waits until the first one committed and then reads the committed data, so neither overwrites
/// the other's changes (for example, an update that rescales the history for a new split while a correction is applied).
/// </summary>
internal static class SecurityRowLock
{
    /// <summary>Takes the lock, held until the current transaction ends; false if the security does not exist.</summary>
    public static async Task<bool> AcquireAsync(ApplicationDbContext context, int securityId, CancellationToken cancellationToken)
    {
        if (context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The security row lock can only be taken inside a transaction.");

        var tableName = context.Model.FindEntityType(typeof(SecurityBase))!.GetTableName();
        var lockedIds = await context.Database
            .SqlQueryRaw<int>($"SELECT [Id] AS [Value] FROM [{tableName}] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {{0}}", securityId)
            .ToListAsync(cancellationToken);
        return lockedIds.Count > 0;
    }
}
