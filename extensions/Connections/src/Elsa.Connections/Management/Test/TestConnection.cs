using Elsa.Connections.Core;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Persistence;

namespace Elsa.Connections.Management.Test;

internal sealed class TestConnection(
    IConnectionRepository repository,
    IConnectionTypeRegistry types,
    IConnectionResolver resolver,
    IConnectionPermissionGate permissionGate,
    TimeProvider timeProvider)
{
    public async ValueTask<ConnectionTestResult> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        await permissionGate.EnsureTestAsync(tenantId, cancellationToken);

        var document = await repository.FindAsync(tenantId, ConnectionName.Normalize(name), cancellationToken);
        if (document is null)
            return new ConnectionTestResult { Succeeded = false, Message = "Connection not found." };

        var type = types.Find(document.Definition.TypeName);
        if (type is null)
            return new ConnectionTestResult { Succeeded = false, Message = $"Unknown connection type '{document.Definition.TypeName}'." };

        try
        {
            await using var resolved = await resolver.ResolveAsync(new ConnectionResolveRequest
            {
                TenantId = tenantId,
                Name = document.Definition.Name,
                RequiredType = document.Definition.TypeName
            }, cancellationToken);

            var result = await type.TestAsync(resolved, cancellationToken);
            document.State.LastTestedAt = timeProvider.GetUtcNow();
            await repository.SaveAndAdvanceAsync(document, cancellationToken);
            return result;
        }
        catch (ConnectionUnavailableException exception)
        {
            return new ConnectionTestResult { Succeeded = false, Message = exception.Message };
        }
    }
}
