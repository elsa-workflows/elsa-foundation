using Elsa.Secrets.Core;

namespace Elsa.Secrets.Management.Revoke;

internal sealed class RevokeSecret(SecretEditor editor, TimeProvider timeProvider)
{
    public async ValueTask<SecretMetadata?> HandleAsync(string tenantId, string name, CancellationToken cancellationToken)
    {
        var secret = await editor.TryEditAsync(tenantId, name, "revoke", secret =>
        {
            secret.Revoke();
            return ValueTask.CompletedTask;
        }, cancellationToken);
        return secret?.ToMetadata(timeProvider.GetUtcNow());
    }
}
