using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Services;

/// <summary>Opens a scope of its own that may update the usage information of all tenants, whatever scope the caller is in.</summary>
internal static class ActivityUsageUpdateScope
{
    public static AsyncServiceScope CreateActivityUsageUpdateScope(this IServiceScopeFactory scopeFactory, string purpose)
    {
        var scope = scopeFactory.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(PersistenceAccessContext.PrivilegedAcrossScopes(new(purpose)));
        return scope;
    }
}
