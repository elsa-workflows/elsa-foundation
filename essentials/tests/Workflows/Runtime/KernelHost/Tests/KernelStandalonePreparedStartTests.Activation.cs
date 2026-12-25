using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Elsa.Activities.Primitives;
using Elsa.Activities.Scheduling.StandaloneTriggers;
using Elsa.Events;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Workflows.Runtime.Api.StandaloneTriggers;
using Elsa.Primitives.Models;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Scheduling;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using Elsa.ActorFoundation.Hosting;
using Contract = Kernel.Foundation.Contracts;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelStandalonePreparedStartTests
{
    private const string EventId = "standalone-start-event";
    private const string TimerId = "standalone-start-timer";
    private const string EventFamily = "Elsa.Qualification.Event";
    private static readonly ValueTypeDescriptor EventSchema = new("Qualification.Event", schemaVersion: 1);
    private static TriggerScope DeliveryScope => new(Persistence, Persistence.Value);

    [Fact]
    public Task Sqlite_activated_Event_and_recurring_delivery_recover_orphaned_births() => RunActivationAsync(false);

    [SkippableFact]
    public Task PostgreSql_activated_Event_and_recurring_delivery_recover_orphaned_births()
    {
        PostgresTestDatabase.RequireServer();
        return RunActivationAsync(true);
    }

    private static async Task RunActivationAsync(bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var token = deadline.Token;
        await using var stores = await KernelTestStores.CreateAsync(postgres, token);
        var clock = new TestClock(DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var model = ExecutableOf("standalone-activated-v1", Definition, SetOutput("result", "value", Literal("value", "exact actor")));
        var executable = new WorkflowExecutable(model.Identity, model.RootActivity, model.CreatedAt,
            model.CompatibilityMetadata, new(WorkflowExecutableInputContract.CurrentVersion, []), model.Dependencies, model.IncidentStrategy);
        var nextModel = ExecutableOf("standalone-activated-v2", Definition, WriteLine("replacement", Literal("text", "replacement")));
        var replacement = new WorkflowExecutable(nextModel.Identity with { ArtifactVersion = "2", DefinitionVersionId = "version-2" },
            nextModel.RootActivity, nextModel.CreatedAt, nextModel.CompatibilityMetadata, nextModel.IncidentStrategy);
        var eventSignal = new StandaloneTriggerSignal(EventId, "event-once", EventSchema, JsonSerializer.SerializeToElement(new { }),
            JsonSerializer.SerializeToElement(new { }));
        var eventSourceId = RuntimeStandaloneIngressSource.BuildOutboxItemId(Persistence, Persistence.Value, EventId, EventFamily, eventSignal.SourceKey);
        RecurringTriggerOccurrenceClaim orphan;
        string timerSourceId;
        Dictionary<string, string> actorBySource;
        var recoverableProof = new HidePositiveProof();

        await using (var host = OpenActivationHost(stores, clock, recoverableProof))
        {
            await EnablePreparedRuntimeSchemaAsync(host, token);
            await using var operation = await host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
            var services = operation.ServiceProvider;
            var publication = await PublishAsync(services, executable, 0, clock.GetUtcNow(), token);
            await WriteTriggerAsync(services, EventId, "event", new { name = EventId }, [Definition], clock.GetUtcNow(), token);
            await WriteTriggerAsync(services, TimerId, "timer", new { interval = "PT1H" }, [Definition], clock.GetUtcNow(), token);
            var shell = host.Services.GetRequiredService<KernelShellRuntime>();
            await shell.StartAsync(token);
            try
            {
                var eventAccepted = await services.GetRequiredService<IStandaloneTriggerIngress<FixtureEvent>>().AdmitAsync(eventSignal, token);
                Assert.False(eventAccepted.Replayed);
                var scheduleStore = services.GetRequiredService<IRecurringTriggerScheduleStore>();
                var now = clock.GetUtcNow();
                var timer = RecurringTriggerSchedule.ForResource(new(TimerId, 1, 1, "timer", "Elsa.StandaloneTimer",
                    Persistence, Persistence.Value), RecurringScheduleKind.Interval, "PT1H", now, now);
                await scheduleStore.SaveAsync(timer, token);
                orphan = Assert.Single(await scheduleStore.ClaimDueAsync(new("first-pump", now, TimeSpan.FromMinutes(1), 5), token));
                var accepted = await Assert.Single(services.GetServices<IStandaloneScheduleSource>()).AdmitAsync(Persistence, orphan, token);
                Assert.False(accepted.Replayed);
                timerSourceId = accepted.Item.OutboxItemId;
                Assert.Equal(timer.BuildOccurrenceKey(), accepted.Item.StandaloneIngress.SourceKey);

                var published = await PublishAsync(services, replacement, publication.Revision, now, token);
                Assert.NotEqual(publication.ActiveActivationId, published.ActiveActivationId);
                actorBySource = new(StringComparer.Ordinal);
                for (var index = 0; index < 2; index++)
                {
                    var firstProcessing = await ProcessAsync(services, token, limit: 1);
                    Assert.Equal(1, firstProcessing.FailedCount);
                    Assert.Equal(index + 1, recoverableProof.Births.Count);
                    var attempted = new List<RuntimePostCommitOutboxItem>();
                    foreach (var id in new[] { eventSourceId, timerSourceId }.Except(actorBySource.Keys, StringComparer.Ordinal))
                    {
                        var source = Assert.IsType<RuntimePostCommitOutboxItem>(await services.GetRequiredService<IRuntimeIngressDeliveryStore>()
                            .FindDeliveryAsync(DeliveryScope, id, token));
                        if (Progress(source).Phase != RuntimeRecipientPhase.Pending) attempted.Add(source);
                    }
                    var pending = Assert.Single(attempted);
                    actorBySource.Add(pending.OutboxItemId, recoverableProof.Births[index]);
                    Assert.Null(Progress(pending).Receipt);
                    Assert.Equal(RuntimeRecipientPhase.DispatchCommitted, Progress(pending).Phase);
                }
                Assert.Equal(2, recoverableProof.Births.Distinct().Count());
                var reads = await shell.ReadAsync(token);
                var owner = EmbeddedTenant.Bind(Persistence.Value);
                foreach (var id in recoverableProof.Births)
                    await WaitForAsync(reads, owner, new(id), state => state.Header.Status == Contract.ActorStatus.Finished, token);
            }
            finally { await StopAsync(shell); }
        }

        clock.Advance(TimeSpan.FromMinutes(2));
        await using (var host = OpenActivationHost(stores, clock))
        {
            await EnablePreparedRuntimeSchemaAsync(host, token);
            var shell = host.Services.GetRequiredService<KernelShellRuntime>();
            await shell.StartAsync(token);
            try
            {
                await using var operation = await host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                var services = operation.ServiceProvider;
                Assert.True((await services.GetRequiredService<IStandaloneTriggerIngress<FixtureEvent>>().AdmitAsync(eventSignal, token)).Replayed);
                var scheduleStore = services.GetRequiredService<IRecurringTriggerScheduleStore>();
                var next = Assert.Single(await scheduleStore.ClaimDueAsync(new("cold-pump", clock.GetUtcNow(), TimeSpan.FromMinutes(1), 5), token));
                Assert.False(await scheduleStore.SettleClaimAsync(orphan, clock.GetUtcNow().AddHours(1), token));
                Assert.Equal(orphan.Schedule.BuildOccurrenceKey(), next.Schedule.BuildOccurrenceKey());
                Assert.True(next.FencingToken > orphan.FencingToken);
                var replay = await Assert.Single(services.GetServices<IStandaloneScheduleSource>()).AdmitAsync(Persistence, next, token);
                Assert.True(replay.Replayed);
                Assert.Equal(timerSourceId, replay.Item.OutboxItemId);
                Assert.True(await scheduleStore.SettleClaimAsync(next, clock.GetUtcNow().AddHours(1), token));

                Assert.Equal(2, (await ProcessAsync(services, token)).DeliveredCount);
                foreach (var id in new[] { eventSourceId, timerSourceId })
                {
                    var source = Assert.IsType<RuntimePostCommitOutboxItem>(await services.GetRequiredService<IRuntimeIngressDeliveryStore>()
                        .FindDeliveryAsync(DeliveryScope, id, token));
                    Assert.Equal(RuntimePostCommitOutboxStatus.Delivered, source.Status);
                    var receipt = Assert.IsType<RuntimeTargetAcceptanceReceipt>(Progress(source).Receipt);
                    Assert.Equal(executable.Identity, receipt.Material);
                    var recipient = Assert.Single(source.SubscriptionDelivery.Recipients);
                    var raw = await services.GetRequiredService<KernelRuns>().GetAsync(new(receipt.ActorReference), token);
                    Assert.False(raw.Missing);
                    Assert.Equal((executable.Identity.ArtifactId, Definition), (raw.Run?.Run.Workflow, raw.Run?.Run.Definition));
                    var projection = services.GetRequiredService<IRuntimePreparedStandaloneRunReader>();
                    var actor = Assert.IsType<WorkflowExecutionState>(await projection.ReadAsync(DeliveryScope, recipient, receipt, token));
                    Assert.Equal(receipt.ActorReference, actor.WorkflowExecutionId);
                    Assert.Equal(recipient.SourceProvenance, actor.PinnedSource);
                    Assert.Null(await projection.ReadAsync(new(new("other"), "other"), recipient, receipt, token));
                    Assert.Equal(actorBySource[id], actor.WorkflowExecutionId);
                }
                Assert.Equal(new RuntimePostCommitOutboxProcessResult(0, 0, 0), await ProcessAsync(services, token));
                await host.StartAsync(token);
                using var http = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
                await AssertDeliveryAsync(http, EventId, actorBySource[eventSourceId], denyRun: false, token);
                await AssertDeliveryAsync(http, TimerId, actorBySource[timerSourceId], denyRun: false, token);
                await AssertDeliveryAsync(http, EventId, actorBySource[eventSourceId], denyRun: true, token);
            }
            finally { await StopAsync(shell); }
        }
    }

    private static WebApplication OpenActivationHost(KernelTestStores stores, TimeProvider clock, HidePositiveProof? lostObservation = null,
        LoseFirstRefusal? lostRefusal = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var services = builder.Services;
        services.AddAuthentication(DeliveryAuth).AddScheme<AuthenticationSchemeOptions, DeliveryAuthentication>(DeliveryAuth, _ => { });
        services.AddFoundationIdentityAbstractions(options =>
            options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal) { DeliveryAuth });
        services.AddSingleton<IPermissionResourceHandler, DenyFixtureRun>();
        services.AddAuthorization();
        services.AddSingleton(clock);
        new EventsFeature().ConfigureServices(services);
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        WorkflowPublicationDefaults.Add(services);
        new RuntimeArtifactsEntityFrameworkCoreFeature
        {
            Provider = stores.Provider, ConnectionString = stores.Runtime, RecoveryContinuationSigningKey = new string('r', 32)
        }.ConfigureServices(services);
        new RuntimePublicationEntityFrameworkCoreFeature().ConfigureServices(services);
        new RuntimePreparedStandaloneEntityFrameworkCoreFeature().ConfigureServices(services);
        new WorkflowsRuntimePreparedStandaloneRecurringTriggersFeature().ConfigureServices(services);
        new PreparedStandaloneScheduleTriggersFeature().ConfigureServices(services);
        services.AddStandaloneTriggerIngress<FixtureEvent>(new("event", 1, EventFamily, EventSchema));
        services.AddScoped<IStandaloneTriggerSourceContext<FixtureEvent>, EventContext>();
        var hosting = new WorkflowsRuntimeKernelHostingFeature
        {
            Provider = stores.Provider, SqlitePath = stores.FoundationPath, PostgresConnectionString = stores.Foundation, PreparedStandaloneStarts = true
        };
        hosting.ConfigureServices(services);
        hosting.PostConfigureServices(services);
        var kernel = new WorkflowsRuntimeKernelFeature();
        kernel.ConfigureServices(services);
        Compiled.RegisterFixtureActivities(services);
        kernel.PostConfigureServices(services);
        var retainedApi = new WorkflowsRuntimeKernelRetainedApiFeature();
        retainedApi.ConfigureServices(services);
        retainedApi.PostConfigureServices(services);
        var api = new StandaloneTriggersApiFeature();
        api.ConfigureServices(services);
        api.PostConfigureServices(services);
        if (lostObservation is not null)
        {
            var descriptor = services.Single(item => item.ServiceType == typeof(IRuntimePreparedStartAttemptProof));
            services.Remove(descriptor);
            services.AddScoped<IRuntimePreparedStartAttemptProof>(sp =>
                lostObservation.Wrap((IRuntimePreparedStartAttemptProof)descriptor.ImplementationFactory!(sp)));
        }
        if (lostRefusal is not null)
        {
            var descriptor = services.Single(item => item.ServiceType == typeof(IRuntimeIngressDeliveryStore));
            services.Remove(descriptor);
            services.AddScoped(sp => lostRefusal.Wrap((IRuntimeIngressDeliveryStore)(descriptor.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!))));
        }
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.Use((context, next) =>
        {
            context.RequestServices.GetRequiredService<IPersistenceAccessContextBinder>().Bind(PersistenceAccessContext.Scoped(Persistence));
            return next(context);
        });
        api.MapEndpoints(app, app.Environment);
        return app;
    }

    private static async Task WriteTriggerAsync<T>(IServiceProvider services, string id, string type, T configuration,
        string[] definitions, DateTimeOffset now, CancellationToken token)
    {
        var origin = new TriggerManagementOrigin(TriggerManagementKind.Studio);
        var trigger = new StandaloneTrigger(id, id, type, 1, JsonSerializer.SerializeToElement(configuration), 1, 1, 1,
            TriggerDesiredState.Enabled, origin, now, now, "qualification", tenantId: Persistence.Value);
        var subscriptions = definitions.Select(definition => new TriggerSubscription(id + "-" + definition, id, definition, KernelServing.DefaultSlotName,
            "native", 1, 1, true, [], origin, new(id + "-grant-" + definition, id, id + "-" + definition, definition, KernelServing.DefaultSlotName,
                "native", type, 1, TriggerGrantStatus.Granted, "qualification", now))).ToArray();
        await services.GetRequiredService<IStandaloneTriggerStore>().WriteAsync(DeliveryScope,
            new(id + "-create", id + "-create", "qualification", null, trigger, subscriptions), token);
    }

    private static ValueTask<RuntimePostCommitOutboxProcessResult> ProcessAsync(IServiceProvider services, CancellationToken token, int limit = 10) =>
        services.GetRequiredService<IRuntimePostCommitOutboxProcessor>().ProcessAsync(limit, token);

    private const string DeliveryAuth = "StandaloneDeliveryFixture";

    private static async Task AssertDeliveryAsync(HttpClient client, string trigger, string actor, bool denyRun, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/runtime/standalone-trigger-deliveries?triggerId=" + trigger);
        if (denyRun) request.Headers.Add("X-Fixture-Deny-Run", "true");
        using var response = await client.SendAsync(request, token);
        var json = await response.Content.ReadAsStringAsync(token);
        Assert.True(response.IsSuccessStatusCode, $"Delivery HTTP returned {response.StatusCode}: {json}");
        using var content = JsonDocument.Parse(json);
        var recipient = Assert.Single(Assert.Single(content.RootElement.GetProperty("items").EnumerateArray()).GetProperty("recipients").EnumerateArray());
        Assert.Equal("Started", recipient.GetProperty("dispatch").GetString());
        Assert.NotEqual(actor, recipient.GetProperty("plannedExecutionIdentity").GetString());
        if (denyRun)
            Assert.DoesNotContain(actor, json);
        else
        {
            var execution = recipient.GetProperty("executionReference");
            Assert.Equal(actor, execution.GetProperty("id").GetString());
            Assert.Equal("/workflows/instances/" + actor, execution.GetProperty("inspectionPath").GetString());
        }
    }

    private sealed class DeliveryAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var subject = Request.Headers.ContainsKey("X-Fixture-Deny-Run") ? "denied-run" : "reader";
            Claim[] claims =
            [
                new(IdentityClaimTypes.UserId, subject), new(IdentityClaimTypes.Normalized, "v1"),
                new(IdentityClaimTypes.TenantId, Persistence.Value), new(IdentityClaimTypes.Permission, "triggers/deliveries:read"),
                new(IdentityClaimTypes.Permission, "workflows/runtime:read")
            ];
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }

    private sealed class DenyFixtureRun : IPermissionResourceHandler
    {
        public ValueTask<PermissionEvaluationResult?> EvaluateAsync(PermissionEvaluationContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<PermissionEvaluationResult?>(context.Resource is WorkflowExecutionState &&
                context.Principal.FindFirstValue(IdentityClaimTypes.UserId) == "denied-run" ? PermissionEvaluationResult.Denied() : null);
    }

    private sealed class FixtureEvent;

    private sealed class EventContext : IStandaloneTriggerSourceContext<FixtureEvent>
    {
        public bool SupportsResourceAuthorization => true;
        public ValueTask<StandaloneTriggerInvocationContext> GetAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<StandaloneTriggerInvocationContext>(new(DeliveryScope, new(Persistence.Value), new("fixture-event-source", "qualification")));

        public ValueTask<bool> AuthorizeAsync(StandaloneTrigger trigger, StandaloneTriggerSignal signal, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(trigger.Id == EventId && signal.TriggerId == EventId);
    }

    private sealed class HidePositiveProof
    {
        internal List<string> Births { get; } = [];
        internal IRuntimePreparedStartAttemptProof Wrap(IRuntimePreparedStartAttemptProof physical) => new HiddenProof(physical, this);

        private sealed class HiddenProof(IRuntimePreparedStartAttemptProof physical, HidePositiveProof observations) : IRuntimePreparedStartAttemptProof
        {
            public async ValueTask<RuntimePreparedStartProof> ObserveAsync(TriggerScope scope, string actorReference, string issuance,
                CancellationToken cancellationToken)
            {
                var proof = await physical.ObserveAsync(scope, actorReference, issuance, cancellationToken);
                if (proof != RuntimePreparedStartProof.Accepted) return proof;
                observations.Births.Add(actorReference);
                return RuntimePreparedStartProof.Unresolved;
            }
        }
    }
}
