using CShells.AspNetCore.Features;
using CShells.Features;
using CShells.Lifecycle;
using CShells;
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

/// <summary>Composes Actor workflow hosting with the retained Runtime API and workflow HTTP ingress.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflows Runtime Kernel Hosting",
    Description = "Runs published Native and Flowchart workflows on the built-in Actor Foundation. Enable on the default shell at host startup.",
    DependsOn = new object[] { WorkflowsRuntimeKernelRetainedApiFeature.FeatureName, "KernelActivitiesHttp", "JavaScriptJintEngine", "Tasks" })]
public class WorkflowsRuntimeKernelHostingFeature : WorkflowsRuntimeKernelInProcessHostingFeature, IWebShellFeature
{
    public new const string FeatureName = "WorkflowsRuntimeKernelHosting";

    internal override string SelectedFeatureName => FeatureName;
    internal override bool AllowsHttp => true;
    internal override bool RequiresHttp => true;
    internal override bool RequiresScheduleActivities => false;

    internal override void ConfigureHostServices(IServiceCollection services, KernelShellStorage storage, BoundScope tenant)
    {
        if (storage.TakesPreparedStarts)
        {
            services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionStartService>(sp =>
                new WorkflowExecutionStartService(sp.GetRequiredService<KernelPublishedRunDispatcher>(), tenant.Tenant,
                    sp.GetService<IHttpContextAccessor>(), sp.GetService<NormalizedPrincipalValidator>())));
        }
        services.AddSingleton(sp =>
        {
            var runtime = sp.GetRequiredService<KernelShellRuntime>();
            var http = RequireHttpSettings(sp);
            var shellPath = sp.GetRequiredService<ShellSettings>().GetConfigurationRoot()["WebRouting:Path"]?.Trim().Trim('/');
            var basePath = HttpBasePath(http);
            var requestBasePath = string.IsNullOrEmpty(shellPath) ? basePath : "/" + shellPath + basePath;
            return new KernelHttpRequestHandler(sp.GetRequiredService<KernelServing>(), runtime.IngressAsync,
                storage.ReadClockAsync, tenant, requestBasePath, http.SyncRequestTimeout, http.MaxRequestBodyBytes,
                enforceRequestTimeout: true);
        });
        services.AddShellInitializer<PrepareKernelHttpRoutes>(LifecyclePhase.Prepare, order: -99);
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

        var services = endpoints.ServiceProvider;
        var selection = services.GetRequiredService<KernelHttpEndpointSelection>();
        if (!selection.IsSelected(services)) return;

        var http = RequireHttpSettings(services);
        endpoints.Map(HttpBasePath(http) + "/{**path}", static (HttpContext context) =>
                context.RequestServices.GetRequiredService<KernelHttpRequestHandler>().HandleAsync(context))
            .WithOwner(SelectedFeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .AllowPublic("kernel workflow HTTP endpoints", "Starts or resumes a published workflow on its configured HTTP route and returns its response.");
    }

    internal static WorkflowHttpEndpointSettings RequireHttpSettings(IServiceProvider services) =>
        services.GetService<WorkflowHttpEndpointSettings>() ?? throw new InvalidOperationException(
            "Kernel workflow HTTP endpoints require an Elsa.Activities.Http package that provides the shell's workflow HTTP settings.");

    internal static string HttpBasePath(WorkflowHttpEndpointSettings options)
    {
        var basePath = "/" + options.BasePath.Trim().Trim('/');
        if (basePath == "/" || basePath.IndexOfAny(['?', '#', '%', '{', '}']) >= 0)
            throw new InvalidOperationException("Kernel workflow HTTP endpoints require a dedicated decoded base path below the root.");
        if (options.MaxRequestBodyBytes <= 0 || options.MaxRequestBodyBytes == long.MaxValue)
            throw new InvalidOperationException("Kernel workflow HTTP endpoints require a positive request body limit below Int64.MaxValue.");
        return basePath;
    }
}

internal sealed class PrepareKernelHttpRoutes(IServiceProvider services, KernelHttpEndpointSelection selection) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (selection.IsSelected(services))
            _ = WorkflowsRuntimeKernelHostingFeature.HttpBasePath(WorkflowsRuntimeKernelHostingFeature.RequireHttpSettings(services));
        return Task.CompletedTask;
    }
}
