using Microsoft.Extensions.DependencyInjection;
using Qlarissa.Application.Interfaces;
using Qlarissa.Application.Repositories;
using Qlarissa.Application.Updates;

namespace Qlarissa.Infrastructure;

/// <summary>Backs each <see cref="IUpdateScope"/> with a standard DI scope.</summary>
public sealed class ServiceUpdateScopeFactory(IServiceScopeFactory scopes) : IUpdateScopeFactory
{
    public IUpdateScope CreateScope() => new Scope(scopes.CreateAsyncScope());

    private sealed class Scope(AsyncServiceScope scope) : IUpdateScope
    {
        public ISecurityManager Manager => scope.ServiceProvider.GetRequiredService<ISecurityManager>();
        public ISecurityRepository Securities => scope.ServiceProvider.GetRequiredService<ISecurityRepository>();
        public IExchangeRepository Exchanges => scope.ServiceProvider.GetRequiredService<IExchangeRepository>();
        public IExchangeTransitionOutboxRepository Outbox => scope.ServiceProvider.GetRequiredService<IExchangeTransitionOutboxRepository>();
        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}