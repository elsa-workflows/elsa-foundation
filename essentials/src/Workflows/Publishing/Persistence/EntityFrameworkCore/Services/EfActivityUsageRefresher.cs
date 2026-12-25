using Elsa.Activities.Design.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Services;

internal sealed class EfActivityUsageRefresher(IServiceScopeFactory scopeFactory) : IActivityUsageRefresher
{
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateActivityUsageUpdateScope("activity-usage-refresh");
        await scope.ServiceProvider.GetRequiredService<EfActivityDependencyProjectionUpdater>().RefreshAsync(cancellationToken);
    }
}
