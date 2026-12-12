using System.Collections.Concurrent;

namespace Qlarissa.Application.Updates;

/// <summary>In-process (single backend instance) mutual exclusion per security, shared by manual, periodic and outbox updates.</summary>
public interface ISecurityUpdateLock
{
    Task<IDisposable> AcquireAsync(int securityId, CancellationToken cancellationToken);
}

public sealed class SecurityUpdateLock : ISecurityUpdateLock
{
    // One semaphore per security id ever updated; bounded by the number of securities.
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _locks = new();

    public async Task<IDisposable> AcquireAsync(int securityId, CancellationToken cancellationToken)
    {
        var semaphore = _locks.GetOrAdd(securityId, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken);
        return new Releaser(semaphore);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? _semaphore = semaphore;

        public void Dispose() => Interlocked.Exchange(ref _semaphore, null)?.Release();
    }
}
