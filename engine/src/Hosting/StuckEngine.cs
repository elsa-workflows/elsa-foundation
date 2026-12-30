using CShells.Lifecycle;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Decides what happens to an engine that can't be stopped, for example because an activity blocks its thread.</summary>
/// <remarks>
/// The process ends, so that whatever supervises it starts a healthy one. After a reload a healthy engine is there already, in the
/// shell that replaced this one. The stuck engine then stays behind: its leases expire, and the database refuses what it still saves.
/// </remarks>
internal sealed class StuckEngine(ILogger<StuckEngine> logger, IShell? shell = null, IShellRegistry? registry = null)
{
    public void End(string reason)
    {
        if (shell is null || registry?.GetActive(shell.Descriptor.Name) is not { } active || active.Descriptor.Generation == shell.Descriptor.Generation)
            Environment.FailFast(reason);

        logger.LogCritical("The engine of the replaced shell {ShellName} can't be stopped and stays behind in memory until the host restarts. Its work goes on elsewhere. {Reason}",
            shell!.Descriptor.Name, reason);
    }
}
