using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Management.List;
using Elsa.Connections.Core.Management.Revoke;
using Elsa.Connections.Core.Management.Test;
using Elsa.Connections.Core.Management.Update;
using Elsa.Connections.Core.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Connections.Tests;

/// <summary>The operations only the HTTP API uses, called without HTTP.</summary>
internal sealed class ConnectionOperations(IServiceProvider services)
{
    public Task<IReadOnlyList<ConnectionMetadata>> ListAsync(string tenantId, ConnectionQuery? query = null) => services.GetRequiredService<ListConnections>().HandleAsync(tenantId, query, default);
    public Task<ConnectionMetadata?> UpdateAsync(string tenantId, string name, UpdateConnectionRequest request, CancellationToken cancellationToken = default) => services.GetRequiredService<UpdateConnection>().HandleAsync(tenantId, name, request, cancellationToken);
    public Task<ConnectionTestResult> TestAsync(string tenantId, string name) => services.GetRequiredService<TestConnection>().HandleAsync(tenantId, name, default);
    public Task<ConnectionMetadata?> RevokeAsync(string tenantId, string name) => services.GetRequiredService<RevokeConnection>().HandleAsync(tenantId, name, default);
}
