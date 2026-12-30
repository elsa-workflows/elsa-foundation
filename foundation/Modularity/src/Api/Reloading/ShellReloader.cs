using CShells.Lifecycle;
using Elsa.Modularity.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace Elsa.Modularity.Api.Reloading;

/// <summary>Reloads the current shell after a feature apply.</summary>
/// <remarks>
/// CShells reports a failed reload (composition, provider build or an initializer threw) as <see cref="ReloadResult.Error"/>
/// rather than throwing, and the previous generation keeps serving. The count stays 0 for that outcome, and the error is
/// logged with its cause so an operator, or a qualification run reading the host log, can see why the apply changed
/// nothing.
/// </remarks>
internal sealed class ShellReloader(IShellRegistry shellRegistry, IShell shell, ILogger<ShellReloader>? logger = null) : IShellReloader
{
    public async Task<int> ReloadAsync(CancellationToken cancellationToken = default)
    {
        var name = shell.Descriptor.Name;
        ReloadResult result;
        try { result = await shellRegistry.ReloadWhenSettledAsync(name, logger, cancellationToken); }
        catch (OperationCanceledException)
        {
            // The features are already saved: say why they are not in effect before the cancellation propagates.
            logger?.LogWarning("Reloading shell {ShellName} was cancelled; the applied features take effect only after a successful reload.", name);
            throw;
        }

        if (result.Error is null) return 1;
        logger?.LogError(result.Error, "Reloading shell {ShellName} failed; the previous generation keeps serving and the applied features take effect only after a successful reload.", name);
        return 0;
    }
}
