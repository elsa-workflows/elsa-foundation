using CShells.Lifecycle;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Decides what happens to an engine that can't be stopped, for example because an activity blocks its thread.</summary>
/// <remarks>
/// The process ends, so that whatever supervises it starts a healthy one. Around a reload a healthy engine is there already, in the
/// generation of the shell that serves. The stuck engine then stays behind: its leases expire, and the database refuses what it still saves.
/// </remarks>
internal sealed class StuckEngine(ILogger<StuckEngine> logger, IShell? shell = null, IShellRegistry? registry = null)
{
    public void End(string reason)
    {
        if (shell is not null && registry?.GetActive(shell.Descriptor.Name) is { } active && active.Descriptor.Generation != shell.Descriptor.Generation)
            logger.LogCritical("The engine of generation {Generation} of shell {ShellName} can't be stopped and stays behind in memory. Generation {ActiveGeneration} serves the shell. {Reason}",
                shell.Descriptor.Generation, shell.Descriptor.Name, active.Descriptor.Generation, reason);
        else
            Environment.FailFast(reason);
    }
}
