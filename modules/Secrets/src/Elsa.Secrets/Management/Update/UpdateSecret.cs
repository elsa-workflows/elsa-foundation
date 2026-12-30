using Elsa.Secrets.Core;

namespace Elsa.Secrets.Management.Update;

internal sealed class UpdateSecret(SecretEditor editor, TimeProvider timeProvider)
{
    public async ValueTask<SecretMetadata> HandleAsync(
        string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken)
    {
        var updated = await editor.EditAsync(tenantId, name, "update", secret =>
        {
            secret.DisplayName = displayName?.Trim() ?? secret.DisplayName;
            secret.Description = description ?? secret.Description;
            return ValueTask.CompletedTask;
        }, cancellationToken);
        return updated.ToMetadata(timeProvider.GetUtcNow());
    }
}
