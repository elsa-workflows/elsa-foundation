using System.Security.Claims;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Engine.Hosting.Testing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class DecisionWorkflowDisclosureTests
{
    private const string Tenant = "tenant";
    private const string PublishingRead = "workflows/publishing:read";
    private const string InspectValues = "workflows/activity-executions:inspect-values";
    private const string ResolvePayloads = "workflows/activity-executions:resolve-value-payloads";

    [Theory]
    [InlineData(PublishingRead, false, DecisionPermissions.Read, DecisionPermissions.Source)]
    [InlineData(PublishingRead, true, DecisionPermissions.Read, DecisionPermissions.Source, DecisionPermissions.SensitiveValues)]
    [InlineData(InspectValues, false, DecisionPermissions.Read)]
    [InlineData(ResolvePayloads, true, DecisionPermissions.Read, DecisionPermissions.SensitiveValues)]
    public async Task Direct_and_endpoint_permissions_require_the_same_decision_grants(
        string permission, bool protectedInput, params string[] requiredGrants)
    {
        var decision = protectedInput
            ? MappingDecisionBindingsTests.ProtectedDecision()
            : MappingDecisionBindingsTests.AuthorizedDecision(Tenant);
        var executable = Compiled.Executable(decision);
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var authorization = new DecisionAuthorization();
        var services = new ServiceCollection().AddPersistenceCore(Tenant)
            .AddSingleton<IWorkflowExecutableStore>(store)
            .AddSingleton<IPermissionAuthorizationService>(authorization);
        new DecisionsWorkflowsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IPermissionResourceHandler>();
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(IdentityClaimTypes.TenantId, Tenant)]));
        object resource = permission == PublishingRead
            ? new WorkflowArtifactClosure(1, executable.Identity.ArtifactId, [executable], [])
            : new WorkflowExecutionState("run", executable.Identity, WorkflowExecutionStatus.Running, null,
                DateTimeOffset.UnixEpoch, null, null, null, null, null, Tenant, new Dictionary<string, string>());

        var endpointPermission = Assert.Single(PermissionPolicyDescriptor.Single(permission).Permissions);

        foreach (var key in new[] { permission, endpointPermission })
        {
            Assert.True(handler.MayRestrictIndividualResources(key));
            var context = new PermissionEvaluationContext(principal, key, Tenant, resource);
            authorization.Requests.Clear();
            authorization.RefusedPermission = requiredGrants[^1];
            var denied = await handler.EvaluateAsync(context);
            Assert.NotNull(denied);
            Assert.False(denied.Succeeded);
            Assert.Equal(requiredGrants, authorization.Requests.Select(request => request.Permission));
            Assert.All(authorization.Requests, request =>
            {
                Assert.Equal(Tenant, request.TenantId);
                Assert.Equal("asset", request.Resource);
            });

            // Decision access never grants the workflow permission. The workflow evaluator still decides.
            authorization.Requests.Clear();
            authorization.RefusedPermission = null;
            Assert.Null(await handler.EvaluateAsync(context));
            Assert.Equal(requiredGrants, authorization.Requests.Select(request => request.Permission));
        }
    }

    [Theory]
    [InlineData("workflows/design:read")]
    [InlineData("workflows/publishing:manage")]
    [InlineData("workflows/activity-executions:read")]
    [InlineData("secrets:read")]
    public async Task The_decision_handler_leaves_unrelated_collections_to_their_own_policies(string permission)
    {
        var services = new ServiceCollection();
        new DecisionsWorkflowsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<IPermissionResourceHandler>();

        Assert.False(handler.MayRestrictIndividualResources(permission));
        Assert.False(handler.MayRestrictIndividualResources(PermissionKey.Normalize(permission)));
    }

    private sealed class DecisionAuthorization : IPermissionAuthorizationService
    {
        public string? RefusedPermission { get; set; }
        public List<PermissionEvaluationContext> Requests { get; } = [];

        public ValueTask<PermissionEvaluationResult> AuthorizeAsync(
            PermissionEvaluationContext context, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(context);
            return ValueTask.FromResult(context.Permission == RefusedPermission
                ? PermissionEvaluationResult.Denied()
                : PermissionEvaluationResult.Success);
        }
    }
}
