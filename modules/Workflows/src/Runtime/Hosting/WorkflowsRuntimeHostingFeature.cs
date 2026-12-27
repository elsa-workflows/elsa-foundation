using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.Workflows.Runtime.Hosting;

/// <summary>Composes engine workflow hosting with the retained Runtime API.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflow Hosting",
    Description = "Runs published Native and Flowchart workflows on the workflow engine. Enable on the default shell at host startup.",
    DependsOn = new object[] { WorkflowsRuntimeApiFeature.FeatureName, "Tasks" })]
[UsesEfModule(EngineEfModule.ModuleName)]
public class WorkflowsRuntimeHostingFeature : WorkflowsEngineHostingFeature, IWebShellFeature
{
    public new const string FeatureName = "WorkflowsRuntimeHosting";

    internal override string SelectedFeatureName => FeatureName;
    internal override bool AllowsRequestEndpoints => true;

    internal override void ConfigureHostServices(IServiceCollection services, EngineShellStorage storage, BoundScope tenant)
    {
        services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionStartService>(sp =>
            new WorkflowExecutionStartService(sp.GetRequiredService<EnginePublishedRunDispatcher>(), tenant.Tenant,
                sp.GetService<IHttpContextAccessor>(), sp.GetService<NormalizedPrincipalValidator>())));
    }

    internal override void ConfigureStartDispatcher(IServiceCollection services) =>
        services.TryAddScoped<IWorkflowStartDispatcher>(provider => provider.GetRequiredService<IWorkflowDirectTestRunDispatcher>());

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        endpoints.MapGet("/runtime/workflows/retention", static async (HttpContext context, EngineRetentionActivation retention,
                EngineShellRuntime runtime, NormalizedPrincipalValidator principalValidator,
                IPermissionAuthorizationService authorization, TimeProvider clock, CancellationToken token) =>
            {
                if (!principalValidator.TryGetNormalizedPrincipal(context.User, out var principal)) return Results.NotFound();
                var tenants = principal.FindAll(IdentityClaimTypes.TenantId).Take(2).Select(claim => claim.Value).ToArray();
                var tenant = tenants switch { [] => "default", [var single] => single, _ => null };
                if (!StringComparer.Ordinal.Equals(tenant, retention.Tenant)) return Results.NotFound();
                var permission = await authorization.AuthorizeAsync(
                    new PermissionEvaluationContext(principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, retention.Tenant, context), token);
                if (!permission.Succeeded) return Results.NotFound();

                return await EngineRequestBudget.RunAsync(context, clock,
                    async budget => Results.Ok(await runtime.ReadRetentionStatusAsync(budget)),
                    () => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                        title: "The durable retention policy is unavailable."));
            })
            .WithOwner(SelectedFeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("GetEngineWorkflowRetention");

    }
}
