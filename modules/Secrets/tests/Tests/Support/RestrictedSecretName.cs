using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Secrets.Tests.Support;

internal sealed class RestrictedSecretName : IPermissionResourceHandler
{
    public ValueTask<PermissionEvaluationResult?> EvaluateAsync(
        PermissionEvaluationContext context, CancellationToken cancellationToken = default) =>
        new(context.Resource is SecretsCanaryHost.ActiveName
            ? PermissionEvaluationResult.Denied("This name is restricted.")
            : null);
}
