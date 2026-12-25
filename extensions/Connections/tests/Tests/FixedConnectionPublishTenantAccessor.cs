using Elsa.Connections.Design;

namespace Elsa.Connections.Tests;

internal sealed class FixedConnectionPublishTenantAccessor(string? tenantId) : IConnectionPublishTenantAccessor
{
    public string? TenantId => tenantId;
}
