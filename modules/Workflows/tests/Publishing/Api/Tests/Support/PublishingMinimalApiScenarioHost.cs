using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Locking.Core;
using Elsa.Mediator.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Tests.Infrastructure;
using Elsa.Workflows.Publishing.Testing;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Api.Tests.Support;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Services.Triggers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using System.Security.Claims;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Minimal API test host with injectable compiler and sender seams for HTTP behavior tests that need
/// deterministic failures from services not exposed by <see cref="PublishingMinimalApiHost"/>.
/// </summary>
internal sealed class PublishingMinimalApiScenarioHost(WebApplication app) : IAsyncDisposable
{
    public HttpClient Client { get; } = app.GetTestClient();

    /// <summary>The composed graph, so a test can drive the same services the mapped routes read.</summary>
    public IServiceProvider Services => app.Services;

    public static async Task<PublishingMinimalApiScenarioHost> StartAsync(
        Func<IServiceProvider, IRequestSender>? requestSenderFactory = null,
        IWorkflowExecutableCompiler? compiler = null,
        Action<IServiceCollection>? configureServices = null,
        Action<WebApplication>? configurePipeline = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = "elsa-workflows-publishing-after-migration-scenario"
        });
        builder.WebHost.UseTestServer();
        builder.Services.AddLogging();
        builder.Services.AddRouting();
        builder.Services.AddHttpContextAccessor();
        SlotActivationCoordinator.Register(builder.Services);
        WorkflowPublicationDefaults.Add(builder.Services);
        builder.Services.AddSingleton<IWorkflowTriggerBindingStore, InMemoryWorkflowTriggerBindingStore>();
        builder.Services.AddAuthentication(CaptureAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, CaptureAuthenticationHandler>(CaptureAuthenticationHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>([CaptureAuthenticationHandler.SchemeName], StringComparer.Ordinal));
        builder.Services.AddOpenApi();
        builder.Services.AddSingleton<IWorkflowTriggerBindingExtractor>(new WorkflowTriggerBindingExtractor([]));
        builder.Services.AddSingleton<IWorkflowExecutableCompiler>(compiler ?? new CaptureWorkflowExecutableCompiler());
        new WorkflowsPublishingFeature().ConfigureServices(builder.Services);
        new WorkflowsPublishingApiFeature().ConfigureServices(builder.Services);
        PublishingDomainSeams.Register(builder.Services);
        builder.Services.RemoveAll<TimeProvider>();
        builder.Services.AddSingleton<TimeProvider, CaptureTimeProvider>();
        if (requestSenderFactory is null)
            builder.Services.AddSingleton<IRequestSender, CaptureRequestSender>();
        else
            builder.Services.AddSingleton<IRequestSender>(services => requestSenderFactory(services));
        builder.Services.AddSingleton<IDistributedLockProvider, InMemoryDistributedLockProvider>();
        builder.Services.AddSingleton<IWorkflowDefinitionVersionStore>(new FakeVersionStore(new("definition-route", "1.0.0") { Id = "version-route" }));
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        _ = app.Services.GetRequiredService<IRequestSender>();
        app.UseDatabaseOutageResponse();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        configurePipeline?.Invoke(app);
        WorkflowsPublishingApi.MapWorkflowsPublishingApi(app);
        app.MapOpenApi();
        await app.StartAsync();

        var activationAuthority = app.Services.GetRequiredService<IWorkflowActivationAuthority>();
        await activationAuthority.TryActivateAsync(new WorkflowActivationSlotRequest(
            "definition-route",
            "default",
            "publication-capture",
            WorkflowActivationSource.Publishing,
            ExpectedRevision: 0,
            new DateTimeOffset(2026, 8, 17, 12, 0, 0, TimeSpan.Zero)));
        return new PublishingMinimalApiScenarioHost(app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
    }
}

internal sealed class PublishingTestEndpointRouteBuilder(IServiceProvider serviceProvider) : IEndpointRouteBuilder
{
    public IServiceProvider ServiceProvider { get; } = serviceProvider;
    public ICollection<EndpointDataSource> DataSources { get; } = [];
    public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(ServiceProvider);
}
