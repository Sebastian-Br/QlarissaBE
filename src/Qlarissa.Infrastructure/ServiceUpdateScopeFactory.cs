using Microsoft.Extensions.DependencyInjection;
using Qlarissa.Application.Repositories;

namespace Qlarissa.Infrastructure;

public sealed class ServiceUpdateScopeFactory(IServiceScopeFactory scopeFactory) : IUpdateScopeFactory
{
    public IUpdateScope CreateScope() => new ServiceUpdateScope(scopeFactory.CreateAsyncScope());

    private sealed class ServiceUpdateScope(AsyncServiceScope scope) : IUpdateScope
    {
        public Application.Interfaces.ISecurityManager SecurityManager => scope.ServiceProvider.GetRequiredService<Application.Interfaces.ISecurityManager>();
        public ISecurityRepository Securities => scope.ServiceProvider.GetRequiredService<ISecurityRepository>();
        public IExchangeRepository Exchanges => scope.ServiceProvider.GetRequiredService<IExchangeRepository>();
        public IExchangeTransitionOutboxRepository Outbox => scope.ServiceProvider.GetRequiredService<IExchangeTransitionOutboxRepository>();

        public ValueTask DisposeAsync() => scope.DisposeAsync();
    }
}
