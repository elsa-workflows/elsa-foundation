using Elsa.Activities.Http.Connections;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Connections.Workflows;

/// <summary>
/// Resolves the bound http connection for the execution partition and applies its authenticator.
/// Revealed credentials are registered with <see cref="IRuntimeSecretMask"/>.
/// </summary>
internal sealed class HttpConnectionApplicator(
    IConnectionResolver resolver,
    IEnumerable<IHttpRequestAuthenticator> authenticators,
    IAuthenticationSchemeRegistry schemes,
    IWorkflowExecutionPartitionAccessor partitionAccessor,
    IRuntimeSecretMask secretMask,
    WorkflowConnectionAdmission? admission = null,
    [FromKeyedServices(typeof(WorkflowConnectionAdmission))]
    Func<WorkflowConnectionAdmission, string?>? readInvocation = null) : IHttpConnectionApplicator
{
    private readonly BoundHttpConnection _connection = new(resolver, authenticators, schemes);

    public async ValueTask ApplyAsync(
        HttpRequestMessage request,
        ConnectionReference? connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (connection is null)
            return;
        if (string.IsNullOrWhiteSpace(connection.Name))
        {
            throw new ConnectionUnavailableException(
                "connection",
                ConnectionFaultCodes.Unavailable,
                "A bound connection reference has no name.");
        }
        // #6396: the partition is the shell's tenant for every run on a kernel shell. The host closes the admission for a run
        // of another tenant, so that run gets no connection of the host's tenant; a Test Run of the shell is not one (spec 1261).
        // Spec 1260: refused with its own code before anything is resolved, so it never reads as a missing or broken connection.
        if (admission is { Applies: false })
        {
            throw new ConnectionUnavailableException(
                connection.Name,
                ConnectionFaultCodes.NotAdmitted,
                WorkflowConnectionAdmission.NotAdmittedMessage($"The connection '{connection.Name}'"));
        }

        var invocationId = admission is null ? null : readInvocation?.Invoke(admission);
        if (string.IsNullOrEmpty(invocationId))
        {
            throw new ConnectionUnavailableException(connection.Name, ConnectionFaultCodes.NotAdmitted,
                "A bound HTTP connection requires an active workflow invocation in the current scope.");
        }

        await _connection.ApplyAsync(request, connection.Name, connection.Type ?? ConnectionTypeNames.Http,
            partitionAccessor.Current.Value, secretMask, invocationId, actorJob: false, cancellationToken);
    }
}
