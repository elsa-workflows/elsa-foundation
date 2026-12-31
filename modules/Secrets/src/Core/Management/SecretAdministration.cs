using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management.List;

namespace Elsa.Secrets.Core.Management;

public static class SecretAdministration
{
    public const string ReadPermission = SecretInventoryScope.ReadPermission;
    public const string WritePermission = "secrets:write";
    public const string RotatePermission = "secrets:update-value";
    public const string TestPermission = "secrets:test";
    public const string DeletePermission = "secrets:delete";
}

// Keep submitted values and configuration keys inside Secrets. Only pass the canonical resource to the host.
internal sealed class SecretPermissionPolicy(ISecretNameValidator names, SecretInventoryScope inventory, ISecretCaller? caller, string? integrationPermission = null)
{
    public async Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, SecretQuery query, CancellationToken cancellationToken)
    {
        var access = await DecideAsync(permission, tenantId, null, cancellationToken);
        return access.IsGranted() && !inventory.CanBrowse ? OperationAuthorization.Forbidden : access;
    }

    public async Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, CreateSecretRequest request, CancellationToken cancellationToken)
    {
        var creation = await AuthorizeAsync(permission, tenantId, request.Name, cancellationToken);
        if (!creation.IsGranted() || request.PendingWrite is not { } write)
            return creation;

        // Issuing a temporary exchange authorizes its exact cleanup and result as part of this operation.
        var cleanup = await AuthorizeAsync(SecretAdministration.DeletePermission, tenantId, request.Name, cancellationToken);
        if (!cleanup.IsGranted())
            return cleanup;

        var resultPermission = write.TargetId is null ? SecretAdministration.WritePermission : SecretAdministration.RotatePermission;
        return await AuthorizeAsync(resultPermission, tenantId, write.TargetName, cancellationToken);
    }

    public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string name, CancellationToken cancellationToken) =>
        DecideAsync(permission, tenantId, names.Normalize(name ?? string.Empty), cancellationToken);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string name, string? displayName, string? description, CancellationToken cancellationToken) =>
        AuthorizeAsync(permission, tenantId, name, cancellationToken);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string name, RotateSecretRequest request, CancellationToken cancellationToken) =>
        AuthorizeAsync(permission, tenantId, name, cancellationToken);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string name, string? expectedOwnerId, CancellationToken cancellationToken) =>
        AuthorizeAsync(permission, tenantId, name, cancellationToken);

    private Task<OperationAuthorization> DecideAsync(string permission, string tenantId, string? resource, CancellationToken cancellationToken)
    {
        if (caller is null)
            return Task.FromResult(OperationAuthorization.AuthenticationRequired);
        if (string.IsNullOrWhiteSpace(tenantId))
            return Task.FromResult(OperationAuthorization.Forbidden);

        var required = PermissionKey.NormalizeRequirement(permission);
        if (integrationPermission is null)
            return caller.AuthorizeAsync(required, tenantId, resource, cancellationToken);

        // A registered integration can act on its named credential, never on a tenant inventory.
        return resource is null
            ? Task.FromResult(OperationAuthorization.Forbidden)
            : caller.AuthorizeIntegrationAsync(required, integrationPermission, tenantId, resource, cancellationToken);
    }
}
