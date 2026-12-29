using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Tests.Fixtures;

/// <summary>The catalog source of a host with the given activities installed.</summary>
public sealed class RegisteredCatalog : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly AsyncServiceScope _scope;

    private RegisteredCatalog(ServiceProvider services)
    {
        _services = services;
        _scope = services.CreateAsyncScope();
        Source = new(Options.Create(new ClrReconciliationOptions()), _scope.ServiceProvider.GetRequiredService<IActivityRegistry>());
    }

    public ClrActivityReconciliationSource Source { get; }

    public static RegisteredCatalog Create(Action<IServiceCollection> install)
    {
        var services = new ServiceCollection();
        install(services);
        return new(services.BuildServiceProvider());
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }
}
