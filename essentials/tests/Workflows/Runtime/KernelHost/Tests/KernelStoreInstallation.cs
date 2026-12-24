using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static class KernelStoreInstallation
{
    /// <summary>Installs the kernel's store in a shell that never starts its runtime. No start is protected.</summary>
    internal static async Task<KernelShellStorage> InstallKernelStoreAsync(this IServiceProvider services, PersistenceScope scope, CancellationToken token)
    {
        var storage = services.GetRequiredService<KernelShellStorage>();
        await storage.ResolveAtomicModeAsync(services.GetRequiredService<IServiceScopeFactory>(), scope, NullLogger.Instance, token);
        await storage.InstallAsync((_, _) => ValueTask.FromResult(false), token);
        return storage;
    }
}
