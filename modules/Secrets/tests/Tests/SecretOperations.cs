using Elsa.Primitives.Persistence;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Management.List;
using Elsa.Secrets.Management.Revoke;
using Elsa.Secrets.Management.Test;
using Elsa.Secrets.Management.Update;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Secrets.Tests;

/// <summary>The operations only the HTTP API uses, called without HTTP.</summary>
internal sealed class SecretOperations(IServiceProvider services)
{
    public ValueTask<Page<SecretMetadata>> ListAsync(string tenantId, SecretQuery query) => services.GetRequiredService<ListSecrets>().HandleAsync(tenantId, query, default);
    public ValueTask<SecretMetadata> UpdateAsync(string tenantId, string name, string displayName, string? description = null) => services.GetRequiredService<UpdateSecret>().HandleAsync(tenantId, name, displayName, description, default);
    public ValueTask<SecretMetadata?> RevokeAsync(string tenantId, string name) => services.GetRequiredService<RevokeSecret>().HandleAsync(tenantId, name, default);
    public ValueTask<SecretTestResult> TestAsync(string tenantId, string name) => services.GetRequiredService<TestSecret>().HandleAsync(tenantId, name, default);
}
