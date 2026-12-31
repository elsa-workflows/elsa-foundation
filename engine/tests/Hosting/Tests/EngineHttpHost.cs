using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using Elsa.Activities;
using Elsa.Activities.Http;
using Elsa.Activities.Http.StandaloneTriggers;
using Elsa.Events;
using Elsa.Events.Core.Contracts;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Workflows.Runtime.Http;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A whole host that serves the HTTP Endpoints of published workflows and standalone HTTP triggers.</summary>
internal sealed class EngineHttpHost : IAsyncDisposable
{
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);
    private const string BasePath = "/workflows/http/";
    private const string RunHeader = "x-elsa-workflow-instance-id";
    private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(60));
    private readonly WebApplication _app;
    private readonly HttpClient _client = new();

    private EngineHttpHost(EngineTestStores stores, string? policy, int startsPerSecond, string? classOfRequests)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var services = builder.Services;
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, RoleHeaderAuthentication>(nameof(RoleHeaderAuthentication), null);
        services.AddAuthorization(options =>
        {
            if (policy is not null) options.AddPolicy(policy, rule => rule.RequireRole("clerk"));
        });
        services.AddSingleton(new ShellSettings { Id = new ShellId("test") });
        EngineRuntimeFixture.Add(services, stores.Provider, stores.Runtime);
        new EventsFeature().ConfigureServices(services);
        new RuntimePreparedStandaloneEntityFrameworkCoreFeature().ConfigureServices(services);
        new StandaloneHttpTriggerAuthoringFeature().ConfigureServices(services);
        new WorkflowsRuntimeStandaloneHttpFeature().ConfigureServices(services);
        var hosting = new WorkflowsRuntimeHostingFeature
        {
            Provider = stores.Provider, SqlitePath = stores.FoundationPath, ConnectionString = stores.Foundation, PreparedStandaloneStarts = true,
            PreparedStandaloneRequestFanOut = true, PreparedStandaloneRequestResponses = true,
            TenantRequestsPerSecond = startsPerSecond,
            WorkloadClasses = classOfRequests is null ? null : new Dictionary<string, WorkloadClasses.WorkloadClassSettings>
            {
                [classOfRequests] = new() { Sources = [Types.HttpEndpoint] }
            }
        };
        hosting.ConfigureServices(services);
        var engine = new WorkflowsEngineFeature();
        engine.ConfigureServices(services);
        new Elsa.Http.HttpFeature().ConfigureServices(services);
        var http = new ActivitiesHttpFeature();
        http.ConfigureServices(services);
        InstallActivities(services);
        hosting.PostConfigureServices(services);
        services.AddSingleton<IWorkflowExecutableStartPolicy>(new AllowWorkflowExecutableStartPolicy());
        engine.PostConfigureServices(services);
        http.PostConfigureServices(services);
        _app = builder.Build();
        _app.UseAuthentication();
        _app.Use((context, next) =>
        {
            context.RequestServices.GetRequiredService<IPersistenceAccessContextBinder>().Bind(PersistenceAccessContext.Scoped(Scope));
            return next(context);
        });
        http.UseMiddleware(_app, _app.Environment);
        http.MapEndpoints(_app, _app.Environment);
    }

    private EngineShellRuntime Shell => _app.Services.GetRequiredService<EngineShellRuntime>();

    /// <param name="classOfRequests">The workload class of everything that a request starts, or null for ordinary work.</param>
    internal static async Task<EngineHttpHost> StartAsync(EngineTestStores stores, string? policy = null, int startsPerSecond = 1_000,
        string? classOfRequests = null)
    {
        var host = new EngineHttpHost(stores, policy, startsPerSecond, classOfRequests);
        await using (var scope = await host.OpenScopeAsync())
            await scope.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(host._deadline.Token);
        await host.Shell.PreparePublicationsAsync(host._deadline.Token);
        await new StartEngineShell(host.Shell).InitializeAsync(host._deadline.Token);
        await host._app.StartAsync(host._deadline.Token);
        host._client.BaseAddress = new(Assert.Single(host._app.Urls));
        return host;
    }

    internal async Task PublishAsync(WorkflowExecutable workflow)
    {
        var published = await TryPublishAsync(workflow);
        Assert.True(published.Succeeded, published.Diagnostic);
    }

    internal async Task<WorkflowActivationResult> TryPublishAsync(WorkflowExecutable workflow)
    {
        await using var scope = await OpenScopeAsync();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(workflow, _deadline.Token);
        var (id, now) = (workflow.Identity, DateTimeOffset.UtcNow);
        var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
            id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published,
            TenantId: Scope.Value);
        var slot = await services.GetRequiredService<IWorkflowActivationAuthority>()
            .FindAsync(id.DefinitionId, EngineServing.DefaultSlotName, _deadline.Token);
        return await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(workflow, source,
            EngineServing.DefaultSlotName, "publish-" + id.ArtifactId, WorkflowActivationSource.Publishing, slot?.Revision ?? 0), _deadline.Token);
    }

    internal async Task UnpublishAsync(WorkflowExecutable workflow)
    {
        await using var scope = await OpenScopeAsync();
        var slot = await scope.ServiceProvider.GetRequiredService<IWorkflowActivationAuthority>()
            .FindAsync(workflow.Identity.DefinitionId, EngineServing.DefaultSlotName, _deadline.Token);
        var unpublished = await scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(new(workflow,
            EngineServing.DefaultSlotName, WorkflowActivationSource.Publishing, slot!.Revision), _deadline.Token);
        Assert.True(unpublished.Succeeded, unpublished.Diagnostic);
    }

    /// <summary>Creates an enabled standalone trigger that answers POST requests on <paramref name="path"/> and starts <paramref name="target"/>.</summary>
    internal async Task EnableTriggerAsync(string id, string path, WorkflowExecutable target)
    {
        await using var scope = await OpenScopeAsync();
        var slot = (await scope.ServiceProvider.GetRequiredService<IWorkflowActivationAuthority>()
            .FindAsync(target.Identity.DefinitionId, EngineServing.DefaultSlotName, _deadline.Token))!;
        var (definition, now, origin) = (slot.WorkflowDefinitionId, DateTimeOffset.UtcNow, new TriggerManagementOrigin(TriggerManagementKind.Studio));
        var trigger = new StandaloneTrigger(id, id, "http", 1, JsonSerializer.SerializeToElement(new
        {
            method = "POST", path, sourceAccess = "Anonymous", http = new { mode = "AsyncFanOut" }
        }), 1, 1, 1, TriggerDesiredState.Enabled, origin, now, now, "test", tenantId: Scope.Value);
        var subscription = new TriggerSubscription(id + "-subscription", id, definition, slot.SlotName, "native", 1, 1, true, [], origin,
            new(id + "-grant", id, id + "-subscription", definition, slot.SlotName, "native", "http", 1, TriggerGrantStatus.Granted, "test", now));
        var observed = new TriggerTargetObservation(definition, slot.SlotName, slot.Revision, slot.ActiveActivationId,
            RuntimeIngressAdmission.ComputeInputContractFingerprint(target.InputContract!), "native", TriggerTargetState.Available);
        await scope.ServiceProvider.GetRequiredService<ITriggerManagementCommitter>().CommitAsync(new(Scope, Scope.Value),
            new(id + "-create", id + "-create", "test", null, trigger, [subscription]) { ObservedTargets = [observed] }, _deadline.Token);
        await scope.ServiceProvider.GetRequiredService<IInlineEventPublisher>()
            .Publish(new StandaloneTriggerResourceCommitted(new(Scope, Scope.Value), id, trigger.TypeKey, trigger.Revision), _deadline.Token);
    }

    internal async Task<HttpStatusCode> PostAsync(string path, string? role)
    {
        using var response = await SendAsync(path, role);
        return response.StatusCode;
    }

    /// <summary>Posts a request that starts a run, and returns whether a standalone trigger took it instead of a published workflow.</summary>
    internal async Task<bool> PostToTriggerAsync(string path)
    {
        using var response = await SendAsync(path, role: null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return !response.Headers.Contains(RunHeader);
    }

    /// <summary>Posts a request, and returns its status and body.</summary>
    internal async Task<(HttpStatusCode Status, string Body)> AskAsync(string path)
    {
        using var response = await SendAsync(path, role: null);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(_deadline.Token));
    }

    /// <summary>The status of the answer, and whether it says when to try again.</summary>
    internal async Task<(HttpStatusCode Status, bool SaysWhenToRetry)> AskForRoomAsync(string path)
    {
        using var response = await SendAsync(path, role: null);
        return (response.StatusCode, response.Headers.RetryAfter is not null);
    }

    internal string AddressOf(string path) => _client.BaseAddress + BasePath[1..] + path;

    /// <summary>Starts a run with a request, and returns when the run has come to its wait.</summary>
    internal async Task StartAsync(string path, string? role)
    {
        using var response = await SendAsync(path, role);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var run = Assert.Single(response.Headers.GetValues(RunHeader));
        while (!await _app.Services.GetRequiredService<EngineRuns>().IsWaitingAsync(new(run), _deadline.Token))
            await Task.Delay(20, _deadline.Token);
    }

    /// <summary>Starts a run as the HTTP module does, with the id of the message in the hands of the caller.</summary>
    internal async Task<EventReply> DeliverAsync(string path, string messageId, bool beforeCommit = false)
    {
        var slot = _app.Services.GetRequiredService<EngineServing>().Slots.Single(slot => slot.DefinitionId == path);
        var routes = _app.Services.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Request);
        var trigger = EngineActivationCoordinator.DescribeTriggers(slot.Workflow, routes.ActivityTypes, slot: slot).Single(served => served.ServedStart is not null);
        await using var scope = await OpenScopeAsync();
        return await scope.ServiceProvider.GetRequiredService<IWorkflowEvents>().RequestAsync(trigger.Start!.Key,
            JsonSerializer.SerializeToElement(new { method = "POST", path }),
            new(messageId, DateTimeOffset.UtcNow.AddSeconds(10), beforeCommit, trigger.ServedStart) { StartWithoutReply = true }, _deadline.Token);
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string? role)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, BasePath + path);
        if (role is not null) request.Headers.Add(RoleHeaderAuthentication.Header, role);
        return await _client.SendAsync(request, _deadline.Token);
    }

    private ValueTask<AsyncServiceScope> OpenScopeAsync() =>
        _app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            await _app.StopAsync(stop.Token);
            await new StopEngineShell(Shell).TerminateAsync(stop.Token);
        }
        await _app.DisposeAsync();
        _deadline.Dispose();
    }

    private sealed class RoleHeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        internal const string Header = "X-Test-Role";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[Header].ToString() is not { Length: > 0 } role) return Task.FromResult(AuthenticateResult.NoResult());
            var caller = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new(caller, Scheme.Name)));
        }
    }
}
