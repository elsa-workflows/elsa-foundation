extern alias ActivityContracts;

using CShells;
using Contracts = ActivityContracts::Elsa.Activities;
using Elsa.Activities.Http.Kernel;
using Microsoft.AspNetCore.Http;
using CShells.AspNetCore.Features;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Capabilities;
using Elsa.Activities.Http.Endpoints;
using Elsa.Activities.Http.Connections;
using Elsa.Activities.Http.Constants;
using Elsa.Activities.Http.Middleware;
using Elsa.Activities.Http.Options;
using Elsa.Activities.Http.Services;
using Elsa.Activities.Http.StandaloneTriggers;
using Elsa.Api.AspNetCore;
using Elsa.Api.Capabilities.Extensions;
using Microsoft.AspNetCore.Routing;
using Elsa.Http.Core;
using Elsa.Http.Core.Contracts;
using Elsa.Http.Core.Models;
using Elsa.Http.Core.Options;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Extensions;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Http;

/// <summary>HTTP activities and request-owned ingress for shells where Actor Foundation serves authored endpoints.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Activities")]
[ManifestFeatureCategory("Runtime")]
[ManifestFeatureCategory("HTTP")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Kernel Activities HTTP",
    Description = "HTTP activity support, isolated Test Runs and standalone ingress for Actor Foundation shells.",
    DependsOn = new object[] { "Http", "WorkflowsRuntimeStandaloneHttp" }
)]
public sealed class KernelActivitiesHttpFeature : IWebShellFeature, IMiddlewareShellFeature, IPostConfigureShellServices
{
    public const string FeatureName = "KernelActivitiesHttp";

    [ManifestSetting(DisplayName = "Base path", Description = "Base HTTP path used by workflow endpoints.", Category = "Routing")]
    public string BasePath { get; set; } = new HttpEndpointOptions().BasePath;

    [ManifestSetting(DisplayName = "Public HTTP base URL", Description = "Externally callable workflow HTTP mount, including gateway or shell path.", Category = "Routing")]
    public string? PublicBaseUrl { get; set; }

    [ManifestSetting(DisplayName = "Synchronous request timeout", Description = "Maximum duration of synchronous HTTP requests.", Category = "Routing", UIHint = "duration")]
    public TimeSpan SyncRequestTimeout { get; set; } = new HttpEndpointOptions().SyncRequestTimeout;

    [ManifestSetting(DisplayName = "Maximum request body bytes", Description = "Host limit for workflow HTTP request bodies. A published endpoint can lower this limit.", Category = "Routing")]
    public long? MaxRequestBodyBytes { get; set; }

    // Request-handler authentication schemes initialize request-scoped state before HTTP ingress uses it.
    public int Order => 1;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(new RuntimeActivityRegistration(typeof(HttpEndpoint),
            Availability: capabilities => capabilities is { RequestEndpoints: false }
                ? "Select Kernel Activities HTTP on the shell to use HTTP Endpoint."
                : null)
        {
            KeyPrefix = HttpWorkflowKeys.Namespace,
            PersistedFrameType = "Kernel.Native.HttpEndpoint",
            ReadsVersionZeroWaitState = true,
            LowercaseResultMapKeys = ["request.headers", "request.routeData", "routeData"]
        });
        services.AddSingleton(new RuntimeActivityRegistration(typeof(WriteHttpResponse)));
        Contracts.ActivityServiceCollectionExtensions.AddActivityKeys(services, HttpWorkflowKeys.Namespace);
        services.TryAddSingleton<HttpWorkflowTriggerIndex>();
        services.AddSingleton<Contracts.ITriggerIndex>(provider => provider.GetRequiredService<HttpWorkflowTriggerIndex>());
        services.AddKeyedSingleton<Contracts.ITriggerIndex>(Contracts.TriggerReach.Request,
            (provider, _) => provider.GetRequiredService<HttpWorkflowTriggerIndex>());
        services.TryAddSingleton<HttpPreparedRequestTransport>();
        services.TryAddSingleton<IRuntimePreparedRequestAdapter>(provider => provider.GetRequiredService<HttpPreparedRequestTransport>());
        services.TryAddScoped<IRuntimeStandaloneHttpResponseReader>(provider =>
            provider.GetService<IRuntimeStandaloneResponseReader>() is { } reader
                ? new HttpStandaloneResponseReader(reader, provider.GetRequiredService<HttpPreparedRequestTransport>())
                : null!);
        services.TryAddSingleton<HttpWorkflowDelivery>();
        services.TryAddSingleton<HttpWorkflowRequestHandler>();
        services.AddShellInitializer<PrepareHttpWorkflowRoutes>(LifecyclePhase.Prepare, order: -99);
        services.AddSingleton(SendHttpRequest.GuardedRegistration);
        services.AddKeyedSingleton<ObjectFactory<Contracts.IActivity>>(typeof(SendHttpRequest),
            static (scope, _) => SendHttpRequest.CreateGuardedInvocation(scope));
        services.AddKeyedSingleton<Contracts.ActivityRegistrationOptions>(typeof(SendHttpRequest), SendHttpRequest.GuardedOptions());

        services.AddElsaEndpoints();

        var basePath = BasePath;
        var syncRequestTimeout = SyncRequestTimeout;
        var publicBaseUrl = PublicBaseUrl;
        services.AddHttpContextAccessor();
        services.Configure<HttpEndpointOptions>(options => options.BasePath = basePath);
        services.Configure<HttpEndpointOptions>(options => options.PublicBaseUrl = publicBaseUrl);
        services.Configure<HttpEndpointOptions>(options => options.SyncRequestTimeout = syncRequestTimeout);
        if (MaxRequestBodyBytes is { } maxRequestBodyBytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxRequestBodyBytes);
            ArgumentOutOfRangeException.ThrowIfEqual(maxRequestBodyBytes, long.MaxValue);
            services.Configure<HttpEndpointOptions>(options => options.MaxRequestBodyBytes = maxRequestBodyBytes);
        }
        services.Configure<HttpRoutePublicationOptions>(options => options.BasePath = basePath);
        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<HttpEndpointOptions>>().Value;
            return new WorkflowHttpEndpointSettings(options.BasePath, options.SyncRequestTimeout, options.MaxRequestBodyBytes,
                static (context, fault, token) =>
                {
                    if (context.RequestServices?.GetService<IHttpEndpointFaultHandler>() is { } handler)
                        return handler.HandleAsync(new HttpEndpointFaultContext(context, [fault], token));

                    context.Response.StatusCode = HttpEndpointFaultMapping.ToStatusCode(fault);
                    return ValueTask.CompletedTask;
                });
        });

        services.AddHttpClient(HttpActivityConstants.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var options = sp.GetRequiredService<IOptions<HttpActivityOptions>>().Value;
                return new HttpClientHandler
                {
                    AllowAutoRedirect = options.AllowAutoRedirect,
                    MaxAutomaticRedirections = options.MaxAutomaticRedirections
                };
            })
            // The activity enforces its own timeout with a linked CancellationTokenSource so it composes with
            // the workflow's cancellation token; the ambient client timeout is disabled to avoid double-timeout.
            .ConfigureHttpClient(client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan)
            // The factory's default logging handlers carry raw request and response header values as structured state
            // at Trace, where a state-serializing sink would print an Authorization value. They are
            // replaced by one logger that writes the same request lines without any header.
            .RemoveAllLoggers()
            .AddLogger<HttpActivityClientLogger>();
        services.AddHttpClient(SendHttpRequest.GuardedClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            .ConfigureHttpClient(client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan)
            .RemoveAllLoggers();
        services.TryAddSingleton<HttpActivityClientLogger>();
        services.TryAddScoped<IHttpConnectionApplicator, UnboundHttpConnectionApplicator>();

        // Contribute the HttpEndpoint start-trigger's stimulus provider so the publish-time trigger
        // extractor can recognize published HttpEndpoint nodes and index them. Enumerable so other activity
        // features add their own providers.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActivityTriggerStimulusProvider, HttpEndpointTriggerStimulusProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<ITestRunTriggerDriver, HttpTestRunDriver>());
        services.AddApiCapabilitySource<HttpWorkflowEndpointsCapabilitySource>();
    }

    public void PostConfigureServices(IServiceCollection services)
    {
        if (Has<IActivityExecutionStateStore>())
            services.TryAddScoped<HttpResponseInstructionDelivery>();
        if (Has<ITestRunTargetStore>() && Has<IWorkflowTestScopeStore>() && Has<ITestRunTargetDispatcher>() &&
            Has<IWorkflowExecutionPartitionAccessor>())
            services.TryAddScoped<HttpTestRunIngressMiddleware>();
        if (Has<IRuntimeIngressReservationReader>())
        {
            if (!Has<IStandaloneTriggerIngressFactory>())
                throw new InvalidOperationException("Standalone HTTP reservations require the standalone trigger ingress factory.");
            services.TryAddScoped<HttpTriggerSourceContext>();
            services.TryAddScoped<IStandaloneTriggerSourceContext<StandaloneHttpTriggerSource>>(provider => provider.GetRequiredService<HttpTriggerSourceContext>());
            services.AddStandaloneTriggerIngress<StandaloneHttpTriggerSource>(StandaloneHttpTriggerSource.Descriptor);
            services.TryAddScoped<StandaloneHttpTriggerMiddleware>();
        }

        bool Has<T>() => services.Any(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(T));
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        HttpActivitiesApi.Map(endpoints);
        var services = endpoints.ServiceProvider;
        if (services.GetService<RuntimeTriggerCapabilities>() is not { ServedRequestStarts: true }) return;

        var basePath = HttpWorkflowRequestHandler.BasePath(services.GetRequiredService<WorkflowHttpEndpointSettings>());

        var shellPath = services.GetRequiredService<ShellSettings>().GetConfigurationRoot()["WebRouting:Path"]?.Trim().Trim('/');
        var requestBasePath = string.IsNullOrEmpty(shellPath) ? basePath : "/" + shellPath + basePath;
        endpoints.Map(basePath + "/{**path}", (HttpContext context) =>
                context.RequestServices.GetRequiredService<HttpWorkflowRequestHandler>().HandleAsync(context, requestBasePath))
            .WithOwner(FeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .AllowPublic("workflow HTTP endpoints", "Starts or resumes a published workflow on its configured HTTP route and returns its response.");
    }

    public void UseMiddleware(IApplicationBuilder app, IHostEnvironment? environment)
    {
        var shellServices = app.ApplicationServices.GetRequiredService<IServiceProviderIsService>();
        if (shellServices.IsService(typeof(HttpTestRunIngressMiddleware)))
            app.UseMiddleware<HttpTestRunIngressMiddleware>();
        if (shellServices.IsService(typeof(StandaloneHttpTriggerMiddleware)))
            app.UseMiddleware<StandaloneHttpTriggerMiddleware>();
    }
}
