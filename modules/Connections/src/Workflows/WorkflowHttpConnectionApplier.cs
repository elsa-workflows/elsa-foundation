using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Connections.Workflows;

internal sealed class WorkflowHttpConnectionApplier(
    IConnectionResolver resolver,
    IEnumerable<IHttpRequestAuthenticator> authenticators,
    IAuthenticationSchemeRegistry schemes) : IWorkflowHttpConnectionApplier
{
    private readonly BoundHttpConnection _connection = new(resolver, authenticators, schemes);

    public ValueTask ApplyAsync(HttpRequestMessage request, string name, string tenantId, IRuntimeSecretMask mask,
        string executionId, CancellationToken cancellationToken) =>
        _connection.ApplyAsync(request, name, ConnectionTypeNames.Http, tenantId, mask, executionId, backgroundJob: true, cancellationToken);
}
