using Elsa.Decisions.Core;
using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Decisions.Design;

internal sealed class DecisionEntryPolicy(IDecisionAccessPolicy policy)
{
    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, CancellationToken cancellationToken) =>
        DecideAsync(caller, null, cancellationToken, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, CancellationToken cancellationToken) =>
        permission is DecisionPermissions.Test or DecisionPermissions.History
            ? DecideAsync(caller, id, cancellationToken, permission, DecisionPermissions.Read)
            : DecideAsync(caller, id, cancellationToken, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string? id, SaveDecisionRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, ValidateDecisionRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, PublishDecisionRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission, DecisionPermissions.Read);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, DecisionLifecycleRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, DecisionVersionReference version, CancellationToken cancellationToken) =>
        DecideAsync(caller, version.DecisionId, cancellationToken, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, CloneDecisionRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission, DecisionPermissions.Read, DecisionPermissions.Source);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, EvaluateDecisionRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, string? versionId, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, DecisionPermissions.Read, permission);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, string? caseId, SaveDecisionCaseRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission, DecisionPermissions.Manage);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, string caseId, string operationId, string expectedRevision, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission, DecisionPermissions.Manage);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, string id, TestDecisionRequest request, CancellationToken cancellationToken) =>
        DecideAsync(caller, id, cancellationToken, permission, DecisionPermissions.Read);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, DecisionTestRunReference run, CancellationToken cancellationToken) =>
        DecideAsync(caller, run.DecisionId, cancellationToken, permission, DecisionPermissions.Read);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, DecisionCaller caller, DecisionTestRunReference run, string operationId, CancellationToken cancellationToken) =>
        DecideAsync(caller, run.DecisionId, cancellationToken, permission, DecisionPermissions.Manage);

    private async Task<OperationAuthorization> DecideAsync(DecisionCaller caller, string? resource,
        CancellationToken cancellationToken, params string[] permissions)
    {
        foreach (var permission in permissions)
        {
            if (!await policy.IsAllowedAsync(caller, permission, resource, cancellationToken))
                return OperationAuthorization.Forbidden;
        }

        return OperationAuthorization.Granted;
    }
}
