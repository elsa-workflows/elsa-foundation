using Microsoft.Extensions.DependencyInjection;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;

namespace Elsa.Persistence.Core.Services;

internal sealed class PersistenceOperationScopeFactory(IServiceScopeFactory scopeFactory)
    : IPersistenceOperationScopeFactory
{
    public async ValueTask<PersistenceOperationScope> CreateAsync(
        PersistenceScope persistenceScope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(persistenceScope);
        cancellationToken.ThrowIfCancellationRequested();

        return new PersistenceOperationScope(await scopeFactory.CreateAsyncScopeAsync(persistenceScope));
    }
}
