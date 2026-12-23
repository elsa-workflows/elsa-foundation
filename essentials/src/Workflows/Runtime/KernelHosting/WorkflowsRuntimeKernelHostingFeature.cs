using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Durable;
using Kernel.Foundation.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Data.Common;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Composes Actor workflow hosting with the retained Runtime API.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflows Runtime Kernel Hosting",
    Description = "Runs published Native and Flowchart workflows on the built-in Actor Foundation. Enable on the default shell at host startup.",
    DependsOn = new object[] { WorkflowsRuntimeKernelRetainedApiFeature.FeatureName, "JavaScriptJintEngine", "Tasks" })]
[UsesEfModule(ActorFoundationEfModule.ModuleName, ConnectsItself = true)]
public class WorkflowsRuntimeKernelHostingFeature : WorkflowsRuntimeKernelInProcessHostingFeature, IWebShellFeature
{
    public new const string FeatureName = "WorkflowsRuntimeKernelHosting";

    internal override string SelectedFeatureName => FeatureName;
    internal override bool AllowsRequestEndpoints => true;

    internal override void ConfigureHostServices(IServiceCollection services, KernelShellStorage storage, BoundScope tenant)
    {
        if (storage.TakesPreparedStarts)
        {
            services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionStartService>(sp =>
                new WorkflowExecutionStartService(sp.GetRequiredService<KernelPublishedRunDispatcher>(), tenant.Tenant,
                    sp.GetService<IHttpContextAccessor>(), sp.GetService<NormalizedPrincipalValidator>())));
        }

    }

    internal override void ConfigureStartDispatcher(IServiceCollection services) =>
        services.TryAddScoped<IWorkflowStartDispatcher>(provider => provider.GetRequiredService<IWorkflowDirectTestRunDispatcher>());

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        endpoints.MapGet("/runtime/workflows/retention", static async (HttpContext context, KernelRetentionActivation retention,
                KernelShellRuntime runtime, NormalizedPrincipalValidator principalValidator,
                IPermissionAuthorizationService authorization, CancellationToken token) =>
            {
                if (!principalValidator.TryGetNormalizedPrincipal(context.User, out var principal)) return Results.NotFound();
                var tenants = principal.FindAll(IdentityClaimTypes.TenantId).Take(2).Select(claim => claim.Value).ToArray();
                var tenant = tenants switch { [] => "default", [var single] => single, _ => null };
                if (!StringComparer.Ordinal.Equals(tenant, retention.Tenant)) return Results.NotFound();
                var permission = await authorization.AuthorizeAsync(
                    new PermissionEvaluationContext(principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, retention.Tenant, context), token);
                if (!permission.Succeeded) return Results.NotFound();

                context.Response.Headers.CacheControl = "no-store";
                try { return Results.Ok(await runtime.ReadRetentionStatusAsync(token)); }
                catch (Exception error) when (error is StoreFormatException or DbException or TimeoutException)
                {
                    token.ThrowIfCancellationRequested();
                    return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                        title: "The durable retention policy is unavailable.");
                }
            })
            .WithOwner(SelectedFeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("GetKernelWorkflowRetention");

    }
}
