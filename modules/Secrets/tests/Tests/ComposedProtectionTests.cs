using System.Security.Claims;
using System.Net;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class ComposedProtectionTests
{
    private const string Tenant = SecretsCanaryHost.AlphaTenant;
    private const string Active = SecretsCanaryHost.ActiveName;
    private const string Item = "/secrets/" + Active;

    [Theory]
    [InlineData("POST", "/secrets", "write", """{"name":"New.Secret","value":"sample"}""", "new.secret")]
    [InlineData("GET", Item, "read", null, Active)]
    [InlineData("GET", "/secrets", "read", null, null)]
    [InlineData("POST", "/secrets/picker", "read", "{}", null)]
    [InlineData("POST", Item + "/rotate", "update-value", """{"value":"sample"}""", Active)]
    [InlineData("PUT", Item, "write", """{"displayName":"Changed"}""", Active)]
    [InlineData("POST", Item + "/revoke", "delete", null, Active)]
    [InlineData("POST", Item + "/test", "test", null, Active)]
    [InlineData("DELETE", Item, "delete", null, Active)]
    public async Task The_service_can_refuse_a_request_that_passed_the_endpoint_check(
        string method, string path, string permission, string? body, string? resource)
    {
        var policy = new Observation();
        await using var host = await SecretsCanaryHost.StartMigratedAsync(services =>
            services.AddSingleton<IPermissionResourceHandler>(policy));
        await using var scope = host.Services.CreateAsyncScope();
        var records = scope.ServiceProvider.GetRequiredService<ISecretRecordStore>();
        var before = await records.FindWithRevisionAsync(Tenant, resource ?? Active);
        using var response = await host.SendAsync(new HttpMethod(method), path, permission, body);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var endpoint = Assert.Single(policy.Entries, entry => entry.Resource is HttpContext);
        var operation = Assert.Single(policy.Entries, entry => entry.Resource is not HttpContext);
        Assert.Equal(PermissionKey.Normalize("secrets:" + permission), endpoint.Permission);
        Assert.Equal(endpoint.Permission, operation.Permission);
        Assert.Equal(Tenant, operation.TenantId);
        Assert.Equal(resource, operation.Resource);
        Assert.DoesNotContain("sample", await response.Content.ReadAsStringAsync());
        var after = await records.FindWithRevisionAsync(Tenant, resource ?? Active);
        Assert.Equal(before?.Revision, after?.Revision);

        policy.Entries.Clear();
        policy.Refuse = false;
        using var granted = await host.SendAsync(new HttpMethod(method), path, permission, body);
        Assert.True(granted.IsSuccessStatusCode, granted.StatusCode.ToString());
        var allowedWeb = Assert.Single(policy.Entries, entry => entry.Resource is HttpContext);
        var allowedOperation = Assert.Single(policy.Entries, entry => entry.Resource is not HttpContext);
        Assert.Equal(endpoint.Permission, allowedWeb.Permission);
        Assert.Equal(operation.Permission, allowedOperation.Permission);
        Assert.Equal(Tenant, allowedOperation.TenantId);
        Assert.Equal(resource, allowedOperation.Resource);
        var saved = await records.FindWithRevisionAsync(Tenant, resource ?? Active);
        var writes = permission is "write" or "update-value" or "delete";
        Assert.Equal(writes, saved?.Revision != before?.Revision);
    }

    [Fact]
    public async Task A_web_scope_without_a_request_cannot_invoke_the_service_directly()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var service = Assert.Single(scope.ServiceProvider.GetServices<ISecretAdministration>());
        Assert.Null(scope.ServiceProvider.GetService<ISecretOperations>());
        Assert.False(await service.Can.FindAsync(Tenant, Active));
        await Assert.ThrowsAsync<AuthenticationRequiredException>(() => service.FindAsync(Tenant, Active));
    }

    [Fact]
    public async Task The_caller_can_read_only_its_own_tenant_even_with_a_wildcard_grant()
    {
        await using var host = await SecretsCanaryHost.StartMigratedAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var service = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();
        var original = context.HttpContext;
        try
        {
            context.HttpContext = new DefaultHttpContext
            {
                RequestServices = scope.ServiceProvider,
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(IdentityClaimTypes.Normalized, "v1"),
                    new Claim(IdentityClaimTypes.Provider, "secrets-canary"),
                    new Claim(IdentityClaimTypes.TenantId, Tenant),
                    new Claim(IdentityClaimTypes.Permission, PermissionKey.Wildcard)
                ], "secrets-canary"))
            };
            Assert.NotNull(await service.FindAsync(Tenant, Active));
            Assert.False(await service.Can.FindAsync(SecretsCanaryHost.BetaTenant, Active));
            await Assert.ThrowsAsync<PermissionDeniedException>(() => service.FindAsync(SecretsCanaryHost.BetaTenant, Active));
            var rotate = await service.Try.RotateAsync(SecretsCanaryHost.BetaTenant, Active, new RotateSecretRequest { Value = "sample" });
            Assert.Equal(OperationAuthorization.Forbidden, rotate.Status);
        }
        finally
        {
            context.HttpContext = original;
        }
    }

    private sealed class Observation : IPermissionResourceHandler
    {
        public List<PermissionEvaluationContext> Entries { get; } = [];
        public bool Refuse { get; set; } = true;

        // This fixture refuses the entire permission after the web layer. It never filters a subset.
        public bool MayRestrictIndividualResources(string permission) => false;

        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default)
        {
            Entries.Add(context);
            return ValueTask.FromResult<PermissionEvaluationResult?>(context.Resource is HttpContext || !Refuse
                ? null : PermissionEvaluationResult.Denied("Application operation refused."));
        }
    }
}
