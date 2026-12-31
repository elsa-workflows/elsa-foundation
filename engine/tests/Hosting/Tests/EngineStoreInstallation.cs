using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Workflows.Engine.Hosting.Tests;

internal static class EngineStoreInstallation
{
    /// <summary>Installs the engine's store in a shell that never starts its runtime. No start is protected.</summary>
    internal static async Task<EngineShellStorage> InstallEngineStoreAsync(this IServiceProvider services, PersistenceScope scope, CancellationToken token)
    {
        var storage = services.GetRequiredService<EngineShellStorage>();
        await storage.ResolveAtomicModeAsync(services.GetRequiredService<IServiceScopeFactory>(), scope, NullLogger.Instance, token);
        await storage.InstallAsync((_, _) => ValueTask.FromResult(false), token);
        return storage;
    }
}
