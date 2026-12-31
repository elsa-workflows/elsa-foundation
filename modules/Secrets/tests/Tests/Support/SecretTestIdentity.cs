using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Secrets.Tests.Support;

/// <summary>One tenant and one declared permission per setup scope.</summary>
internal sealed class SecretTestIdentity : ISecretCaller
{
    private string? _tenant;
    private string? _permission;

    public string? ActorId => _tenant is null ? null : "secrets-setup";

    public static void Register(IServiceCollection services) =>
        services.AddScoped<ISecretCaller, SecretTestIdentity>();

    public static void SignIn(IServiceProvider scope, string tenantId, string permission)
    {
        if (scope.GetRequiredService<ISecretCaller>() is not SecretTestIdentity caller || caller._tenant is not null)
            throw new InvalidOperationException("Each test identity needs its own scope.");

        caller._tenant = tenantId;
        caller._permission = PermissionKey.NormalizeRequirement(permission);
    }

    public Task<OperationAuthorization> AuthorizeIntegrationAsync(string permission, string integrationPermission,
        string tenantId, string normalizedName, CancellationToken cancellationToken) =>
        AuthorizeAsync(integrationPermission, tenantId, normalizedName, cancellationToken);

    public Task<OperationAuthorization> AuthorizeAsync(string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken) =>
        Task.FromResult(_tenant is null ? OperationAuthorization.AuthenticationRequired :
            tenantId == _tenant && permission == _permission ? OperationAuthorization.Granted : OperationAuthorization.Forbidden);
}
