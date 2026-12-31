namespace Elsa.Secrets.Core.Management.Revoke;

internal sealed class RevokeSecret(SecretEditor editor, TimeProvider timeProvider)
{
    public async Task<SecretMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        var secret = await editor.TryEditAsync(tenantId, name, "revoke", secret =>
        {
            secret.Revoke();
            return Task.CompletedTask;
        }, cancellationToken);
        return secret?.ToMetadata(timeProvider.GetUtcNow());
    }
}
