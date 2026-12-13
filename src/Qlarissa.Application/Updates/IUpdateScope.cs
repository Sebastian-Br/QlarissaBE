using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Repositories;

namespace Qlarissa.Application.Updates;

/// <summary>The services of one unit of automatic-update work, all sharing one DI scope (and thus one DbContext).</summary>
public interface IUpdateScope : IAsyncDisposable
{
    ISecurityManager Manager { get; }
    ISecurityRepository Securities { get; }
    IExchangeRepository Exchanges { get; }
    IExchangeTransitionOutboxRepository Outbox { get; }
}

/// <summary>Creates a fresh <see cref="IUpdateScope"/> per unit of work so a scoped DbContext is never shared across work items.</summary>
public interface IUpdateScopeFactory
{
    IUpdateScope CreateScope();
}