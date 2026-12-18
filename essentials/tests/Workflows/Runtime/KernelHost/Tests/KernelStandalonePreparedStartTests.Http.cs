using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using CShells.Features;
using Elsa.Activities.Http;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Http.Options;
using Elsa.Activities.Http.StandaloneTriggers;
using Elsa.ActorFoundation.Hosting;
using Elsa.Events;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Http;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.EntityFramework.SchemaFinalization;
using Elsa.Persistence.Schema.SchemaFinalization;
using Elsa.Serialization.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Http;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Kernel.Foundation.Hosting;
using Kernel.Native;
using Kernel.WorkflowActor;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;
using Contract = Kernel.Foundation.Contracts;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelStandalonePreparedStartTests
{
    private const string HeldRoute = "standalone-held-exact";
    private const string FanOutRoute = "standalone-fan-out-exact";
    private const string IncompatibleRoute = "standalone-incompatible-route";
    private const string HeldKey = "held-source-key";
    private const string Proceed = "standalone-http-proceed";
    private const string Finish = "standalone-http-finish";
    private const string ResponseText = "first exact committed reply";
    private const string WaitBody = "qualification café";
    private const string WaitQuery = "?foo=one&Foo=two&foo=three";
    private const string HttpAuth = "StandaloneHttpQualification";

    [Fact]
    public Task Sqlite_standalone_http_replays_the_source_owned_response_without_legacy_runtime() => QualifyStandaloneHttpAsync(false);

    [SkippableFact]
    public Task PostgreSql_standalone_http_replays_the_source_owned_response_without_legacy_runtime()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)),
            "Requires dedicated Foundation and Runtime PostgreSQL databases.");
        return QualifyStandaloneHttpAsync(true);
    }

    [Fact]
    public Task Sqlite_standalone_http_hands_an_exact_actor_wait_cohort_off_before_prepared_roots() => QualifyStandaloneHttpAsync(false, actorWaits: true);

    [SkippableFact]
    public Task PostgreSql_standalone_http_hands_an_exact_actor_wait_cohort_off_before_prepared_roots()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)),
            "Requires dedicated Foundation and Runtime PostgreSQL databases.");
        return QualifyStandaloneHttpAsync(true, actorWaits: true);
    }

    private static async Task QualifyStandaloneHttpAsync(bool postgres, bool actorWaits = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("kernel-standalone-http");
        try
        {
            var provider = postgres ? "PostgreSql" : "Sqlite";
            var path = directory is null ? null : Path.Combine(directory.FullName, "foundation.db");
            var foundation = postgres ? Environment.GetEnvironmentVariable(FoundationDatabase)! : null;
            var runtime = postgres ? Environment.GetEnvironmentVariable(RuntimeDatabase)!
                : new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory!.FullName, "runtime.db"), Pooling = false }.ToString();
            if (postgres)
                Assert.NotEqual(new NpgsqlConnectionStringBuilder(foundation).Database, new NpgsqlConnectionStringBuilder(runtime).Database);
            var owner = EmbeddedTenant.Bind(Persistence.Value);
            var expressions = new StandaloneHttpExpressions();
            var proofs = new DelayedFirstBirthAcknowledgement();
            var clock = !postgres && actorWaits ? new StandaloneHttpClock() : null;
            var heldTemplate = actorWaits ? HeldRoute + "/{id}" : HeldRoute;
            var heldPath = actorWaits ? HeldRoute + "/MiXeD" : HeldRoute;
            WorkflowExecutable AuthoredWait(string id, string routeValue, string? template = null) => ExecutableOf(id, id, Sequence("sequence",
                Node("wait", Types.HttpEndpoint, [Literal("Path", template ?? heldTemplate), Literal("SupportedMethods", new[] { "POST" }),
                    Literal("CanStartWorkflow", false), Literal("RouteValues", new Dictionary<string, string> { ["id"] = routeValue })]),
                SetOutput("result", "route", ResultMember("value", "wait", "RouteData", "id")),
                SetOutput("body", "body", Result("value", "wait", "ParsedContent")),
                // Spec 1257: the designer's request, stamped from the captured standalone request.
                SetOutput("request", "request", ResultMember("value", "wait", "Request", "path")),
                SetOutput("request-body", "requestBody", ResultMember("value", "wait", "Request", "body"))));
            var authoredWait = AuthoredWait("standalone-current-wait", "MiXeD");
            var lowercaseWait = AuthoredWait("standalone-lowercase-wait", "mixed");
            var incompatibleWait = AuthoredWait("standalone-incompatible-wait", "some", IncompatibleRoute + "/{id}");
            var asyncWait = ExecutableOf("standalone-async-wait", "standalone-async-wait", Sequence("sequence",
                Node("wait", Types.HttpEndpoint, [Literal("Path", FanOutRoute), Literal("SupportedMethods", new[] { "POST" }),
                    Literal("CanStartWorkflow", false)])));
            var laterStart = ExecutableOf("standalone-later-start", "standalone-later-start", Node("start", Types.HttpEndpoint,
                [Literal("Path", FanOutRoute), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true)]));
            var authoredStart = ExecutableOf("standalone-current-start", "standalone-current-start", Node("start", Types.HttpEndpoint,
                [Literal("Path", FanOutRoute), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true)]));
            var model = ExecutableOf("standalone-held-native", Definition, Sequence("sequence",
                Wait("observe", Proceed),
                SetOutput("first-checkpoint", "first", Expression("value", "JavaScript", "'first'", "String")),
                Node("reply", Types.WriteHttpResponse, [Literal("StatusCode", 201, "Int32"), Literal("Body", ResponseText, "String")]),
                Wait("still-running", Finish),
                SetOutput("last-checkpoint", "last", Expression("value", "JavaScript", "'last'", "String")),
                Node("later-response", Types.WriteHttpResponse, [Literal("StatusCode", 202, "Int32"), Literal("Body", "later", "String")])));
            var executable = new WorkflowExecutable(model.Identity, model.RootActivity, model.ResumeTargets, model.CreatedAt,
                model.CompatibilityMetadata, new(WorkflowExecutableInputContract.CurrentVersion, []), model.Dependencies, model.IncidentStrategy);
            var heldSource = RuntimeStandaloneIngressSource.BuildOutboxItemId(Persistence, Persistence.Value, HeldRoute, "Http", HeldKey);
            Contract.ActorRef actor;
            Contract.ActorRef? pendingAsyncWait = null;
            string? pendingAsyncSource = null;

            var firstResponseTimeout = TimeSpan.FromMilliseconds(actorWaits ? 1500 : 700);
            if (!postgres && actorWaits)
                firstResponseTimeout = TimeSpan.FromSeconds(3);

            await using (var host = OpenHost(firstResponseTimeout))
            {
                await using var operation = await host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                var services = operation.ServiceProvider;
                Assert.Null(services.GetService<IWorkflowExecutionStateStore>());
                Assert.Null(services.GetService<IWorkflowSchedulerWorkQueue>());
                Assert.Null(services.GetService<IRuntimeCheckpointCommitStore>());
                Assert.Null(services.GetService<IRuntimeIngressWaitTarget>());
                await services.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                await EnablePreparedRuntimeSchemaAsync(host, token);
                var publication = await PublishAsync(services, executable, 0, DateTimeOffset.UtcNow, token);
                await WriteSourceAsync(services, HeldRoute, "WorkflowResponse", publication, heldTemplate);
                await WriteSourceAsync(services, FanOutRoute, "AsyncFanOut", publication);
                WorkflowActivationSlot? startConflict = null;
                WorkflowActivationSlot? incompatibleSlot = null;
                if (actorWaits)
                {
                    await PublishAuthoredAsync(services, authoredWait);
                    await PublishAuthoredAsync(services, lowercaseWait);
                    incompatibleSlot = await PublishAuthoredAsync(services, incompatibleWait);
                    await WriteSourceAsync(services, IncompatibleRoute, "WorkflowResponse", publication, IncompatibleRoute + "/{order}");
                    startConflict = await PublishAuthoredAsync(services, authoredStart);
                }
                var shell = host.Services.GetRequiredService<KernelShellRuntime>();
                await shell.StartAsync(token);
                try
                {
                    await ServeAsync(host);
                    using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
                    var wait = actorWaits ? await StartAuthoredWaitAsync(shell, host.Services, "before-source") : (Contract.ActorRef?)null;
                    var lowercase = actorWaits ? await StartAuthoredWaitAsync(shell, host.Services, "lowercase-before-source", lowercaseWait) : (Contract.ActorRef?)null;
                    using var denied = await RequestAsync(client, heldPath, HeldKey, authorized: false);
                    Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
                    var ingress = services.GetRequiredService<IRuntimeIngressDeliveryStore>();
                    Assert.Null(await ingress.FindDeliveryAsync(DeliveryScope, heldSource, token));
                    (RuntimePostCommitOutboxItem Retry, Contract.ActorRef Waiting)? conflict = null;
                    if (incompatibleSlot is { } slot)
                    {
                        var request = new RuntimeIngressWaitCandidate("http", "route-match",
                            JsonSerializer.SerializeToElement(new { method = "POST", path = "/" + IncompatibleRoute + "/some" }),
                            new Dictionary<string, string>());
                        var adapter = host.Services.GetRequiredService<IRuntimePreparedRequestAdapter>();
                        Assert.True(adapter.QualifiesAcceptedRoute(request, requireIndependentTarget: false));
                        Assert.False(adapter.QualifiesAcceptedRoute(request, requireIndependentTarget: true));
                        using var incompatible = await RequestAsync(client, IncompatibleRoute + "/some", "current-route-mismatch");
                        await ExpectStatusAsync(incompatible, HttpStatusCode.ServiceUnavailable);
                        var incompatibleId = RuntimeStandaloneIngressSource.BuildOutboxItemId(
                            Persistence, Persistence.Value, IncompatibleRoute, "Http", "current-route-mismatch");
                        Assert.Null(await ingress.FindDeliveryAsync(DeliveryScope, incompatibleId, token));

                        var historical = await StartAuthoredWaitAsync(shell, host.Services, "incompatible-historical-wait", incompatibleWait);
                        var removed = await services.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(new(incompatibleWait,
                            slot.SlotName, WorkflowActivationSource.Publishing, slot.Revision), token);
                        Assert.True(removed.Succeeded, removed.Diagnostic);
                        conflict = (await BlockedRouteAsync("historical-retry"), historical);
                        var replay = await BlockedRouteAsync("historical-retry");
                        Assert.Equal(1, replay.DeliveryAttemptCount);
                        Assert.Equal(conflict.Value.Retry.SourceFingerprint, replay.SourceFingerprint);
                        var cancelled = await BlockedRouteAsync("historical-cancel");
                        var control = Control(cancelled, RuntimeIngressControlKind.CancelPendingRecipients);
                        await Assert.ThrowsAsync<InvalidOperationException>(() => ingress.ControlAsync(control with
                        {
                            Scope = new(new PersistenceScope("foreign"), "foreign")
                        }, token).AsTask());
                        var cancelledReceipt = await ingress.ControlAsync(control, token);
                        Assert.Equal(RuntimeIngressControlOutcome.Cancelled, Assert.Single(cancelledReceipt.Receipt.Recipients).Outcome);
                        Assert.Equal(RuntimePostCommitOutboxStatus.Cancelled, cancelledReceipt.Item.Status);
                        Assert.Null(Progress(cancelledReceipt.Item).Seal);
                        var read = await shell.ReadAsync(token);
                        Assert.Equal(Contract.ActorStatus.Running, (await read.GetAsync(owner, historical, token))?.Header.Status);
                        Assert.Empty((await read.InboxAsync(owner, historical, cancellationToken: token)).Items);
                    }

                    async Task<RuntimePostCommitOutboxItem> BlockedRouteAsync(string key)
                    {
                        using var blockedRoute = await RequestAsync(client, IncompatibleRoute + "/some", key);
                        await ExpectStatusAsync(blockedRoute, HttpStatusCode.Conflict);
                        var id = RuntimeStandaloneIngressSource.BuildOutboxItemId(Persistence, Persistence.Value, IncompatibleRoute, "Http", key);
                        Assert.Equal(id, (await blockedRoute.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token)).GetProperty("deliveryId").GetString());
                        var saved = Assert.IsType<RuntimePostCommitOutboxItem>(await ingress.FindDeliveryAsync(DeliveryScope, id, token));
                        Assert.Equal(RuntimePostCommitOutboxStatus.FailedFinal, saved.Status);
                        Assert.Contains(saved.SubscriptionDelivery!.ControlFacts!.Transport,
                            item => item is { State: RuntimeIngressTransportState.WriteFailed, StatusCode: 409 });
                        var progress = Progress(saved);
                        Assert.Equal(RuntimeRecipientPhase.Pending, progress.Phase);
                        Assert.Equal(RuntimeRecipientRecoveryState.BlockedCapability, progress.RecoveryState);
                        Assert.Equal("actor-http-wait-authority-conflict", progress.LastFailureCode);
                        Assert.Null(progress.Seal);
                        return saved;
                    }

                    var context = services.GetRequiredService<RuntimeDbContext>();
                    var retainedWait = LegacyBookmarkRow(heldTemplate);
                    context.Bookmarks.Add(retainedWait);
                    await context.SaveChangesAsync(token);
                    using var blocked = await RequestAsync(client, heldPath, HeldKey);
                    await ExpectStatusAsync(blocked, HttpStatusCode.ServiceUnavailable);
                    Assert.Null(await ingress.FindDeliveryAsync(DeliveryScope, heldSource, token));
                    context.Bookmarks.Remove(retainedWait);
                    await context.SaveChangesAsync(token);
                    if (actorWaits)
                    {
                        using var charset = new StringContent(WaitBody, Encoding.Latin1, "text/plain");
                        await AssertUnacceptedAsync("unsupported-encoding", charset);
                        using var invalid = new ByteArrayContent([0xc3]);
                        invalid.Headers.ContentType = new("text/plain") { CharSet = "utf-8" };
                        await AssertUnacceptedAsync("invalid-utf8", invalid);
                        using var tooLarge = new StringContent(new string('x', 8 * 1024 * 1024), Encoding.UTF8, "text/plain");
                        await AssertUnacceptedAsync("combined-envelope", tooLarge);
                    }

                    async Task AssertUnacceptedAsync(string key, HttpContent content)
                    {
                        using var rejected = await RequestAsync(client, heldPath, key, content: content);
                        await ExpectStatusAsync(rejected, HttpStatusCode.ServiceUnavailable);
                        Assert.Equal("no-eligible-subscribers",
                            (await rejected.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token)).GetProperty("code").GetString());
                        var id = RuntimeStandaloneIngressSource.BuildOutboxItemId(Persistence, Persistence.Value, HeldRoute, "Http", key);
                        Assert.Null(await ingress.FindDeliveryAsync(DeliveryScope, id, token));
                    }

                    using var timedOut = await RequestAsync(client, heldPath, HeldKey);
                    await ExpectStatusAsync(timedOut, HttpStatusCode.GatewayTimeout);
                    Assert.Equal(heldSource, (await timedOut.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token)).GetProperty("deliveryId").GetString());
                    if (clock is not null && proofs.Actor is null &&
                        await ingress.FindDeliveryAsync(DeliveryScope, heldSource, token) is
                        { Status: RuntimePostCommitOutboxStatus.Delivering, DeliveryVisibleAfter: { } visibleAfter })
                    {
                        // The response deadline cancelled its processor. Advance to the exact retained delivery's
                        // visibility deadline so the test exercises the normal claim recovery.
                        clock.AdvanceTo(visibleAfter);
                    }
                    while (proofs.Actor is null)
                    {
                        await ProcessAsync(services, token);
                        await Task.Delay(45, token);
                    }
                    actor = new(Assert.IsType<string>(proofs.Actor));
                    var reads = await shell.ReadAsync(token);
                    _ = await WaitForAsync(reads, owner, actor, state => state.Header.Status == Contract.ActorStatus.Running, token);
                    var source = await ingress.FindDeliveryAsync(DeliveryScope, heldSource, token);
                    Assert.Contains(source!.SubscriptionDelivery!.ControlFacts!.Transport, observation => observation.State == RuntimeIngressTransportState.TimedOut);
                    Assert.Null(Progress(source).Receipt);
                    if (wait is { } existing)
                    {
                        var resumed = await WaitForAsync(reads, owner, existing, state => state.Header.Status == Contract.ActorStatus.Finished, token);
                        var output = await Assert.IsAssignableFrom<Contract.IActorTerminalOutputReads>(reads).ReadTerminalOutputAsync(owner,
                            existing, resumed.Header.EndedAt!.Value, includeValues: true, cancellationToken: token);
                        using var exact = JsonDocument.Parse(Assert.IsType<byte[]>(output?.Values));
                        Assert.Equal("MiXeD", exact.RootElement.GetProperty("route").GetString());
                        Assert.Equal(WaitBody, exact.RootElement.GetProperty("body").GetString());
                        Assert.Equal(heldPath.ToLowerInvariant(), exact.RootElement.GetProperty("request").GetString());
                        Assert.Equal(WaitBody, exact.RootElement.GetProperty("requestBody").GetString());
                        Assert.Equal(Contract.ActorStatus.Running, (await reads.GetAsync(owner, lowercase!.Value, token))?.Header.Status);
                        Assert.Empty((await reads.InboxAsync(owner, lowercase.Value, cancellationToken: token)).Items);
                        Assert.Equal(WaitQuery, source.StandaloneIngress!.CanonicalPayload.GetProperty("submittedIntent").GetProperty("rawQuery").GetString());
                        using var changedQuery = await RequestAsync(client, heldPath, HeldKey, query: "?foo=one&foo=two&foo=three");
                        await ExpectStatusAsync(changedQuery, HttpStatusCode.Conflict);
                    }
                    if (conflict is { } handoff)
                    {
                        var historical = Assert.IsType<Contract.ActorView>(await reads.GetAsync(owner, handoff.Waiting, token));
                        var operators = await host.Services.GetRequiredService<KernelShellStorage>().OpenOperatorsAsync(
                            (scope, target, kind) => scope.Tenant == owner.Tenant && !scope.IsHostIsolated &&
                                target == handoff.Waiting && kind == Contract.Kinds.Terminate, token);
                        var stopped = await operators.SendAsync(owner, new Contract.Target.Ref(handoff.Waiting), "resolve-incompatible-wait",
                            Contract.Kinds.Terminate, JsonSerializer.Serialize(new Contract.OperatorCommand(
                                Assert.IsType<string>(historical.Selection), ExpectedTarget: handoff.Waiting)), cancellationToken: token);
                        Assert.Equal(Contract.AdmissionOutcome.Accepted, stopped.Outcome);
                        _ = await WaitForAsync(reads, owner, handoff.Waiting, state => state.Header.Status == Contract.ActorStatus.Cancelled, token);
                        var retry = await ingress.ControlAsync(Control(handoff.Retry, RuntimeIngressControlKind.RetryRecipients), token);
                        Assert.Equal(RuntimeIngressControlOutcome.RetryScheduled, Assert.Single(retry.Receipt.Recipients).Outcome);
                        Assert.Equal(RuntimePostCommitOutboxStatus.Pending, retry.Item.Status);
                        Assert.Null(Progress(retry.Item).Seal);
                        var firstBirth = await CompleteSourceAsync(services, handoff.Retry.OutboxItemId);
                        Assert.NotEqual(actor.Id, firstBirth.EvidenceId);
                    }
                    if (startConflict is { } startSlot)
                    {
                        const string conflictKey = "authored-start-conflict";
                        var refusedId = RuntimeStandaloneIngressSource.BuildOutboxItemId(Persistence, Persistence.Value, FanOutRoute, "Http", conflictKey);
                        using var refused = await RequestAsync(client, FanOutRoute, conflictKey);
                        await ExpectStatusAsync(refused, HttpStatusCode.ServiceUnavailable);
                        Assert.Null(await ingress.FindDeliveryAsync(DeliveryScope, refusedId, token));
                        var removed = await services.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(new(authoredStart,
                            startSlot.SlotName, WorkflowActivationSource.Publishing, startSlot.Revision), token);
                        Assert.True(removed.Succeeded, removed.Diagnostic);
                    }

                    var waitSlot = actorWaits ? await PublishAuthoredAsync(services, asyncWait) : null;
                    if (waitSlot is not null)
                        pendingAsyncWait = await StartAuthoredWaitAsync(shell, host.Services, "async-before-source", asyncWait);
                    using var accepted = await RequestAsync(client, FanOutRoute, "async-source-key");
                    await ExpectStatusAsync(accepted, HttpStatusCode.Accepted);
                    var asyncSource = (await accepted.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token)).GetProperty("deliveryId").GetString()!;
                    if (waitSlot is not null)
                    {
                        // The async request persists the exact Runtime source but has no in-request processor. Replace
                        // the authored route before the first physical handoff and finish against a cold owner.
                        var saved = Assert.IsType<RuntimePostCommitOutboxItem>(await ingress.FindDeliveryAsync(DeliveryScope, asyncSource, token));
                        Assert.Equal(RuntimeRecipientPhase.Pending, Progress(saved).Phase);
                        Assert.Null(Progress(saved).Seal);
                        Assert.Equal(Contract.ActorStatus.Running, (await reads.GetAsync(owner, pendingAsyncWait!.Value, token))?.Header.Status);
                        Assert.Empty((await reads.InboxAsync(owner, pendingAsyncWait.Value, cancellationToken: token)).Items);
                        var removed = await services.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(new(asyncWait,
                            waitSlot.SlotName, WorkflowActivationSource.Publishing, waitSlot.Revision), token);
                        Assert.True(removed.Succeeded, removed.Diagnostic);
                        await PublishAuthoredAsync(services, laterStart);
                        pendingAsyncSource = asyncSource;
                    }
                    else
                    {
                        var asyncReceipt = await CompleteSourceAsync(services, asyncSource);
                        Assert.NotEqual(actor.Id, asyncReceipt.EvidenceId);
                    }

                    var unpublished = await services.GetRequiredService<IWorkflowActivationCoordinator>().DeactivateAsync(new(executable,
                        publication.SlotName, WorkflowActivationSource.Publishing, publication.Revision), token);
                    Assert.True(unpublished.Succeeded, unpublished.Diagnostic);
                }
                finally { await StopAsync(shell); }
            }

            await using (var host = OpenHost(TimeSpan.FromSeconds(3)))
            {
                await EnablePreparedRuntimeSchemaAsync(host, token);
                var shell = host.Services.GetRequiredService<KernelShellRuntime>();
                await shell.StartAsync(token);
                try
                {
                    Assert.DoesNotContain(host.Services.GetRequiredService<KernelServing>().Slots, slot => slot.DefinitionId == Definition);
                    await ServeAsync(host);
                    using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
                    var opened = await host.Services.GetRequiredService<KernelShellStorage>().OpenAsync(token);
                    if (pendingAsyncSource is { } saved && pendingAsyncWait is { } historical)
                    {
                        Assert.Contains(host.Services.GetRequiredService<KernelServing>().Slots, slot =>
                            slot.DefinitionId == laterStart.Identity.DefinitionId && slot.RequestStarts is { Count: 1 });
                        await using var savedOperation = await host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                        var receipt = await CompleteSourceAsync(savedOperation.ServiceProvider, saved);
                        Assert.NotEqual(actor.Id, receipt.EvidenceId);
                        _ = await WaitForAsync(opened.Reads, owner, historical, state => state.Header.Status == Contract.ActorStatus.Finished, token);
                    }
                    var lateWait = actorWaits ? await StartAuthoredWaitAsync(shell, host.Services, "late-wait") : (Contract.ActorRef?)null;
                    if (lateWait is { })
                    {
                        using var noRoots = await RequestAsync(client, heldPath, "zero-accepted-roots");
                        await ExpectStatusAsync(noRoots, HttpStatusCode.ServiceUnavailable);
                    }
                    await ResumeAsync(opened.Ingress, actor, Proceed);
                    var firstPark = await WaitForAsync(opened.Reads, owner, actor, item => item.Park is not null, token);
                    using var unresolved = await RequestAsync(client, heldPath, HeldKey);
                    await ExpectStatusAsync(unresolved, HttpStatusCode.GatewayTimeout);
                    expressions.Available = true;
                    await RecoverAsync(host, firstPark, "recover-before-response");
                    await WaitForAsync(opened.Reads, owner, actor, item => item is { Park: null, Header.Status: Contract.ActorStatus.Running }, token);
                    await ResumeAsync(opened.Ingress, actor, Proceed, "repeat-after-recover");
                    using var answered = await RequestAsync(client, heldPath, HeldKey);
                    await ExpectAnswerAsync(answered, actor);
                    Assert.Equal(Contract.ActorStatus.Running, (await opened.Reads.GetAsync(owner, actor, token))?.Header.Status);
                    expressions.Available = false;
                    await ResumeAsync(opened.Ingress, actor, Finish);
                    var laterPark = await WaitForAsync(opened.Reads, owner, actor, item => item.Park is not null, token);
                    using var committedBeforePark = await RequestAsync(client, heldPath, HeldKey);
                    await ExpectAnswerAsync(committedBeforePark, actor);
                    expressions.Available = true;
                    await RecoverAsync(host, laterPark, "recover-after-response");
                    await WaitForAsync(opened.Reads, owner, actor, item => item is { Park: null, Header.Status: Contract.ActorStatus.Running }, token);
                    await ResumeAsync(opened.Ingress, actor, Finish, "repeat-after-recover");
                    var ended = await WaitForAsync(opened.Reads, owner, actor, item => item.Header.Status == Contract.ActorStatus.Finished, token);
                    var plan = await opened.RetentionPolicies.TryApplyRetentionPolicyAsync(owner, 0,
                        new(Finished: TimeSpan.Zero), long.MaxValue, cancellationToken: token);
                    Assert.Equal(Contract.ActorRetentionPolicyChangeOutcome.Applied, plan.Outcome);
                    Assert.Equal(Contract.AdmissionOutcome.Accepted,
                        (await opened.AdmitRetentionDelete(owner, actor, Assert.IsType<string>(ended.Selection), token)).Outcome);
                    while (await opened.Reads.GetAsync(owner, actor, token) is not null) await Task.Delay(30, token);
                    using var replay = await RequestAsync(client, heldPath, HeldKey);
                    await ExpectAnswerAsync(replay, actor);
                    using var unauthorizedReplay = await RequestAsync(client, heldPath, HeldKey, authorized: false);
                    Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedReplay.StatusCode);
                    Assert.False(unauthorizedReplay.Headers.Contains(KernelHttpEdge.WorkflowInstanceIdHeader));
                    await using var operation = await host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                    var delivery = await operation.ServiceProvider.GetRequiredService<IRuntimeIngressDeliveryStore>()
                        .FindDeliveryAsync(DeliveryScope, heldSource, token);
                    Assert.Null(Progress(Assert.IsType<RuntimePostCommitOutboxItem>(delivery)).Receipt);
                    proofs.Released = true;
                    var accepted = await CompleteSourceAsync(operation.ServiceProvider, heldSource);
                    Assert.Equal(actor.Id, accepted.EvidenceId);
                    Assert.Equal(executable.Identity, accepted.Material);
                    if (lateWait is { } late)
                    {
                        Assert.Equal(Contract.ActorStatus.Running, (await opened.Reads.GetAsync(owner, late, token))?.Header.Status);
                        Assert.Empty((await opened.Reads.InboxAsync(owner, late, cancellationToken: token)).Items);
                        var failed = RuntimeStandaloneIngressSource.BuildOutboxItemId(Persistence, Persistence.Value, HeldRoute, "Http", "zero-accepted-roots");
                        Assert.Null(await operation.ServiceProvider.GetRequiredService<IRuntimeIngressDeliveryStore>().FindDeliveryAsync(DeliveryScope, failed, token));
                    }
                }
                finally { await StopAsync(shell); }
            }

            WebApplication OpenHost(TimeSpan timeout)
            {
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
                builder.Logging.SetMinimumLevel(LogLevel.Warning);
                var services = builder.Services;
                if (clock is not null) services.AddSingleton<TimeProvider>(clock);
                services.AddAuthentication(HttpAuth).AddScheme<AuthenticationSchemeOptions, StandaloneHttpAuthentication>(HttpAuth, _ => { });
                services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string> { HttpAuth });
                services.AddSingleton<IWellKnownTypeRegistry, KernelPublishedExecuteTests.FixtureTypes>();
                services.AddSingleton<IPortableExpressionEvaluator>(expressions);
                new EventsFeature().ConfigureServices(services);
                WorkflowPublicationDefaults.Add(services);
                new RuntimeArtifactsEntityFrameworkCoreFeature
                {
                    Provider = provider, ConnectionString = runtime, RecoveryContinuationSigningKey = new string('r', 32)
                }.ConfigureServices(services);
                new RuntimePublicationEntityFrameworkCoreFeature().ConfigureServices(services);
                new RuntimePreparedStandaloneEntityFrameworkCoreFeature().ConfigureServices(services);
                new HttpFeature(new ShellFeatureContext(new ShellSettings { Id = new ShellId("qualification") }, [])).ConfigureServices(services);
                new StandaloneHttpTriggerAuthoringFeature().ConfigureServices(services);
                new WorkflowsRuntimeStandaloneHttpFeature().ConfigureServices(services);
                var activities = new KernelActivitiesHttpFeature { SyncRequestTimeout = timeout };
                activities.ConfigureServices(services);
                if (actorWaits)
                    services.Replace(ServiceDescriptor.Singleton<IOptions<HttpEndpointOptions>>(Microsoft.Extensions.Options.Options.Create(
                        new HttpEndpointOptions { SyncRequestTimeout = timeout, MaxRequestBodyBytes = 9 * 1024 * 1024 })));
                var hosting = new WorkflowsRuntimeKernelHostingFeature
                {
                    Provider = provider, SqlitePath = path, PostgresConnectionString = foundation, PreparedStandaloneStarts = true,
                    PreparedStandaloneRequestFanOut = true, PreparedStandaloneRequestResponses = true
                };
                hosting.ConfigureServices(services, actorWaits
                    ? KernelShellStorage.CreatePreparedRequestWaitQualification(provider, path, foundation)
                    : KernelShellStorage.CreateRetainedRequestResponseQualification(provider, path, foundation), protectChildExecutables: true);
                var proof = services.Single(descriptor => descriptor.ServiceType == typeof(IRuntimePreparedStartAttemptProof));
                services.Replace(ServiceDescriptor.Scoped<IRuntimePreparedStartAttemptProof>(provider =>
                    proofs.Wrap((IRuntimePreparedStartAttemptProof)proof.ImplementationFactory!(provider))));
                var kernel = new WorkflowsRuntimeKernelFeature();
                kernel.ConfigureServices(services);
                Compiled.RegisterFixtureActivities(services);
                UseRegisteredHttpActivities(services);
                kernel.PostConfigureServices(services);
                activities.PostConfigureServices(services);
                var app = builder.Build();
                app.UseAuthentication();
                app.Use((context, next) =>
                {
                    context.RequestServices.GetRequiredService<IPersistenceAccessContextBinder>().Bind(PersistenceAccessContext.Scoped(Persistence));
                    return next(context);
                });
                activities.UseMiddleware(app, app.Environment);
                return app;
            }

            async Task ServeAsync(WebApplication host)
            {
                await host.Services.GetRequiredService<IHttpEndpointRouteTableSynchronizer>().RefreshAsync(token);
                await host.StartAsync(token);
            }

            async Task<WorkflowActivationSlot> PublishAuthoredAsync(IServiceProvider services, WorkflowExecutable material)
            {
                await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(material, token);
                var id = material.Identity;
                var now = DateTimeOffset.UtcNow;
                var reference = new WorkflowExecutableSourceReference("fixture-reference", id.ArtifactId, "definition", id.DefinitionId,
                    id.ArtifactVersion, id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now,
                    WorkflowExecutableReferenceScope.Published, TenantId: Persistence.Value);
                var activated = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(material, reference,
                    KernelServing.DefaultSlotName, "published-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
                Assert.True(activated.Succeeded, activated.Diagnostic);
                return activated.Slot;
            }

            async Task<Contract.ActorRef> StartAuthoredWaitAsync(KernelShellRuntime shell, IServiceProvider services, string operation, WorkflowExecutable? material = null)
            {
                var serving = services.GetRequiredService<KernelServing>();
                var workflow = NativeExecutableMapper.Map(material ?? authoredWait, serving.Capabilities, definition: null,
                    activityRegistry: services.GetRequiredService<Elsa.Activities.IActivityRegistry>());
                var start = WorkflowActor.Start(NativeExecutionModel.Start(workflow, "Balanced"));
                var admitted = await shell.StartPublishedAsync(operation, start, token);
                Assert.Equal(Contract.AdmissionOutcome.Accepted, admitted.Outcome);
                var expected = Assert.IsType<Contract.ActorRef>(admitted.Actor);
                await WaitForAsync(await shell.ReadAsync(token), owner, expected, state => state.Header.Status == Contract.ActorStatus.Running, token);
                return expected;
            }

            async Task WriteSourceAsync(IServiceProvider services, string route, string mode, WorkflowActivationSlot slot, string? template = null)
            {
                var now = DateTimeOffset.UtcNow;
                var origin = new TriggerManagementOrigin(TriggerManagementKind.Studio);
                var selector = new TriggerTargetObservation(Definition, slot.SlotName, slot.Revision, slot.ActiveActivationId,
                    RuntimeIngressAdmission.ComputeInputContractFingerprint(executable.InputContract!), "native", TriggerTargetState.Available);
                var trigger = new StandaloneTrigger(route, route, "http", 1, JsonSerializer.SerializeToElement(new
                {
                    method = "POST", path = template ?? route, sourceAccess = "Authenticated", http = new { mode }
                }), 1, 1, 1, TriggerDesiredState.Enabled, origin, now, now, "qualification", tenantId: Persistence.Value);
                var subscription = new TriggerSubscription(route + "-subscription", route, Definition, slot.SlotName, "native", 1, 1, true, [], origin,
                    new(route + "-grant", route, route + "-subscription", Definition, slot.SlotName, "native", "http", 1,
                        TriggerGrantStatus.Granted, "qualification", now));
                var committer = services.GetRequiredService<ITriggerManagementCommitter>();
                Assert.True(committer.CanActivateType("http", 1));
                var receipt = await committer.CommitAsync(DeliveryScope,
                    new(route + "-create", route + "-create", "qualification", null, trigger, [subscription]) { ObservedTargets = [selector] }, token);
                Assert.Equal(route, receipt.TriggerId);
            }

            static RuntimeIngressControlRequest Control(RuntimePostCommitOutboxItem item, RuntimeIngressControlKind kind)
            {
                var source = item.StandaloneIngress!;
                var progress = Progress(item);
                return new(DeliveryScope, item.OutboxItemId, item.SourceFingerprint, item.SubscriptionDelivery!.SelectionFingerprint,
                    source.TriggerId, "reader", kind.ToString(), kind.ToString(), kind,
                    [new(progress.RecipientId, RuntimeIngressInspection.ProgressFingerprint(progress))])
                {
                    ExpectedTriggerRevision = source.TriggerRevision
                };
            }

            async Task<RuntimeTargetAcceptanceReceipt> CompleteSourceAsync(IServiceProvider services, string sourceId)
            {
                var ingress = services.GetRequiredService<IRuntimeIngressDeliveryStore>();
                while (true)
                {
                    var source = await ingress.FindDeliveryAsync(DeliveryScope, sourceId, token);
                    if (source is not null && Progress(source).Receipt is { } receipt)
                    {
                        Assert.Equal(RuntimeTargetAcceptanceKind.PreparedActorBirth, receipt.Kind);
                        Assert.Empty(source.SubscriptionDelivery!.WaitDelivery!.Recipients);
                        return receipt;
                    }
                    await ProcessAsync(services, token);
                    await Task.Delay(45, token);
                }
            }

            async Task<HttpResponseMessage> RequestAsync(HttpClient client, string route, string key, bool authorized = true,
                HttpContent? content = null, string? query = null)
            {
                var exactWait = actorWaits && key == HeldKey;
                using var request = new HttpRequestMessage(HttpMethod.Post, "/workflows/http/" + route + (query ?? (exactWait ? WaitQuery : "")))
                {
                    Content = content ?? (exactWait ? new StringContent(WaitBody, Encoding.UTF8, "text/plain") : JsonContent.Create(new { }))
                };
                request.Headers.Host = "qualification.test";
                request.Headers.Add("Idempotency-Key", key);
                if (authorized) request.Headers.Add("X-Qualification-Subject", "reader");
                return await client.SendAsync(request, token);
            }

            async Task ResumeAsync(Contract.IIngress ingress, Contract.ActorRef reference, string name, string? attempt = null)
            {
                var admitted = await ingress.SendAsync(owner, new Contract.Target.Ref(reference), attempt is null ? name : name + "-" + attempt, NativeKinds.Resume,
                    JsonSerializer.Serialize(new ResumeStimulus(name)), cancellationToken: token);
                Assert.Equal(Contract.AdmissionOutcome.Accepted, admitted.Outcome);
            }

            async Task RecoverAsync(WebApplication host, Contract.ActorView park, string operation)
            {
                var target = park.Header.Ref;
                var operators = await host.Services.GetRequiredService<KernelShellStorage>().OpenOperatorsAsync(
                    (scope, actor, kind) => scope.Tenant == owner.Tenant && actor == target && kind == Contract.Kinds.Recover, token);
                var admitted = await operators.SendAsync(owner, new Contract.Target.Ref(target), operation, Contract.Kinds.Recover,
                    JsonSerializer.Serialize(new Contract.OperatorCommand(Assert.IsType<string>(park.Selection), ExpectedTarget: target)),
                    cancellationToken: token);
                Assert.Equal(Contract.AdmissionOutcome.Accepted, admitted.Outcome);
            }

            async Task ExpectAnswerAsync(HttpResponseMessage result, Contract.ActorRef reference)
            {
                await ExpectStatusAsync(result, HttpStatusCode.Created);
                Assert.Equal(ResponseText, await result.Content.ReadAsStringAsync(token));
                Assert.Equal("text/plain", result.Content.Headers.ContentType?.MediaType);
                Assert.Equal(reference.Id, Assert.Single(result.Headers.GetValues(KernelHttpEdge.WorkflowInstanceIdHeader)));
            }

            async Task ExpectStatusAsync(HttpResponseMessage result, HttpStatusCode expected) =>
                Assert.True(result.StatusCode == expected, $"Expected {expected}, got {result.StatusCode}: {await result.Content.ReadAsStringAsync(token)}");
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static ExecutableNode Wait(string id, string eventName) =>
        Node(id, Types.Event, [Literal("EventName", eventName), Literal("CanStartWorkflow", false, "Boolean")]);

    private sealed class StandaloneHttpClock : TimeProvider
    {
        private long _offsetTicks;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Volatile.Read(ref _offsetTicks));

        public void AdvanceTo(DateTimeOffset deadline)
        {
            var offset = (deadline - DateTimeOffset.UtcNow).Ticks;
            if (offset > Volatile.Read(ref _offsetTicks)) Volatile.Write(ref _offsetTicks, offset);
        }
    }

    private sealed class DelayedFirstBirthAcknowledgement
    {
        private string? _actor;
        public string? Actor => Volatile.Read(ref _actor);
        public volatile bool Released;

        public IRuntimePreparedStartAttemptProof Wrap(IRuntimePreparedStartAttemptProof physical) => new Observations(this, physical);

        private sealed class Observations(DelayedFirstBirthAcknowledgement owner, IRuntimePreparedStartAttemptProof physical)
            : IRuntimePreparedStartAttemptProof
        {
            public async ValueTask<RuntimePreparedStartProof> ObserveAsync(TriggerScope scope, string actorReference, string issuance,
                CancellationToken cancellationToken)
            {
                var result = await physical.ObserveAsync(scope, actorReference, issuance, cancellationToken);
                if (result != RuntimePreparedStartProof.Accepted || owner.Released) return result;
                var first = Interlocked.CompareExchange(ref owner._actor, actorReference, null) ?? actorReference;
                return first == actorReference ? RuntimePreparedStartProof.Unresolved : result;
            }
        }
    }

    private sealed class StandaloneHttpExpressions : IPortableExpressionEvaluator
    {
        public volatile bool Available;

        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request) => Available
            ? ValueTask.FromResult(JsonSerializer.SerializeToElement("recovered"))
            : throw new NativeExpressionsUnavailableException("The qualification evaluator is unavailable.");
    }

    private sealed class StandaloneHttpAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Qualification-Subject", out var subject)) return Task.FromResult(AuthenticateResult.NoResult());
            Claim[] claims = [new(IdentityClaimTypes.UserId, subject.ToString()), new(IdentityClaimTypes.Normalized, "v1"),
                new(IdentityClaimTypes.TenantId, Persistence.Value)];
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name)), Scheme.Name)));
        }
    }
    private static BookmarkStateEntity LegacyBookmarkRow(string routeTemplate)
    {
        var scope = Persistence.Value;
        var state = new BookmarkState("legacy-wait", "legacy-execution", "activity", "node", "resume", HttpEndpointStimulus.StimulusType,
            HttpEndpointStimulus.Hash(routeTemplate, "POST"), null, new Dictionary<string, string>(), DateTimeOffset.UtcNow, null);
        return new BookmarkStateEntity
        {
            Id = EfRelationalIdentity.HashLengthFramed(scope, state.WorkflowExecutionId, state.BookmarkId),
            ScopeKey = EfRelationalIdentity.Encode(scope), ScopeKeyHash = EfRelationalIdentity.Hash(scope),
            WorkflowExecutionId = state.WorkflowExecutionId, WorkflowExecutionIdHash = EfRelationalIdentity.Hash(state.WorkflowExecutionId),
            WorkflowExecutionIdOrderKey = LegacyOrdinalKey(state.WorkflowExecutionId),
            BookmarkId = state.BookmarkId, BookmarkIdHash = EfRelationalIdentity.Hash(state.BookmarkId),
            BookmarkIdOrderKey = LegacyOrdinalKey(state.BookmarkId),
            ActivityExecutionId = state.ActivityExecutionId, ExecutableNodeId = state.ExecutableNodeId, ResumeTargetId = state.ResumeTargetId,
            StimulusType = state.StimulusType, StimulusHash = state.StimulusHash,
            StimulusLookupKey = EfBookmarkStimulusEvidence.LookupKey(state.StimulusType, state.StimulusHash),
            StimulusTypeLookupKey = EfRelationalIdentity.Hash(state.StimulusType),
            ContentJson = JsonSerializer.Serialize(state, WebJson), MetadataJson = "{}", SchemaVersion = BookmarkStateEfModule.SchemaVersion,
            CreatedAtUtcTicks = state.CreatedAt.UtcTicks, Revision = 1
        };

        static string LegacyOrdinalKey(string value) => string.Concat(value.Select(character =>
            ((int)character).ToString("D5", System.Globalization.CultureInfo.InvariantCulture))) +
            new string('0', (BookmarkStateEfModule.WorkflowIdentityMaximumLength - value.Length) * 5) +
            value.Length.ToString("D5", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task EnablePreparedRuntimeSchemaAsync(WebApplication host, CancellationToken token)
    {
        await host.Services.GetRequiredService<EfModuleMigrator<RuntimeDbContext>>().InitializeAsync(token);
        await using var operation = await host.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
        var services = operation.ServiceProvider;
        var context = services.GetRequiredService<RuntimeDbContext>();
        var gate = Assert.IsType<EfSchemaModuleGate>(services.GetRequiredService<EfSchemaFinalizationGates>().FindModuleGate(context.GetType()));
        var store = new EfSchemaFinalizationStore(context);
        var member = new SchemaFinalizationMember("standalone-ingress-qualification", "isolated-host");
        string[] admittedFamilies = ["StandaloneTriggers", RuntimeTriggerBindingEfModule.SchemaFamily,
            RuntimeArtifactEfModule.SchemaFamily, RuntimeOperationalStateEfModule.SchemaFamily, RuntimePostCommitOutboxEfModule.SchemaFamily,
            "RuntimeSchedulerWork", RuntimeWorkflowExecutionEfModule.SchemaFamily, "RuntimeModelState"];
        foreach (var chain in gate.Families.Chains.Where(chain => admittedFamilies.Contains(chain.Family)))
        {
            var record = Assert.IsType<SchemaFinalizationRecord>(await store.FindAsync(chain.Family, token));
            if (record.FinalizedVersion == chain.CurrentVersion) continue;
            var intent = await store.RecordIntentAsync(chain.Family, record.Revision, chain.CurrentVersion, chain.ReadableVersions, member, token);
            Assert.True(intent.Applied);
            var finalized = await store.CommitIntentAsync(chain.Family, intent.Record.Revision, chain.ReadableVersions, member, token);
            Assert.True(finalized.Applied);
        }
        await gate.RefreshAsync(context, token);
    }

}
