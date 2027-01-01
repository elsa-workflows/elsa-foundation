namespace Elsa.Secrets.Core.Management.Update;

internal sealed class UpdateSecret(SecretEditor editor, TimeProvider timeProvider)
{
    public async Task<SecretMetadata> HandleAsync(
        string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken)
    {
        var updated = await editor.EditAsync(tenantId, name, "update", record =>
        {
            var secret = record.Secret;
            secret.DisplayName = displayName?.Trim() ?? secret.DisplayName;
            secret.Description = description ?? secret.Description;
            return Task.CompletedTask;
        }, cancellationToken);
        return updated.ToMetadata(timeProvider.GetUtcNow());
    }
}
