using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Workflows.Engine.Hosting.Tests;

internal sealed class DecisionPermissionRecorder : IPermissionAuthorizationService
{
    public string? RefusedPermission { get; set; }
    public List<(PermissionEvaluationContext Context, CancellationToken Token)> Checks { get; } = [];

    public ValueTask<PermissionEvaluationResult> AuthorizeAsync(
        PermissionEvaluationContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Checks.Add((context, cancellationToken));
        return ValueTask.FromResult(context.Permission == RefusedPermission
            ? PermissionEvaluationResult.Denied()
            : PermissionEvaluationResult.Success);
    }
}
