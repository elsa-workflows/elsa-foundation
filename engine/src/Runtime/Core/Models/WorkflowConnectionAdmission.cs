namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// Whether the run a service scope serves may have its host tenant's connections applied (#6396). A connection applicator
/// resolves under the scope's partition, which on an engine shell is the shell's tenant for every run. The host that creates
/// the run's scope closes it for a run of another tenant, and a connection applicator then refuses any connection, however
/// the activity built the reference. A direct Test Run of the shell belongs to the shell's tenant and keeps it open (spec 1261).
/// </summary>
/// <remarks>Scoped: one per run scope. Open unless the host closes it, so a host that does not run installed activities
/// changes nothing. Spec 1260: every refusal for a closed admission carries <see cref="NotAdmittedCode"/> and
/// <see cref="NotAdmittedMessage"/>, whether the host refuses a bound connection input or an applicator refuses a
/// reference.</remarks>
public sealed class WorkflowConnectionAdmission
{
    /// <summary>
    /// The fault code of a connection refused because the run's admission is closed: the run's tenant is not admitted to the
    /// host's connections. It is not a fault of the connection, so it is not <c>ConnectionUnavailable</c>.
    /// </summary>
    public const string NotAdmittedCode = "ConnectionNotAdmitted";

    /// <summary>False when the host applies no connections to this scope's run.</summary>
    public bool Applies { get; private set; } = true;

    private string? _invocationId;

    internal string? InvocationId => Volatile.Read(ref _invocationId);

    internal void BeginInvocation(string invocationId)
    {
        if (Interlocked.CompareExchange(ref _invocationId, invocationId, null) is not null)
            throw new InvalidOperationException("The run scope already has an active invocation.");
    }

    internal void EndInvocation() => Volatile.Write(ref _invocationId, null);

    /// <summary>Closes the scope: no connection is applied to its run.</summary>
    public void Close() => Applies = false;

    /// <summary>
    /// The message of a <see cref="NotAdmittedCode"/> refusal of <paramref name="subject"/>, such as
    /// "The connection 'crm'" or "ReadCustomer's connection input 'connection'".
    /// </summary>
    public static string NotAdmittedMessage(string subject)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return $"{subject} is not applied to this run. The refusal is about the run, not the connection, which was not looked up: " +
            "this host applies its connections only to runs of its own tenant, and this run's tenant is not admitted to them. " +
            "Run the workflow in the host's tenant to use the connection, or run the step without it.";
    }
}
