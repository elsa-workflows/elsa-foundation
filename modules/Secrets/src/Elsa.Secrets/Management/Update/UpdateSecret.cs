using Elsa.Secrets.Core;

namespace Elsa.Secrets.Management.Update;

internal sealed class UpdateSecret(SecretEditor editor, SecretModelMapper mapper)
{
    public async ValueTask<SecretMetadata> HandleAsync(string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken) =>
        mapper.Map(await editor.EditAsync(tenantId, name, "update", secret =>
        {
            secret.DisplayName = displayName?.Trim() ?? secret.DisplayName;
            secret.Description = description ?? secret.Description;
            return ValueTask.CompletedTask;
        }, cancellationToken));
}
