using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Management.List;
using Elsa.Connections.Management.Revoke;
using Elsa.Connections.Management.Test;
using Elsa.Connections.Management.Update;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Connections.Tests;

/// <summary>The operations only the HTTP API uses, called without HTTP.</summary>
internal sealed class ConnectionOperations(IServiceProvider services)
{
    public ValueTask<IReadOnlyList<ConnectionMetadata>> ListAsync(string tenantId, ConnectionQuery? query = null) => services.GetRequiredService<ListConnections>().HandleAsync(tenantId, query, default);
    public ValueTask<ConnectionMetadata?> UpdateAsync(string tenantId, string name, UpdateConnectionRequest request, CancellationToken cancellationToken = default) => services.GetRequiredService<UpdateConnection>().HandleAsync(tenantId, name, request, cancellationToken);
    public ValueTask<ConnectionTestResult> TestAsync(string tenantId, string name) => services.GetRequiredService<TestConnection>().HandleAsync(tenantId, name, default);
    public ValueTask<ConnectionMetadata?> RevokeAsync(string tenantId, string name) => services.GetRequiredService<RevokeConnection>().HandleAsync(tenantId, name, default);
}
