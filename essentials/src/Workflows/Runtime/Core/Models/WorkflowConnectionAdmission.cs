namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Whether the run a service scope serves may have its host tenant's connections applied (#6396). A connection applicator
/// resolves under the scope's partition, which on a kernel shell is the shell's tenant for every run. The host that creates
/// the run's scope closes it for a run of another tenant, and a connection applicator then refuses any connection, however
/// the activity built the reference. A direct Test Run of the shell belongs to the shell's tenant and keeps it open (spec 1261).
/// </summary>
/// <remarks>Scoped: one per run scope. Open unless the host closes it, so a host that does not run installed activities
/// changes nothing.</remarks>
public sealed class WorkflowConnectionAdmission
{
    /// <summary>False when the host applies no connections to this scope's run.</summary>
    public bool Applies { get; private set; } = true;

    /// <summary>Closes the scope: no connection is applied to its run.</summary>
    public void Close() => Applies = false;
}
