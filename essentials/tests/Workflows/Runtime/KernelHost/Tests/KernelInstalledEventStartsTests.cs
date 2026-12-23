using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Decisions.Core;
using Elsa.Decisions.Workflows.Actor;
using Elsa.Decisions.Workflows.Runtime.Activities;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using static Elsa.Workflows.Runtime.KernelHost.Tests.KernelPublishedExecuteTests;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelInstalledEventStartsTests
{
    private const string FoundationDatabase = "KERNEL_EVENT_FOUNDATION_POSTGRES";
    private const string RuntimeDatabase = "KERNEL_EVENT_RUNTIME_POSTGRES";
    private const string PostgresRequired =
        "Requires KERNEL_EVENT_FOUNDATION_POSTGRES and KERNEL_EVENT_RUNTIME_POSTGRES for two dedicated empty PostgreSQL databases. " +
        "Each connection must allow the fixture to create and drop its own schema.";
    private const string Definition = "event-subscriber";
    private static readonly PersistenceScope Persistence = new(PersistenceScope.DefaultValue);
    private static readonly Contract.BoundScope Tenant = EmbeddedTenant.Bind(PersistenceScope.DefaultValue);
    private static readonly TriggerScope Scope = new(Persistence, Tenant.Tenant);

    [Fact]
    public Task Sqlite_retains_an_accepted_Event_start_through_republish_and_restart() => RunAsync(false);

    [SkippableFact]
    public Task Postgres_retains_an_accepted_Event_start_through_republish_and_restart()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), PostgresRequired);
        return RunAsync(true);
    }

    [Fact]
    public Task Sqlite_commits_an_Ephemeral_publisher_and_its_first_Event_together() => RunAsync(false, shipped: true);

    [SkippableFact]
    public Task Postgres_commits_an_Ephemeral_publisher_and_its_first_Event_together()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), PostgresRequired);
        return RunAsync(true, shipped: true);
    }

    [Fact]
    public Task Sqlite_preserves_protected_Event_start_authority_through_reopen() => RunAsync(false, shipped: true, publicEventHost: true);

    [SkippableFact]
    public Task Postgres_preserves_protected_Event_start_authority_through_reopen()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), PostgresRequired);
        return RunAsync(true, shipped: true, publicEventHost: true);
    }

    [Fact]
    public Task Sqlite_adopts_the_active_stock_Event_without_republishing() => RunAsync(false, shipped: true, adoptStock: true);

    [SkippableFact]
    public Task Postgres_adopts_the_active_stock_Event_without_republishing()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), PostgresRequired);
        return RunAsync(true, shipped: true, adoptStock: true);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public Task Sqlite_adoption_handles_a_drained_predecessor(bool startup, bool afterAdoption) =>
        RunAsync(false, shipped: true, adoption: (startup, afterAdoption));

    [Fact]
    public Task Sqlite_shell_starts_and_republishes_when_a_retained_event_activity_is_uninstalled() =>
        RunAsync(false, shipped: true, registryUpgrade: true);

    [Fact]
    public Task Sqlite_wait_only_host_refuses_a_fresh_Event_start_but_accepts_an_Event_wait() =>
        RunAsync(false, waitOnly: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Sqlite_publishes_and_restores_the_full_Event_key_selected_by_the_module(bool moduleKey) =>
        RunAsync(false, shipped: true, moduleKey: moduleKey, verifyFreshKey: true);

    [Fact]
    public Task Sqlite_does_not_adopt_a_module_trigger_as_a_historical_stock_Event() =>
        RunAsync(false, shipped: true, verifyHistoricalModuleKey: true);

    [Fact]
    public Task Sqlite_registered_Event_retains_correlation_locality_and_passive_deadline() =>
        RunAsync(false, shipped: true, registeredEvents: true);

    [Fact]
    public Task Sqlite_module_requests_select_the_wait_set_without_publication_starts() =>
        RunAsync(false, shipped: true, heldWaitCohort: true);

    [Fact]
    public Task Sqlite_recurring_events_resume_waits_and_start_later_publications_through_reopen() =>
        RunAsync(false, shipped: true, recurringEvents: true);

    [SkippableFact]
    public Task Postgres_recurring_events_resume_waits_and_start_later_publications_through_reopen()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), PostgresRequired);
        return RunAsync(true, shipped: true, recurringEvents: true);
    }

    [Fact]
    public Task Sqlite_public_Event_publish_resumes_waits_and_starts_pinned_subscribers() =>
        RunAsync(false, shipped: true, publicPublish: true);

    [SkippableFact]
    public Task Postgres_public_Event_publish_resumes_waits_and_starts_pinned_subscribers()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(FoundationDatabase)) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(RuntimeDatabase)), PostgresRequired);
        return RunAsync(true, shipped: true, publicPublish: true);
    }

    [Fact]
    public Task Sqlite_cold_resume_refuses_a_protected_decision_before_its_callback() =>
        RunAsync(false, waitOnly: true, decisionRefusal: "decisions.republish-required");

    [Fact]
    public Task Sqlite_cold_resume_checks_the_decision_subjects_current_permission() =>
        RunAsync(false, waitOnly: true, decisionRefusal: "decisions.forbidden");

    private static async Task RunAsync(bool postgres, bool shipped = false, bool adoptStock = false,
        (bool Startup, bool AfterAdoption)? adoption = null, bool publicEventHost = false, bool registryUpgrade = false, bool waitOnly = false,
        bool moduleKey = false, bool registeredEvents = false, bool verifyFreshKey = false, bool heldWaitCohort = false, bool recurringEvents = false,
        string? decisionRefusal = null, bool verifyHistoricalModuleKey = false, bool publicPublish = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = deadline.Token;
        var permission = decisionRefusal == "decisions.forbidden" ? new DecisionPermissionState() : null;
        var directory = postgres ? null : Directory.CreateTempSubdirectory("kernel-installed-events-");
        try
        {
            var foundationConnection = postgres ? Environment.GetEnvironmentVariable(FoundationDatabase) : null;
            var runtimeConnection = postgres ? Environment.GetEnvironmentVariable(RuntimeDatabase)! :
                new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory!.FullName, "runtime.db"), Pooling = false }.ToString();
            if (postgres) Assert.NotEqual(new NpgsqlConnectionStringBuilder(foundationConnection).Database,
                new NpgsqlConnectionStringBuilder(runtimeConnection).Database);
            await using var foundationSchema = postgres ? await PostgresTestSchema.CreateAsync(foundationConnection!, token) : null;
            await using var runtimeSchema = postgres ? await PostgresTestSchema.CreateAsync(runtimeConnection, token) : null;
            var foundation = foundationSchema?.ConnectionString;
            var runtime = runtimeSchema?.ConnectionString ?? runtimeConnection;
            var provider = postgres ? "PostgreSql" : "Sqlite";
            var path = directory is null ? null : Path.Combine(directory.FullName, "foundation.db");
            var first = Subscriber(flowchart: true, mode: PersistenceMode.Durable);
            var replacement = Subscriber(flowchart: false);
            var ephemeral = Subscriber(flowchart: true, mode: PersistenceMode.Ephemeral, definition: "ephemeral-event-subscriber");
            var producer = Producer("producer-old", "old");
            var nextProducer = Producer("producer-new", null, mode: shipped ? PersistenceMode.Ephemeral : null);
            var wrongName = Producer("producer-wrong-case", "ignored", eventName: "changed");
            var gate = new RelayGate { Hold = true };
            PublicationActivationResult original;

            if (publicPublish)
            {
                await CheckPublicPublishAsync();
                return;
            }

            if (recurringEvents)
            {
                await CheckRecurringEventsAsync();
                return;
            }

            if (heldWaitCohort)
            {
                static WorkflowExecutable Catcher(string id) =>
                    ExecutableOf(id, id, Sequence("body",
                        Node("wait", Types.Event, [Literal("EventName", "Changed", "String")]),
                        SetOutput("seen", "seen", Result("value", "wait", "Payload"))));
                var left = Catcher("cohort-left");
                var right = Catcher("cohort-right");
                var publisher = Producer("cohort-publication", "publication-control");
                gate.Hold = false;

                await using var app = OpenShell();
                var services = app.Services.GetRequiredService<IServiceScopeFactory>();
                await MigrateAsync(services);
                var shell = app.Services.GetRequiredService<KernelShellRuntime>();
                await shell.StartAsync(token);
                try
                {
                    await app.StartAsync(token);
                    foreach (var executable in new[] { first, left, right, publisher })
                    {
                        var activated = await PublishAsync(services, executable, 0, null);
                        Assert.True(activated.Succeeded, activated.Failure?.Message);
                    }

                    await ExecuteAsync(app, left);
                    await ExecuteAsync(app, right);
                    var runs = app.Services.GetRequiredService<KernelRuns>();
                    var actors = new Dictionary<string, Contract.ActorRef>();
                    foreach (var executable in new[] { left, right })
                        await UntilAsync(async () =>
                        {
                            await foreach (var (actor, _) in runs.ListAsync(executable.Identity.DefinitionId, token))
                            {
                                if ((await runs.ReadCommittedStateAsync(actor.Header.Ref, token))?.State?.Contains("event:Changed",
                                        StringComparison.Ordinal) != true) continue;
                                actors.Add(executable.Identity.DefinitionId, actor.Header.Ref);
                                return true;
                            }
                            return false;
                        });

                    var events = app.Services.GetRequiredService<Elsa.Activities.IWorkflowEvents>();
                    const string key = "event:Changed";
                    var payload = JsonSerializer.SerializeToElement("held-cohort");
                    Elsa.Activities.RequestOptions Options(string id) => new(id, DateTimeOffset.UtcNow.AddSeconds(5));
                    Assert.Equal(Elsa.Activities.EventReplyStatus.NoReceiver,
                        (await events.RequestAsync(key, payload, Options("single"), token)).Status);
                    Assert.Equal(Elsa.Activities.EventReplyStatus.Refused,
                        (await events.RequestAsync(key, payload, Options("invalid-mode") with { StartWithoutReply = true }, token)).Status);
                    foreach (var actor in actors.Values)
                        Assert.Equal(Contract.ActorStatus.Running, (await runs.GetAsync(actor, token)).Run!.Value.View.Header.Status);

                    var cohort = Options("cohort") with { AllowMultipleWaiters = true };
                    var reply = await events.RequestAsync(key, payload, cohort, token);
                    Assert.Equal(Elsa.Activities.EventReplyStatus.Ended, reply.Status);
                    foreach (var actor in actors.Values)
                        await UntilAsync(async () =>
                        {
                            var header = (await runs.GetAsync(actor, token)).Run!.Value.View.Header;
                            if (header.Status != Contract.ActorStatus.Finished) return false;
                            var output = await runs.ReadTerminalOutputAsync(actor, header.EndedAt!.Value, true, token);
                            Assert.Equal("held-cohort", JsonNode.Parse(output!.Values!)!["seen"]!.GetValue<string>());
                            return true;
                        });
                    Assert.Equal(Elsa.Activities.EventReplyStatus.NoReceiver,
                        (await events.RequestAsync(key, payload, Options("no-waiter") with { AllowMultipleWaiters = true }, token)).Status);

                    await ExecuteAsync(app, publisher);
                    await UntilAsync(async () =>
                    {
                        var count = 0;
                        await foreach (var (_, _) in runs.ListAsync(Definition, token)) count++;
                        Assert.InRange(count, 0, 1);
                        return count == 1;
                    });
                }
                finally
                {
                    await app.StopAsync(CancellationToken.None);
                    await shell.StopAsync(CancellationToken.None);
                }
                return;
            }

            if (registeredEvents)
            {
                static ExecutableNode Catch(string id, string? correlation, DateTimeOffset? expires = null) =>
                    Node(id, Types.Event,
                        [Literal("EventName", "Changed", "String"), Literal("CorrelationId", correlation, "String"),
                            Literal("CanStartWorkflow", false, "Boolean"), Literal("ExpiresAt", expires, "DateTimeOffset")]);
                static ExecutableNode Send(string id, string? correlation, string? payload, bool local = false) =>
                    Node(id, Types.PublishEvent,
                        [Literal("EventName", "Changed", "String"), Literal("CorrelationId", correlation, "String"),
                            Literal("Payload", payload), Literal("IsLocalEvent", local, "Boolean")]);
                static WorkflowExecutable Catcher(string id, string? correlation, DateTimeOffset? expires = null) =>
                    ExecutableOf(id, id, Sequence("body", Catch("wait", correlation, expires),
                        SetOutput("seen", "seen", Result("value", "wait", "Payload"))));

                var matching = Catcher("matching", " blue ");
                var other = Catcher("other", "green", DateTimeOffset.UtcNow.AddMinutes(10));
                var unscoped = Catcher("unscoped", "  ");
                var expired = Catcher("expired", "blue", DateTimeOffset.UnixEpoch);
                var invalidDeadline = ExecutableOf("invalid-deadline", "invalid-deadline", Node("wait", Types.Event,
                    [Literal("EventName", "Changed", "String"), Literal("CanStartWorkflow", false, "Boolean"),
                        Literal("ExpiresAt", "invalid", "String")]));
                var correlated = ExecutableOf("correlated", "correlated", Send("send", "blue", "exact"));
                var broadcast = ExecutableOf("broadcast", "broadcast", Send("send", null, null));
                static WorkflowExecutable Local(string id, string? correlation) =>
                    ExecutableOf(id, id, Sequence("body", Node("fork", Types.Parallel,
                        structure: Structure("elsa.parallel.structure", new
                        {
                            branches = new[]
                            {
                                new { name = "left", activity = "wait" },
                                new { name = "middle", activity = "also-wait" },
                                new { name = "right", activity = "send" }
                            }
                        }),
                        slots: [Slot("Parallel.Branch[left]", Catch("wait", "green")),
                            Slot("Parallel.Branch[middle]", Catch("also-wait", "green")),
                            Slot("Parallel.Branch[right]", Send("send", correlation, "inside", local: true))]),
                    SetOutput("seen", "seen", Result("value", "wait", "Payload")),
                    SetOutput("also", "also", Result("value", "also-wait", "Payload"))));
                var local = Local("local-correlated", "green");
                var localBroadcast = Local("local-broadcast", null);

                gate.Hold = false;
                var checkpoints = new Dictionary<string, (Contract.ActorRef Actor, string State)>(StringComparer.Ordinal);
                async Task<Contract.ActorHeader?> ReadRun(KernelRuns reads, WorkflowExecutable executable)
                {
                    await foreach (var (actor, _) in reads.ListAsync(executable.Identity.DefinitionId, token))
                        return actor.Header;
                    return null;
                }

                await using (var app = OpenShell())
                {
                    var services = app.Services.GetRequiredService<IServiceScopeFactory>();
                    await MigrateAsync(services);
                    var shell = app.Services.GetRequiredService<KernelShellRuntime>();
                    await shell.StartAsync(token);
                    try
                    {
                        await app.StartAsync(token);
                        foreach (var executable in new[] { first, matching, other, unscoped, expired, invalidDeadline, correlated, broadcast, local, localBroadcast })
                        {
                            var activated = await PublishAsync(services, executable, 0, null);
                            Assert.True(activated.Succeeded, activated.Failure?.Message);
                            if (executable == first)
                            {
                                var generation = Assert.IsType<RuntimeKernelEventPublication>(await ReadGenerationAsync(services, activated.Slot));
                                Assert.Equal("start", Assert.Single(generation.Entries).Node);
                            }
                        }

                        var runs = app.Services.GetRequiredService<KernelRuns>();
                        await ExecuteAsync(app, invalidDeadline);
                        await UntilAsync(async () =>
                        {
                            if (await ReadRun(runs, invalidDeadline) is not { Status: Contract.ActorStatus.Faulted } faulted) return false;
                            Assert.Equal("event.deadline-invalid", (await runs.GetAsync(faulted.Ref, token)).Run!.Value.Run.SubStatus);
                            return true;
                        });

                        foreach (var waiter in new[] { matching, other, unscoped, expired })
                        {
                            await ExecuteAsync(app, waiter);
                            await UntilAsync(async () =>
                            {
                                if (await ReadRun(runs, waiter) is not { Status: Contract.ActorStatus.Running } actor) return false;
                                var state = await runs.ReadCommittedStateAsync(actor.Ref, token);
                                if (state?.State?.Contains("event:Changed", StringComparison.Ordinal) != true) return false;
                                Assert.Contains("RegisteredWaitInputs", state.State, StringComparison.Ordinal);
                                checkpoints.Add(waiter.Identity.DefinitionId, (actor.Ref, state.State!));
                                return true;
                            });
                        }
                    }
                    finally { await shell.StopAsync(CancellationToken.None); }
                }

                await using var reopened = OpenShell();
                var reopenedShell = reopened.Services.GetRequiredService<KernelShellRuntime>();
                await reopenedShell.StartAsync(token);
                try
                {
                    await reopened.StartAsync(token);
                    var runs = reopened.Services.GetRequiredService<KernelRuns>();
                    foreach (var (actor, state) in checkpoints.Values)
                        Assert.Equal(state, (await runs.ReadCommittedStateAsync(actor, token))?.State);

                    async Task<JsonObject> AssertFinished(WorkflowExecutable executable, string? expected)
                    {
                        Contract.ActorHeader? finished = null;
                        await UntilAsync(async () =>
                        {
                            finished = await ReadRun(runs, executable);
                            Assert.True(finished?.Status != Contract.ActorStatus.Faulted, finished?.Fault);
                            return finished?.Status == Contract.ActorStatus.Finished;
                        });
                        var output = await runs.ReadTerminalOutputAsync(finished!.Ref, finished.EndedAt!.Value, true, token);
                        var values = Assert.IsType<JsonObject>(JsonNode.Parse(output!.Values!));
                        Assert.True(values.ContainsKey("seen"));
                        Assert.Equal(expected, values["seen"]?.GetValue<string>());
                        return values;
                    }

                    await ExecuteAsync(reopened, correlated);
                    await AssertFinished(matching, "exact");
                    Assert.Equal(Contract.ActorStatus.Running, (await ReadRun(runs, other))!.Status);
                    Assert.Equal(Contract.ActorStatus.Running, (await ReadRun(runs, unscoped))!.Status);
                    Assert.Equal(Contract.ActorStatus.Running, (await ReadRun(runs, expired))!.Status);
                    Assert.Null(await ReadRun(runs, first));
                    foreach (var publisher in new[] { local, localBroadcast })
                    {
                        await ExecuteAsync(reopened, publisher);
                        var localOutput = await AssertFinished(publisher, "inside");
                        Assert.Equal("inside", localOutput["also"]?.GetValue<string>());
                        Assert.Equal(Contract.ActorStatus.Running, (await ReadRun(runs, other))!.Status);
                        Assert.Equal(Contract.ActorStatus.Running, (await ReadRun(runs, unscoped))!.Status);
                        Assert.Null(await ReadRun(runs, first));
                    }
                    await ExecuteAsync(reopened, broadcast);
                    await AssertFinished(other, null);
                    await AssertFinished(unscoped, null);
                    await AssertFinished(first, null);
                    Assert.Equal(Contract.ActorStatus.Running, (await ReadRun(runs, expired))!.Status);
                }
                finally { await reopenedShell.StopAsync(CancellationToken.None); }
                return;
            }

            if (verifyFreshKey)
            {
                var key = moduleKey ? ModuleKeyProducer.Key : "event:Changed";
                var publisher = moduleKey
                    ? ExecutableOf("module-key-producer", "module-key-producer", Node("emit", ModuleKeyProducer.Type, []))
                    : Producer("stock-key-producer", "module-key");
                WorkflowActivationSlot selectedSlot;
                await using (var app = OpenShell())
                {
                    var services = app.Services.GetRequiredService<IServiceScopeFactory>();
                    await MigrateAsync(services);
                    var shell = app.Services.GetRequiredService<KernelShellRuntime>();
                    await shell.StartAsync(token);
                    try
                    {
                        var activation = await PublishAsync(services, first, 0, null);
                        Assert.True(activation.Succeeded, activation.Failure?.Message);
                        selectedSlot = activation.Slot;
                        var stored = Assert.IsType<RuntimeKernelEventPublication>(await ReadGenerationAsync(services, selectedSlot));
                        var entry = Assert.Single(stored.Entries);
                        Assert.Equal("start", entry.Node);
                        Assert.Equal(key, entry.Name);
                        Assert.Equal(key, JsonSerializer.SerializeToElement(entry).GetProperty("Key").GetString());
                        var index = moduleKey ? Assert.IsType<ModuleKeyIndex>(app.Services.GetRequiredService<Elsa.Activities.ITriggerIndex>()) : null;
                        var activationSnapshot = index?.Latest;
                        if (moduleKey)
                            Assert.Equal(key, Assert.Single(Assert.IsType<IndexSnapshot>(activationSnapshot).Triggers).Start?.Key);
                        Assert.True((await PublishAsync(services, publisher, 0, null)).Succeeded);
                        if (index is not null)
                            Assert.True(index.Latest!.Generation > activationSnapshot!.Generation);
                    }
                    finally { await shell.StopAsync(CancellationToken.None); }
                }

                await using var reopened = OpenShell();
                var owner = reopened.Services.GetRequiredService<KernelShellRuntime>();
                await owner.StartAsync(token);
                try
                {
                    await reopened.StartAsync(token);
                    if (moduleKey)
                    {
                        var index = Assert.IsType<ModuleKeyIndex>(reopened.Services.GetRequiredService<Elsa.Activities.ITriggerIndex>());
                        var restored = Assert.Single(index.Latest!.Triggers);
                        Assert.Equal(first.Identity.ArtifactId, restored.Workflow);
                        Assert.Equal(key, restored.Start?.Key);
                    }
                    gate.Hold = false;
                    await ExecuteAsync(reopened, publisher);
                    var runs = reopened.Services.GetRequiredService<KernelRuns>();
                    await UntilAsync(async () =>
                    {
                        await foreach (var (actor, run) in runs.ListAsync(Definition, token))
                        {
                            if (actor.Header.Status != Contract.ActorStatus.Finished) continue;
                            Assert.Equal(first.Identity.ArtifactId, run.Workflow);
                            Assert.Equal(selectedSlot.SlotId, run.PublishedStart?.SlotId);
                            Assert.Equal(selectedSlot.Revision, run.PublishedStart?.SlotRevision);
                            Assert.Equal(selectedSlot.ActiveActivationId, run.PublishedStart?.ActivationId);
                            var output = await runs.ReadTerminalOutputAsync(actor.Header.Ref, actor.Header.EndedAt!.Value, true, token);
                            Assert.Equal("module-key", JsonNode.Parse(output!.Values!)!["seen"]!.GetValue<string>());
                            return true;
                        }
                        return false;
                    });
                }
                finally { await owner.StopAsync(CancellationToken.None); }
                return;
            }

            if (waitOnly)
            {
                await using var app = OpenShell(priorCapabilities: true);
                Assert.False(app.Services.GetRequiredService<KernelShellStorage>().TakesEventStarts);
                var services = app.Services.GetRequiredService<IServiceScopeFactory>();
                await MigrateAsync(services);

                var refused = await PublishAsync(services, first, 0, null);
                Assert.False(refused.Succeeded);
                Assert.Equal(PublicationFailureCodes.DefinitionUnsupported, refused.Failure!.Code);
                Assert.Contains("does not support stored Event starts", refused.Failure.Message, StringComparison.Ordinal);
                Assert.Null(refused.Slot.ActiveActivationId);
                Assert.Null(await ReadGenerationAsync(services, refused.Slot));
                await using var read = await services.CreateAsyncScopeAsync(Persistence);
                var references = read.ServiceProvider.GetRequiredService<IWorkflowExecutableSourceReferenceStore>();
                Assert.Null(await references.FindAsync("activation-ref:publish-subscriber-flowchart", token));

                var waiter = ExecutableOf("wait-only", "wait-only", Sequence("sequence",
                    WriteLine("before", Literal("text", "before")),
                    Node("wait", Types.Event, [Literal("EventName", "Changed", "String")]),
                    decisionRefusal switch
                    {
                        "decisions.republish-required" => MappingDecisionBindingsTests.ProtectedDecision(),
                        "decisions.forbidden" => MappingDecisionBindingsTests.AuthorizedDecision(Persistence.Value),
                        _ => SetOutput("seen", "seen", Result("value", "wait", "Payload"))
                    }));
                var accepted = await PublishAsync(services, waiter, 0, null);
                Assert.True(accepted.Succeeded, accepted.Failure?.Message);
                Assert.NotNull(accepted.Slot.ActiveActivationId);
                Assert.Null(await ReadGenerationAsync(services, accepted.Slot));
                var shell = app.Services.GetRequiredService<KernelShellRuntime>();
                Contract.ActorRef? waiting = null;
                await shell.StartAsync(token);
                try
                {
                    await app.StartAsync(token);
                    await ExecuteAsync(app, waiter);
                    var runs = app.Services.GetRequiredService<KernelRuns>();
                    await UntilAsync(async () =>
                    {
                        await foreach (var (actor, _) in runs.ListAsync(waiter.Identity.DefinitionId, token))
                        {
                            var checkpoint = await runs.ReadCommittedStateAsync(actor.Header.Ref, token);
                            if (checkpoint?.State?.Contains("event:Changed", StringComparison.Ordinal) != true) continue;
                            waiting = actor.Header.Ref;
                            return true;
                        }
                        return false;
                    });
                }
                finally
                {
                    await app.StopAsync(CancellationToken.None);
                    await shell.StopAsync(CancellationToken.None);
                }

                if (permission is not null)
                {
                    Assert.Empty(permission.Requests);
                    permission.Revoke();
                }
                await using var reopened = OpenShell(priorCapabilities: true);
                var owner = reopened.Services.GetRequiredService<KernelShellRuntime>();
                await owner.StartAsync(token);
                try
                {
                    await reopened.StartAsync(token);
                    var runs = reopened.Services.GetRequiredService<KernelRuns>();
                    var committed = await runs.ReadCommittedStateAsync(waiting!.Value, token);
                    Assert.Contains("event:Changed", committed?.State, StringComparison.Ordinal);
                    var events = reopened.Services.GetRequiredService<Elsa.Activities.IWorkflowEvents>();
                    var reply = await events.RequestAsync("event:Changed", JsonSerializer.SerializeToElement("from-module"),
                        new("wait-only", DateTimeOffset.UtcNow.AddSeconds(5)), token);
                    Assert.Equal(Elsa.Activities.EventReplyStatus.Ended, reply.Status);
                    Assert.Equal(waiting!.Value.Id, reply.RunId);
                    var run = (await runs.GetAsync(waiting.Value, token)).Run!.Value;
                    if (decisionRefusal is not null)
                    {
                        Assert.Equal(Elsa.Activities.EventRunStatus.Faulted, reply.RunStatus);
                        Assert.Equal(decisionRefusal, run.Run.SubStatus);
                        if (permission is not null)
                        {
                            var current = Assert.Single(permission.Requests);
                            Assert.Equal((Persistence.Value, "accepted", "asset"), (current.TenantId, current.SubjectId, current.Resource));
                        }
                    }
                    else
                    {
                        Assert.Equal(Elsa.Activities.EventRunStatus.Finished, reply.RunStatus);
                        var output = await runs.ReadTerminalOutputAsync(waiting.Value, run.View.Header.EndedAt!.Value, true, token);
                        Assert.Equal("from-module", JsonNode.Parse(output!.Values!)!["seen"]!.GetValue<string>());
                    }
                    Assert.Equal(Elsa.Activities.EventReplyStatus.NoReceiver,
                        (await events.RequestAsync("event:Changed", null, new("no-receiver", DateTimeOffset.UtcNow.AddSeconds(5)), token)).Status);
                    await foreach (var (actor, _) in runs.ListAsync(Definition, token))
                        Assert.Fail($"An unsupported start created {actor.Header.Ref}.");
                }
                finally { await owner.StopAsync(CancellationToken.None); }
                return;
            }

            if (registryUpgrade)
            {
                await CheckInactiveRegistryPublicationAsync();
                return;
            }

            if (adoption is { } cutover)
            {
                await RaceAdoptionAsync(cutover.Startup, cutover.AfterAdoption);
                return;
            }
            if (adoptStock)
            {
                await AdoptStockAsync();
                return;
            }
            if (verifyHistoricalModuleKey)
            {
                await CheckHistoricalModuleKeyAsync();
                return;
            }

            await using (var firstApp = OpenShell())
            {
                var services = firstApp.Services.GetRequiredService<IServiceScopeFactory>();
                await MigrateAsync(services);
                var shell = firstApp.Services.GetRequiredService<KernelShellRuntime>();
                await shell.StartAsync(token);
                try
                {
                    await firstApp.StartAsync(token);
                    if (shipped) await CheckGenericStartRefusedAsync(firstApp);
                    original = await PublishAsync(services, first, 0, null);
                    Assert.True(original.Succeeded, original.Failure?.Message);
                    var unsupported = await PublishAsync(services, ephemeral, 0, null);
                    Assert.False(unsupported.Succeeded);
                    Assert.Null(unsupported.Slot.ActiveActivationId);
                    Assert.Contains("Balanced or Durable persistence", unsupported.Failure!.Message, StringComparison.Ordinal);
                    foreach (var emitter in new[] { producer, nextProducer, wrongName })
                        Assert.True((await PublishAsync(services, emitter, 0, null)).Succeeded);
                    await ExecuteAsync(firstApp, producer);
                    var port = firstApp.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant);
                    await UntilAsync(async () => (await port.ListAsync(null, token)) is
                        [{ Revision: var revision, Registration: { ArtifactId: "subscriber-flowchart", Mode: "Durable" } }] &&
                        revision == original.Slot.Revision);
                    await using var read = await services.CreateAsyncScopeAsync(Persistence);
                    Assert.Null(await read.ServiceProvider.GetRequiredService<IRuntimeKernelEventPublicationStore>()
                        .FindAsync(Scope with { TenantId = "different" }, original.Slot.SlotId, original.Slot.Revision, token));
                }
                finally { await shell.StopAsync(token); }
            }

            // The slot commits with the exact new desired registration, but no provider reply reaches the publisher.
            // Retrying after a full restart recovers that same generation, while the earlier selected target is still old.
            PublicationActivationResult interrupted;
            await using (var staging = OpenShell())
            {
                var storage = staging.Services.GetRequiredService<KernelShellStorage>();
                await storage.InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                gate.InterruptRevision = original.Slot.Revision + 1;
                interrupted = await PublishAsync(staging.Services.GetRequiredService<IServiceScopeFactory>(),
                    replacement, original.Slot.Revision, Tenant.Tenant);
                Assert.False(interrupted.Succeeded);
                Assert.Equal(PublicationFailureCodes.ProjectionActivationFailed, interrupted.Failure!.Code);
                Assert.Equal(PublicationStatus.Candidate, interrupted.Publication.Status);
                Assert.True(interrupted.Slot.Revision > original.Slot.Revision, interrupted.Failure.Message);
                Assert.False(await storage.BindEventStarts(Tenant).ConfirmDrainedAsync(original.Slot.SlotId, original.Slot.Revision, token));
                await using var read = await staging.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                var roots = await read.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().ListMaterialRetentionRootIdsAsync(token);
                Assert.Contains(first.Identity.ArtifactId, roots);
                Assert.Contains(replacement.Identity.ArtifactId, roots);
            }

            gate.DefaultMode = PersistenceMode.Durable;
            await using (var restarted = OpenShell())
            {
                var restartedShell = restarted.Services.GetRequiredService<KernelShellRuntime>();
                await restartedShell.StartAsync(token);
                try
                {
                    await restarted.StartAsync(token);
                    if (shipped) await CheckGenericStartRefusedAsync(restarted);
                    var services = restarted.Services.GetRequiredService<IServiceScopeFactory>();
                    await using (var owner = await services.CreateAsyncScopeAsync(Persistence))
                    {
                        var serving = await owner.ServiceProvider.GetRequiredService<PublicationActivator>()
                            .CompleteAsync(Definition, KernelServing.DefaultSlotName, token);
                        Assert.True(serving.Succeeded, serving.Failure?.Message);
                        Assert.Equal(interrupted.Slot.Revision, serving.Slot.Revision);
                        Assert.Equal(PublicationStatus.Active, serving.Publication!.Status);
                        Assert.Equal(interrupted.Publication.PublicationId, serving.Publication.PublicationId);
                        var old = await owner.ServiceProvider.GetRequiredService<IPublicationRecordStore>()
                            .FindAsync(original.Publication.PublicationId, token);
                        Assert.Equal(PublicationStatus.Retired, old!.Status);
                    }
                    var pendingStarts = Assert.IsAssignableFrom<IOrderedEventStartAdmissions>(
                        restarted.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant));
                    var firstTail = await pendingStarts.ReadPendingTailAsync(token);
                    var olderTarget = Assert.Single(await pendingStarts.ReadPendingPageAsync(0, firstTail, 1, token));
                    Assert.Equal(first.Identity.ArtifactId, olderTarget.Target.Registration.ArtifactId);
                    await ExecuteAsync(restarted, wrongName);
                    await ExecuteAsync(restarted, nextProducer);
                    await UntilAsync(async () => await pendingStarts.ReadPendingTailAsync(token) > firstTail);
                    var nextTail = await pendingStarts.ReadPendingTailAsync(token);
                    var frozen = Assert.Single(await pendingStarts.ReadPendingPageAsync(0, firstTail, 16, token));
                    Assert.Equal(olderTarget, frozen);
                    var newerTarget = Assert.Single(await pendingStarts.ReadPendingPageAsync(firstTail, nextTail, 16, token));
                    Assert.Equal(replacement.Identity.ArtifactId, newerTarget.Target.Registration.ArtifactId);

                    // The older target uses its complete item deadline. The relay must still visit and settle its healthy suffix.
                    gate.BlockedTarget = olderTarget.Target.Id;
                    gate.Hold = false;
                    var runs = restarted.Services.GetRequiredService<KernelRuns>();
                    await gate.TimedOut.Task.WaitAsync(token);
                    await UntilAsync(async () =>
                    {
                        await foreach (var (actor, run) in runs.ListAsync(Definition, token))
                            if (run.Workflow == replacement.Identity.ArtifactId && actor.Header.Status == Contract.ActorStatus.Finished)
                                return true;
                        return false;
                    });
                    Assert.Equal(olderTarget, Assert.Single(await pendingStarts.ReadPendingPageAsync(0, firstTail, 16, token)));
                    gate.BlockedTarget = null;
                    await UntilAsync(async () =>
                    {
                        var seen = new Dictionary<string, string?>(StringComparer.Ordinal);
                        await foreach (var (actor, run) in runs.ListAsync(Definition, token))
                        {
                            if (actor.Header.Status != Contract.ActorStatus.Finished) return false;
                            var output = await runs.ReadTerminalOutputAsync(actor.Header.Ref, actor.Header.EndedAt!.Value, true, token);
                            if (output?.Values is not { } json) return false;
                            var journal = await runs.ReadSequencedJournalAsync(actor.Header.Ref, 0, null, 100, token);
                            var eventRevision = Assert.Single(journal!.Items.Where(item => Completed(item, "start"))).Revision;
                            var outputRevision = Assert.Single(journal.Items.Where(item => Completed(item, "seen"))).Revision;
                            if (run.Workflow == first.Identity.ArtifactId) Assert.True(outputRevision > eventRevision);
                            else Assert.Equal(eventRevision, outputRevision);
                            Assert.True(seen.TryAdd(run.Workflow, JsonNode.Parse(json)!["seen"]?.GetValue<string>()), "duplicate subscriber birth");
                        }
                        if (seen.Count < 2) return false;
                        Assert.Equal(2, seen.Count);
                        Assert.Equal("old", seen[first.Identity.ArtifactId]);
                        Assert.Null(seen[replacement.Identity.ArtifactId]);
                        return true;
                    });
                    await UntilAsync(async () =>
                    {
                        await using var read = await services.CreateAsyncScopeAsync(Persistence);
                        var publications = read.ServiceProvider.GetRequiredService<IRuntimeKernelEventPublicationStore>();
                        return await publications.FindAsync(Scope, original.Slot.SlotId, original.Slot.Revision, token) is null;
                    });
                }
                finally { await restartedShell.StopAsync(token); }
            }

            await using (var staging = OpenShell())
            {
                var storage = staging.Services.GetRequiredService<KernelShellStorage>();
                await storage.InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                gate.InterruptRevision = interrupted.Slot.Revision + 1;
                gate.FailBeforeCommit = true;
                await using var scope = await staging.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                var unpublish = scope.ServiceProvider.GetRequiredService<UnpublishPublicationSlotRequestHandler>();
                await Assert.ThrowsAsync<PublicationActivationException>(() => unpublish.UnpublishAsync(Definition, KernelServing.DefaultSlotName, token));
                Assert.False(await storage.BindEventStarts(Tenant)
                    .ConfirmDrainedAsync(interrupted.Slot.SlotId, interrupted.Slot.Revision, token));
            }

            await using (var final = OpenShell())
            {
                var shell = final.Services.GetRequiredService<KernelShellRuntime>();
                await shell.StartAsync(token);
                try
                {
                    var port = final.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant);
                    Assert.True(await port.ConfirmDrainedAsync(interrupted.Slot.SlotId, interrupted.Slot.Revision, token));
                    await using var scope = await final.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                    var unpublish = scope.ServiceProvider.GetRequiredService<UnpublishPublicationSlotRequestHandler>();
                    var tombstone = await unpublish.UnpublishAsync(Definition, KernelServing.DefaultSlotName, token);
                    Assert.Null(tombstone.ActiveActivationId);
                    Assert.Equal(interrupted.Slot.Revision + 1, tombstone.Revision);
                    var retired = await scope.ServiceProvider.GetRequiredService<IPublicationRecordStore>()
                        .FindAsync(interrupted.Publication.PublicationId, token);
                    Assert.Equal(PublicationStatus.Retired, retired!.Status);
                }
                finally { await shell.StopAsync(token); }
            }

            await using (var withdrawal = OpenShell())
            {
                var storage = withdrawal.Services.GetRequiredService<KernelShellStorage>();
                await storage.InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                var services = withdrawal.Services.GetRequiredService<IServiceScopeFactory>();
                var subscriber = ExecutableOf("subscriber-withdrawal", Definition,
                    Node("start", Types.Event, [Literal("EventName", "Changed", "String")]));
                var registered = await PublishAsync(services, subscriber, interrupted.Slot.Revision + 1, Tenant.Tenant);
                Assert.True(registered.Succeeded, registered.Failure?.Message);
                var port = storage.BindEventStarts(Tenant);
                Assert.False(await port.ConfirmDrainedAsync(registered.Slot.SlotId, registered.Slot.Revision, token));

                gate.InterruptRevision = registered.Slot.Revision + 1;
                var plain = ExecutableOf("subscriber-without-event", Definition, SetOutput("seen", "seen", Literal("value", "plain")));
                var pending = await PublishAsync(services, plain, registered.Slot.Revision, Tenant.Tenant);
                Assert.False(pending.Succeeded);
                Assert.Equal(PublicationStatus.Candidate, pending.Publication.Status);
                Assert.Equal(registered.Slot.Revision + 1, pending.Slot.Revision);
                Assert.False(await port.ConfirmDrainedAsync(registered.Slot.SlotId, registered.Slot.Revision, token));

                await using var scope = await services.CreateAsyncScopeAsync(Persistence);
                var deactivated = await scope.ServiceProvider.GetRequiredService<UnpublishPublicationSlotRequestHandler>()
                    .UnpublishAsync(Definition, KernelServing.DefaultSlotName, token);
                Assert.Null(deactivated.ActiveActivationId);
                Assert.Equal(pending.Slot.Revision + 1, deactivated.Revision);
                var publications = scope.ServiceProvider.GetRequiredService<IRuntimeKernelEventPublicationStore>();
                var tombstone = await publications.FindAsync(Scope, deactivated.SlotId, deactivated.Revision, token);
                Assert.NotNull(tombstone);
                Assert.Null(tombstone.Source);
                Assert.True(await port.ConfirmDrainedAsync(registered.Slot.SlotId, registered.Slot.Revision, token));
            }

            await CheckStartupSupersessionAsync(afterProvider: false);
            await CheckStartupSupersessionAsync(afterProvider: true);
            await CheckActiveStartupSupersessionAsync();
            await CheckCurrentStartupConflictAsync();

            async Task CheckStartupSupersessionAsync(bool afterProvider)
            {
                var definition = afterProvider ? "startup-successor-ack" : "startup-successor-stale";
                var previous = ExecutableOf(definition + "-previous", definition,
                    Node("start", Types.Event, [Literal("EventName", "Changed", "String")]));
                var successor = ExecutableOf(definition + "-new", definition,
                    Node("start", Types.Event, [Literal("EventName", "Changed", "String")]));
                await using var competitor = OpenShell();
                var storage = competitor.Services.GetRequiredService<KernelShellStorage>();
                await storage.InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                var competitorScopes = competitor.Services.GetRequiredService<IServiceScopeFactory>();
                var published = await PublishAsync(competitorScopes, previous, 0, Tenant.Tenant);
                Assert.True(published.Succeeded, published.Failure?.Message);
                await using var competition = await competitorScopes.CreateAsyncScopeAsync(Persistence);
                var services = competition.ServiceProvider;
                gate.InterruptRevision = published.Slot.Revision + 1;
                gate.FailBeforeCommit = true;
                await Assert.ThrowsAsync<PublicationActivationException>(() => services.GetRequiredService<UnpublishPublicationSlotRequestHandler>()
                    .UnpublishAsync(definition, KernelServing.DefaultSlotName, token));
                var reviewed = await services.GetRequiredService<IWorkflowActivationAuthority>()
                    .FindAsync(definition, KernelServing.DefaultSlotName, token);
                Assert.NotNull(reviewed);
                Assert.Null(reviewed.ActiveActivationId);
                var publications = services.GetRequiredService<IRuntimeKernelEventPublicationStore>();
                var through = await publications.ReadScanTailAsync(Scope, token);
                Assert.Contains(await publications.ListScanAsync(Scope, false, 0, through, 16, token),
                    item => item.Publication.SlotId == reviewed.SlotId && item.Publication.Revision == reviewed.Revision);

                var race = new ApplyRace(reviewed.SlotId, reviewed.Revision, afterProvider, async () =>
                {
                    if (afterProvider) gate.InterruptRevision = reviewed.Revision + 1;
                    var result = await PublishAsync(competitorScopes, successor, reviewed.Revision, Tenant.Tenant);
                    Assert.Equal(!afterProvider, result.Succeeded);
                    Assert.Equal(reviewed.Revision + 1, result.Slot.Revision);
                    if (afterProvider) Assert.Equal(PublicationStatus.Candidate, result.Publication.Status);
                });
                gate.Race = race;
                await using var starting = OpenShell();
                var startup = starting.Services.GetRequiredService<KernelShellRuntime>();
                await startup.StartAsync(token);
                try
                {
                    Assert.Equal(afterProvider ? EventRegistrationResult.Applied : EventRegistrationResult.Stale, race.Observed);
                    var current = await publications.FindCurrentAsync(Scope, reviewed.SlotId, token);
                    Assert.Equal(reviewed.Revision + 1, current!.Revision);
                    Assert.Equal(successor.Identity.ArtifactId, current.Source!.Executable.ArtifactId);
                    var currentThrough = await publications.ReadScanTailAsync(Scope, token);
                    Assert.True(currentThrough > through);
                    Assert.DoesNotContain(await publications.ListScanAsync(Scope, false, 0, currentThrough, 16, token),
                        item => item.Publication.SlotId == current.SlotId);
                    Assert.Equal(EventRegistrationResult.Stale,
                        await starting.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant)
                            .ApplyAsync(reviewed.SlotId, reviewed.Revision, [], token));

                    if (!afterProvider)
                    {
                        await using var serving = await starting.Services.GetRequiredService<IServiceScopeFactory>()
                            .CreateAsyncScopeAsync(Persistence);
                        var currentServices = serving.ServiceProvider;
                        var unpublish = new UnpublishPublicationSlotRequestHandler(new SlotSnapshot(reviewed),
                            currentServices.GetRequiredService<IWorkflowActivationCoordinator>(), currentServices.GetRequiredService<IPublicationRecordStore>(),
                            currentServices.GetRequiredService<IWorkflowExecutableStore>(), currentServices.GetRequiredService<IWorkflowExecutableSourceReferenceStore>(),
                            TimeProvider.System);
                        var refusal = await Assert.ThrowsAsync<PublicationActivationException>(() =>
                            unpublish.UnpublishAtRevisionAsync(definition, KernelServing.DefaultSlotName, reviewed.Revision, token));
                        Assert.Equal(PublicationFailureCodes.SlotRevisionConflict, refusal.Code);
                        var stillServing = await services.GetRequiredService<IWorkflowActivationAuthority>()
                            .FindAsync(definition, KernelServing.DefaultSlotName, token);
                        Assert.Equal(current.Source.ActivationId, stillServing!.ActiveActivationId);
                    }
                }
                finally { await startup.StopAsync(token); }
            }

            async Task CheckActiveStartupSupersessionAsync()
            {
                const string definition = "startup-active-slot";
                var executable = ExecutableOf(definition, definition,
                    Node("start", Types.Event, [Literal("EventName", "Changed", "String")]));
                await using var competitor = OpenShell();
                await competitor.Services.GetRequiredService<KernelShellStorage>().InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                var competitorScopes = competitor.Services.GetRequiredService<IServiceScopeFactory>();
                gate.InterruptRevision = 1;
                gate.FailBeforeCommit = true;
                var pending = await PublishAsync(competitorScopes, executable, 0, Tenant.Tenant);
                Assert.False(pending.Succeeded);
                Assert.NotNull(pending.Slot.ActiveActivationId);

                var race = new ApplyRace(pending.Slot.SlotId, pending.Slot.Revision, false, async () =>
                {
                    await using var scope = await competitorScopes.CreateAsyncScopeAsync(Persistence);
                    var withdrawn = await scope.ServiceProvider.GetRequiredService<UnpublishPublicationSlotRequestHandler>()
                        .UnpublishAsync(definition, KernelServing.DefaultSlotName, token);
                    Assert.Null(withdrawn.ActiveActivationId);
                    Assert.Equal(pending.Slot.Revision + 1, withdrawn.Revision);
                });
                gate.Race = race;
                await using var starting = OpenShell();
                var startup = starting.Services.GetRequiredService<KernelShellRuntime>();
                await startup.StartAsync(token);
                try
                {
                    Assert.Equal(EventRegistrationResult.Stale, race.Observed);
                    Assert.Null(starting.Services.GetRequiredService<KernelServing>().Find(pending.Slot.SlotId));
                }
                finally { await startup.StopAsync(token); }
            }

            async Task CheckInactiveRegistryPublicationAsync()
            {
                await using var old = OpenShell();
                var oldScopes = old.Services.GetRequiredService<IServiceScopeFactory>();
                await MigrateAsync(oldScopes);
                await old.Services.GetRequiredService<KernelShellStorage>().InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                gate.InterruptRevision = 1;
                gate.FailBeforeCommit = true;
                var retained = await PublishAsync(oldScopes, first, 0, Tenant.Tenant);
                Assert.False(retained.Succeeded);
                Assert.NotNull(retained.Slot.ActiveActivationId);

                await using var current = OpenShell(removedActivity: Types.Flowchart);
                var shell = current.Services.GetRequiredService<KernelShellRuntime>();
                await shell.StartAsync(token);
                try
                {
                    Assert.Null(current.Services.GetRequiredService<KernelServing>().Find(retained.Slot.SlotId));
                    var scopes = current.Services.GetRequiredService<IServiceScopeFactory>();
                    var republished = await PublishAsync(scopes, replacement, retained.Slot.Revision, Tenant.Tenant);
                    Assert.True(republished.Succeeded, republished.Failure?.Message);
                    var generation = await ReadGenerationAsync(scopes, republished.Slot);
                    Assert.Equal(replacement.Identity.ArtifactId, generation?.Source?.Executable.ArtifactId);
                }
                finally { await shell.StopAsync(token); }
            }

            async Task CheckCurrentStartupConflictAsync()
            {
                const string definition = "startup-current-conflict";
                var executable = ExecutableOf(definition, definition,
                    Node("start", Types.Event, [Literal("EventName", "Changed", "String")]));
                await using var staging = OpenShell();
                var storage = staging.Services.GetRequiredService<KernelShellStorage>();
                await storage.InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                var scopes = staging.Services.GetRequiredService<IServiceScopeFactory>();
                gate.InterruptRevision = 1;
                gate.FailBeforeCommit = true;
                var pending = await PublishAsync(scopes, executable, 0, Tenant.Tenant);
                Assert.False(pending.Succeeded);
                Assert.Equal(EventRegistrationResult.Applied, await storage.BindEventStarts(Tenant)
                    .ApplyAsync(pending.Slot.SlotId, pending.Slot.Revision, [], token));
                var relay = staging.Services.GetRequiredService<KernelEventPublicationRelay>();
                var conflict = await Assert.ThrowsAsync<InvalidOperationException>(() => relay.RestoreAsync(token));
                Assert.Contains(nameof(EventRegistrationResult.Conflict), conflict.Message, StringComparison.Ordinal);
            }

            async Task RaceAdoptionAsync(bool startup, bool afterAdoption)
            {
                PublicationActivationResult published;
                await using (var stock = OpenShell(priorCapabilities: true))
                {
                    var services = stock.Services.GetRequiredService<IServiceScopeFactory>();
                    await MigrateAsync(services);
                    published = await SeedHistoricalPublicationAsync(services, first);
                    Assert.True(published.Succeeded, published.Failure?.Message);
                    Assert.Null(await ReadGenerationAsync(services, published.Slot));
                }

                PublicationActivationResult? successor = null;
                var race = new AdoptionRace(published.Slot, afterAdoption, async observed =>
                {
                    // A republish advances both stores and drains the older generation while the exact read is pending.
                    // If this is the first read, the competitor also completes adoption as part of republishing.
                    await using var competitor = OpenShell();
                    var storage = competitor.Services.GetRequiredService<KernelShellStorage>();
                    await storage.InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                    var services = competitor.Services.GetRequiredService<IServiceScopeFactory>();
                    successor = await PublishAsync(services, replacement, published.Slot.Revision, null);
                    Assert.True(successor.Succeeded, successor.Failure?.Message);
                    var adopted = observed ?? Assert.IsType<RuntimeKernelEventPublication>(await ReadGenerationAsync(services, published.Slot));
                    Assert.Equal(published.Publication.PublicationId, adopted.Source!.ActivationId);
                    Assert.True(await storage.BindEventStarts(Tenant).ConfirmDrainedAsync(adopted.SlotId, adopted.Revision, token));
                    await using var drain = await services.CreateAsyncScopeAsync(Persistence);
                    Assert.True(await drain.ServiceProvider.GetRequiredService<IRuntimeKernelEventPublicationStore>()
                        .ReleaseDrainedAsync(adopted, token));
                    if (!afterAdoption)
                    {
                        var references = drain.ServiceProvider.GetRequiredService<IWorkflowExecutableSourceReferenceStore>();
                        var retired = await references.FindAsync(adopted.Source.ReferenceId, token);
                        Assert.NotNull(retired);
                        Assert.NotNull(retired.DeletedAt);
                        Assert.True(await references.TryDeleteDoomedAsync(retired, DateTimeOffset.UtcNow, token));
                    }
                });

                await using var adopting = OpenShell(adoptionRace: race);
                if (startup)
                {
                    var shell = adopting.Services.GetRequiredService<KernelShellRuntime>();
                    await shell.StartAsync(token);
                    try
                    {
                        Assert.NotNull(successor);
                        var serving = adopting.Services.GetRequiredService<KernelServing>().Find(published.Slot.SlotId);
                        Assert.Equal(successor.Slot.Revision, serving!.Revision);
                        Assert.Equal(successor.Slot.ActiveActivationId, serving.ActivationId);
                    }
                    finally { await shell.StopAsync(token); }
                }
                else
                {
                    await adopting.Services.GetRequiredService<KernelShellStorage>().InstallAsync(token, (_, _) => ValueTask.FromResult(false));
                    await using var caller = await adopting.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Persistence);
                    var result = await caller.ServiceProvider.GetRequiredService<PublicationActivator>()
                        .CompleteAsync(Definition, KernelServing.DefaultSlotName, token);
                    Assert.NotNull(successor);
                    Assert.False(result.Succeeded);
                    Assert.Equal(PublicationFailureCodes.ProjectionActivationFailed, result.Failure!.Code);
                    Assert.Contains("its Event serving could not be confirmed", result.Failure.Message, StringComparison.Ordinal);
                    Assert.Equal(published.Slot, result.Slot);
                }
            }

            async Task CheckHistoricalModuleKeyAsync()
            {
                WorkflowExecutable Subscriber(string artifact) => ExecutableOf(artifact, Definition,
                    Node("start", ModuleKeySubscriber.Type, [Literal("EventName", "Changed", "String")]));

                PublicationActivationResult historical;
                await using (var originalHost = OpenShell(priorCapabilities: true))
                {
                    var services = originalHost.Services.GetRequiredService<IServiceScopeFactory>();
                    await MigrateAsync(services);
                    historical = await SeedHistoricalPublicationAsync(services, Subscriber("historical-module-subscriber"));
                    Assert.True(historical.Succeeded, historical.Failure?.Message);
                    Assert.Null(await ReadGenerationAsync(services, historical.Slot));
                }

                await using var reopened = OpenShell();
                var owner = reopened.Services.GetRequiredService<KernelShellRuntime>();
                await owner.StartAsync(token);
                try
                {
                    var services = reopened.Services.GetRequiredService<IServiceScopeFactory>();
                    var served = reopened.Services.GetRequiredService<KernelServing>().Find(historical.Slot.SlotId);
                    Assert.NotNull(served);
                    Assert.Equal(historical.Slot.ActiveActivationId, served.ActivationId);
                    Assert.Equal(historical.Slot.Revision, served.Revision);
                    Assert.Null(await ReadGenerationAsync(services, historical.Slot));
                    var starts = reopened.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant);
                    Assert.Empty(await starts.ListAsync(null, token));

                    var published = await PublishAsync(services, Subscriber("fresh-module-subscriber"), historical.Slot.Revision, null);
                    Assert.True(published.Succeeded, published.Failure?.Message);
                    var generation = Assert.IsType<RuntimeKernelEventPublication>(await ReadGenerationAsync(services, published.Slot));
                    var entry = Assert.Single(generation.Entries);
                    Assert.Equal("start", entry.Node);
                    Assert.Equal(ModuleKeyProducer.Key, JsonSerializer.SerializeToElement(entry).GetProperty("Key").GetString());
                }
                finally { await owner.StopAsync(CancellationToken.None); }
            }

            async Task AdoptStockAsync()
            {
                PublicationActivationResult published;
                PublicationActivationResult excluded;
                await using (var stock = OpenShell(priorCapabilities: true))
                {
                    var services = stock.Services.GetRequiredService<IServiceScopeFactory>();
                    await MigrateAsync(services);
                    published = await SeedHistoricalPublicationAsync(services, first);
                    excluded = await SeedHistoricalPublicationAsync(services, ephemeral);
                    Assert.True(published.Succeeded, published.Failure?.Message);
                    Assert.True(excluded.Succeeded, excluded.Failure?.Message);
                    Assert.True((await PublishAsync(services, producer, 0, null)).Succeeded);
                    Assert.Null(await ReadGenerationAsync(services, published.Slot));
                    Assert.Null(await ReadGenerationAsync(services, excluded.Slot));
                }

                // The stock publications use the retained Runtime database. The shipped owner installs fresh
                // Actor Foundation storage and loses acknowledgment after its first provider registration.
                gate.InterruptRevision = published.Slot.Revision;
                RuntimeKernelEventPublication staged;
                await using (var interrupted = OpenShell())
                {
                    var shell = interrupted.Services.GetRequiredService<KernelShellRuntime>();
                    await Assert.ThrowsAsync<InvalidOperationException>(() => shell.StartAsync(token));
                    var services = interrupted.Services.GetRequiredService<IServiceScopeFactory>();
                    staged = Assert.IsType<RuntimeKernelEventPublication>(await ReadGenerationAsync(services, published.Slot));
                    Assert.Equal(published.Publication.PublicationId, staged.Source!.ActivationId);
                    Assert.Equal(published.Slot.Revision, staged.Revision);
                    Assert.Equal(PersistenceMode.Durable, staged.Source.Mode);
                    var entry = Assert.Single(staged.Entries);
                    Assert.Equal("Changed", entry.Name);
                    Assert.False(JsonSerializer.SerializeToElement(entry).TryGetProperty("Key", out _));
                    Assert.Null(await ReadGenerationAsync(services, excluded.Slot));
                }

                await using var owner = OpenShell();
                var installed = owner.Services.GetRequiredService<KernelShellRuntime>();
                await installed.StartAsync(token);
                try
                {
                    await owner.StartAsync(token);
                    var services = owner.Services.GetRequiredService<IServiceScopeFactory>();
                    await using (var read = await services.CreateAsyncScopeAsync(Persistence))
                    {
                        var authority = read.ServiceProvider.GetRequiredService<IWorkflowActivationAuthority>();
                        Assert.Equal(published.Slot, await authority.FindAsync(Definition, KernelServing.DefaultSlotName, token));
                        Assert.Equal(excluded.Slot, await authority.FindAsync(ephemeral.Identity.DefinitionId, KernelServing.DefaultSlotName, token));
                        var records = read.ServiceProvider.GetRequiredService<IPublicationRecordStore>();
                        Assert.Equal(published.Publication, await records.FindAsync(published.Publication.PublicationId, token));
                    }
                    var recovered = Assert.IsType<RuntimeKernelEventPublication>(await ReadGenerationAsync(services, published.Slot));
                    Assert.Equal(staged.Source, recovered.Source);
                    Assert.Equal(staged.Entries, recovered.Entries);
                    Assert.Null(await ReadGenerationAsync(services, excluded.Slot));

                    await ExecuteAsync(owner, producer);
                    var pending = Assert.IsAssignableFrom<IOrderedEventStartAdmissions>(
                        owner.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant));
                    await UntilAsync(async () => await pending.ReadPendingTailAsync(token) > 0);
                    var tail = await pending.ReadPendingTailAsync(token);
                    var target = Assert.Single(await pending.ReadPendingPageAsync(0, tail, 16, token));
                    Assert.Equal(published.Slot.SlotId, target.Target.Slot);
                    Assert.Equal(published.Slot.Revision, target.Target.Revision);
                    Assert.Equal(first.Identity.ArtifactId, target.Target.Registration.ArtifactId);
                    Assert.Equal("event:Changed", target.Target.Registration.Key);
                    gate.Hold = false;

                    var runs = owner.Services.GetRequiredService<KernelRuns>();
                    await UntilAsync(async () =>
                    {
                        await foreach (var (actor, run) in runs.ListAsync(Definition, token))
                            if (run.Workflow == first.Identity.ArtifactId && actor.Header.Status == Contract.ActorStatus.Finished)
                            {
                                var output = await runs.ReadTerminalOutputAsync(actor.Header.Ref, actor.Header.EndedAt!.Value, true, token);
                                Assert.Equal("old", JsonNode.Parse(output!.Values!)!["seen"]!.GetValue<string>());
                                return true;
                            }
                        return false;
                    });

                    // Ephemeral remains normally executable. Its start Event never joined the adopted cohort.
                    await ExecuteAsync(owner, ephemeral, expectTerminal: false);
                }
                finally { await installed.StopAsync(token); }
            }

            async Task CheckRecurringEventsAsync()
            {
                gate.Hold = false;
                string[] eventNames = ["IntervalHeartbeat", "CronHeartbeat"];
                var waiters = eventNames.ToDictionary(name => name, name => ExecutableOf(name + "-wait", name + "-wait", Sequence("sequence",
                    Node("wait", Types.Event, [Literal("EventName", name, "String"), Literal("CanStartWorkflow", false, "Boolean")]),
                    SetOutput("seen", "seen", Result("value", "wait", "Payload")))));
                var starters = eventNames.ToDictionary(name => name, name => ExecutableOf(name + "-start", name + "-start", Sequence("sequence",
                    Node("start", Types.Event, [Literal("EventName", name, "String")]),
                    SetOutput("seen", "seen", Result("value", "start", "Payload")))));
                var waiting = new Dictionary<string, Contract.ActorRef>();
                var controls = new Dictionary<string, Elsa.Activities.Recurrence>();
                const string removedBeforeSet = "event:RetiredBeforeSet";
                var otherTenant = EmbeddedTenant.Isolate(Tenant, "recurring-event-qualification");
                long lastDue = 0;
                Dictionary<string, (string Delivery, long Due)> armed;
                await using (var app = OpenShell())
                {
                    var services = app.Services.GetRequiredService<IServiceScopeFactory>();
                    await MigrateAsync(services);
                    var shell = app.Services.GetRequiredService<KernelShellRuntime>();
                    await shell.StartAsync(token);
                    try
                    {
                        await app.StartAsync(token);
                        var schedules = app.Services.GetRequiredService<Elsa.Activities.IRecurringEvents>();
                        var runs = app.Services.GetRequiredService<KernelRuns>();
                        foreach (var (name, waiter) in waiters)
                        {
                            Assert.True((await PublishAsync(services, waiter, 0, null)).Succeeded);
                            await ExecuteAsync(app, waiter);
                            await UntilAsync(async () =>
                            {
                                await foreach (var (actor, _) in runs.ListAsync(waiter.Identity.DefinitionId, token))
                                {
                                    if ((await runs.ReadCommittedStateAsync(actor.Header.Ref, token))?.State?.Contains("event:" + name,
                                            StringComparison.Ordinal) != true) continue;
                                    waiting.Add(name, actor.Header.Ref);
                                    return true;
                                }
                                return false;
                            });
                        }

                        var interval = new Elsa.Activities.Recurrence.Interval(TimeSpan.FromSeconds(15));
                        await Assert.ThrowsAsync<ArgumentException>(() => schedules.SetAsync("unregistered:key", interval, 1, token).AsTask());
                        await Assert.ThrowsAsync<ArgumentException>(() => schedules.SetAsync("schedule:definition:trigger", interval, 1, token).AsTask());
                        await Assert.ThrowsAsync<ArgumentException>(() => schedules.SetAsync("event:Invalid", new Elsa.Activities.Recurrence.Cron("invalid"), 1, token).AsTask());
                        await Assert.ThrowsAsync<ArgumentException>(() => schedules.SetAsync("event:Invalid", new Elsa.Activities.Recurrence.Interval(TimeSpan.Zero), 1, token).AsTask());
                        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => schedules.RemoveAsync("event:Invalid", 0, token).AsTask());

                        // A higher revision in a different tenant must not supersede this tenant's Set.
                        var foreignProvider = await app.Services.GetRequiredService<KernelShellStorage>().OpenSchedulesAsync(otherTenant, token);
                        var isolated = await foreignProvider.ApplyRecurringEventAsync!("event:" + eventNames[0], 50, Contract.ScheduleControlKind.Stop, null, token);
                        Assert.Equal(Contract.ScheduleControlOutcome.Applied, isolated.Outcome);
                        Assert.Null(isolated.Actor);
                        await schedules.RemoveAsync(removedBeforeSet, 2, token);
                        await schedules.SetAsync(removedBeforeSet, interval, 1, token);

                        controls.Add(eventNames[0], interval);
                        var at = DateTimeOffset.UtcNow.AddSeconds(15);
                        controls.Add(eventNames[1], new Elsa.Activities.Recurrence.Cron($"{at.Second} * * * * *"));
                        foreach (var (name, recurrence) in controls)
                        {
                            await schedules.SetAsync("event:" + name, recurrence, 2, token);
                            await schedules.SetAsync("event:" + name, recurrence, 2, token);
                            await schedules.RemoveAsync("event:" + name, 1, token);
                            await Assert.ThrowsAsync<InvalidOperationException>(() => schedules.RemoveAsync("event:" + name, 2, token).AsTask());
                        }
                        var reads = (await app.Services.GetRequiredService<KernelShellStorage>().OpenAsync(token)).Reads;
                        await UntilAsync(async () => (await ReadTimersAsync(reads)).Count == 2);
                        armed = await ReadTimersAsync(reads);
                        Assert.Equal(2, armed.Count);
                        lastDue = armed.Values.Max(timer => timer.Due);
                    }
                    finally
                    {
                        await app.StopAsync(CancellationToken.None);
                        await shell.StopAsync(CancellationToken.None);
                    }
                }

                await using (var staging = OpenShell())
                {
                    // The owner is stopped. Register both matching starts after the schedules and their timers exist.
                    await staging.Services.GetRequiredService<KernelShellRuntime>().PreparePublicationsAsync(token);
                    foreach (var starter in starters.Values)
                    {
                        var activated = await PublishAsync(staging.Services.GetRequiredService<IServiceScopeFactory>(), starter, 0, null);
                        Assert.True(activated.Succeeded, activated.Failure?.Message);
                    }
                    var reads = (await staging.Services.GetRequiredService<KernelShellStorage>().OpenAsync(token)).Reads;
                    Assert.Equal(armed.OrderBy(timer => timer.Key), (await ReadTimersAsync(reads)).OrderBy(timer => timer.Key));
                }

                await using var reopened = OpenShell();
                var owner = reopened.Services.GetRequiredService<KernelShellRuntime>();
                await owner.StartAsync(token);
                try
                {
                    var runs = reopened.Services.GetRequiredService<KernelRuns>();
                    var schedules = reopened.Services.GetRequiredService<Elsa.Activities.IRecurringEvents>();
                    foreach (var name in eventNames)
                    {
                        var occurrence = armed["event:" + name].Due;
                        var starter = starters[name];
                        await UntilAsync(async () =>
                        {
                            await foreach (var (actor, _) in runs.ListAsync(starter.Identity.DefinitionId, token))
                            {
                                if (actor.Header.Status != Contract.ActorStatus.Finished) continue;
                                Assert.Equal(occurrence, await ReadOutputAsync(runs, actor.Header));
                                return true;
                            }
                            return false;
                        });
                        await schedules.RemoveAsync("event:" + name, 3, token);
                        await schedules.RemoveAsync("event:" + name, 3, token);
                        await schedules.SetAsync("event:" + name, controls[name], 2, token);
                        var originalWaiter = waiting[name];
                        await UntilAsync(async () =>
                        {
                            var header = (await runs.GetAsync(originalWaiter, token)).Run!.Value.View.Header;
                            if (header.Status != Contract.ActorStatus.Finished) return false;
                            Assert.Equal(occurrence, await ReadOutputAsync(runs, header));
                            return true;
                        });
                    }
                    var reads = (await reopened.Services.GetRequiredService<KernelShellStorage>().OpenAsync(token)).Reads;
                    await UntilAsync(async () => (await ReadTimersAsync(reads)).Count == 0);
                }
                finally { await owner.StopAsync(CancellationToken.None); }

                await using var stopped = OpenShell();
                var finalOwner = stopped.Services.GetRequiredService<KernelShellRuntime>();
                await finalOwner.StartAsync(token);
                try
                {
                    var schedules = stopped.Services.GetRequiredService<Elsa.Activities.IRecurringEvents>();
                    foreach (var (name, recurrence) in controls)
                        await schedules.SetAsync("event:" + name, recurrence, 2, token);
                    // After reopening, pass the next interval and check that both recalled timers stayed absent.
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, lastDue + 15_200 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())), token);
                    var reads = (await stopped.Services.GetRequiredService<KernelShellStorage>().OpenAsync(token)).Reads;
                    Assert.Empty(await ReadTimersAsync(reads));
                    var runs = stopped.Services.GetRequiredService<KernelRuns>();
                    foreach (var starter in starters.Values)
                    {
                        var count = 0;
                        await foreach (var _ in runs.ListAsync(starter.Identity.DefinitionId, token)) count++;
                        Assert.Equal(1, count);
                    }
                }
                finally { await finalOwner.StopAsync(CancellationToken.None); }

                async Task<long> ReadOutputAsync(KernelRuns runs, Contract.ActorHeader header)
                {
                    var output = await runs.ReadTerminalOutputAsync(header.Ref, header.EndedAt!.Value, true, token);
                    return JsonNode.Parse(output!.Values!)!["seen"]!.GetValue<long>();
                }

                async Task<Dictionary<string, (string Delivery, long Due)>> ReadTimersAsync(Contract.IActorReads reads)
                {
                    await using System.Data.Common.DbConnection db = postgres ? new NpgsqlConnection(foundation) :
                        new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
                    await db.OpenAsync(token);
                    await using var read = db.CreateCommand();
                    read.CommandText = """
                        SELECT s."Reference", m."Id", m."Due" FROM "FoundationScheduleRoots" s
                        JOIN "FoundationRootBirths" b ON b."Reference" = s."Reference" AND b."Tenant" = s."Tenant"
                        JOIN "Messages" m ON m."Target" = b."Actor" AND m."Partition" = b."Partition"
                        WHERE s."Tenant" = @tenant AND m."Due" > 0 AND NOT m."Done"
                        """;
                    var tenant = read.CreateParameter();
                    tenant.ParameterName = "tenant";
                    tenant.Value = Tenant.Tenant;
                    read.Parameters.Add(tenant);
                    List<(Contract.ActorRef Actor, string Delivery, long Due)> selected = [];
                    await using (var rows = await read.ExecuteReaderAsync(token))
                        while (await rows.ReadAsync(token)) selected.Add((new(rows.GetString(0)), rows.GetString(1), rows.GetInt64(2)));
                    var timers = new Dictionary<string, (string Delivery, long Due)>();
                    foreach (var (actor, delivery, due) in selected)
                    {
                        var view = Assert.IsType<Contract.ActorView>(await reads.GetAsync(Tenant, actor, token));
                        var header = JsonSerializer.Deserialize<Kernel.WorkflowActor.ScheduleHeader>(view.Header.TypeData)!;
                        timers.Add(header.StartKey, (delivery, due));
                    }
                    return timers;
                }
            }

            async Task CheckPublicPublishAsync()
            {
                const string key = "event:Changed";
                const string frozenEventId = "c\0after-reopen";
                WorkflowExecutable[] subscribers = [first, Subscriber(flowchart: false, definition: "public-subscriber-native")];
                WorkflowExecutable[] waiters = [Waiter("public-wait-left"), Waiter("public-wait-right")];
                var newSubscriber = Subscriber(flowchart: false, artifact: "public-subscriber-replacement");
                var emitter = Producer("public-authored-producer", "authored");
                var slots = new Dictionary<string, WorkflowActivationSlot>(StringComparer.Ordinal);
                string[] firstTargets = [];

                await InHostAsync(initialize: true, async (app, scopes, starts, runs, events) =>
                {
                    foreach (var executable in subscribers.Concat(waiters).Append(emitter))
                    {
                        var published = await PublishAsync(scopes, executable, 0, null);
                        Assert.True(published.Succeeded, published.Failure?.Message);
                        slots.Add(executable.Identity.DefinitionId, published.Slot);
                    }
                    foreach (var waiter in waiters)
                        await ExecuteAsync(app, waiter);
                    foreach (var waiter in waiters)
                        await UntilAsync(async () =>
                        {
                            await foreach (var (actor, _) in runs.ListAsync(waiter.Identity.DefinitionId, token))
                                if ((await runs.ReadCommittedStateAsync(actor.Header.Ref, token))?.State?.Contains(key, StringComparison.Ordinal) == true)
                                    return true;
                            return false;
                        });

                    await SendAsync(events, "event:changed", "wrong", "wrong");
                    await MatchedAsync("wrong");
                    Assert.Empty(await starts.ListAsync(null, token));
                    foreach (var waiter in waiters)
                        Assert.Empty(await OutputsAsync(runs, waiter));

                    await SendAsync(events, key, "a", "A");
                    await MatchedAsync("a");
                    foreach (var waiter in waiters)
                    {
                        await UntilAsync(async () => (await OutputsAsync(runs, waiter)).Length == 1);
                        Assert.Equal(["A"], await OutputsAsync(runs, waiter));
                    }
                    var targets = await starts.ListAsync(null, token);
                    Assert.Equal(2, targets.Count);
                    Assert.All(targets, item => Assert.Equal("a", item.EventId));
                    firstTargets = targets.Select(item => item.Id).Order(StringComparer.Ordinal).ToArray();
                });

                await InHostAsync(initialize: false, async (app, _, starts, runs, events) =>
                {
                    await SendAsync(events, key, "a", "ignored replay");
                    await MatchedAsync("a");
                    Assert.Equal(firstTargets, (await starts.ListAsync(null, token)).Select(item => item.Id).Order(StringComparer.Ordinal));
                    await SendAsync(events, key, "b", "B");
                    await MatchedAsync("b");
                    var targets = await starts.ListAsync(null, token);
                    Assert.Equal(4, targets.Count);
                    Assert.Equal(["a", "a", "b", "b"], targets.Select(item => item.EventId).Order(StringComparer.Ordinal));
                    gate.Hold = false;
                    foreach (var subscriber in subscribers)
                    {
                        await UntilAsync(async () => (await OutputsAsync(runs, subscriber)).Length == 2);
                        Assert.Equal(["A", "B"], await OutputsAsync(runs, subscriber));
                    }

                    await ExecuteAsync(app, emitter);
                    foreach (var subscriber in subscribers)
                    {
                        await UntilAsync(async () => (await OutputsAsync(runs, subscriber)).Length == 3);
                        Assert.Equal(["A", "B", "authored"], await OutputsAsync(runs, subscriber));
                    }
                    foreach (var waiter in waiters)
                        Assert.Equal(["A"], await OutputsAsync(runs, waiter));
                    Assert.Empty(await starts.ListAsync(null, token));
                });

                // The public admission is available after preparation, before any partition owner or relay starts.
                await using (var pending = OpenShell())
                {
                    var services = pending.Services.GetRequiredService<IServiceScopeFactory>();
                    var shell = pending.Services.GetRequiredService<KernelShellRuntime>();
                    await shell.PreparePublicationsAsync(token);
                    var events = pending.Services.GetRequiredService<Elsa.Activities.IWorkflowEvents>();
                    await SendAsync(events, key, frozenEventId, "C");
                    Assert.Equal(0, await ReadCountAsync(frozenEventId, matched: true));
                    Assert.Equal(2, await ReadCountAsync(frozenEventId, matched: false));
                    var starts = pending.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant);
                    Assert.Empty(await starts.ListAsync(null, token));
                    foreach (var subscriber in subscribers)
                    {
                        var slot = slots[subscriber.Identity.DefinitionId];
                        Assert.False(await starts.ConfirmDrainedAsync(slot.SlotId, slot.Revision, token));
                    }

                    var other = EmbeddedTenant.Isolate(Tenant, "public-event-starts");
                    var ingress = await shell.IngressAsync(token);
                    var foreign = await ingress.SendAsync(other, new Contract.Target.Event(key), "foreign", Contract.Kinds.Event,
                        JsonSerializer.Serialize("foreign"), new(KeepFor: TimeSpan.Zero), token);
                    Assert.Equal(Contract.AdmissionOutcome.Accepted, foreign.Outcome);
                    Assert.Equal(0, await ReadCountAsync("foreign", matched: false));

                    var replaced = await PublishAsync(services, newSubscriber, slots[Definition].Revision, Tenant.Tenant);
                    Assert.True(replaced.Succeeded, replaced.Failure?.Message);
                    await using var scope = await services.CreateAsyncScopeAsync(Persistence);
                    var withdrawn = await scope.ServiceProvider.GetRequiredService<UnpublishPublicationSlotRequestHandler>()
                        .UnpublishAsync(subscribers[1].Identity.DefinitionId, KernelServing.DefaultSlotName, token);
                    Assert.Null(withdrawn.ActiveActivationId);
                    Assert.Equal(2, await ReadCountAsync(frozenEventId, matched: false));
                    await SendAsync(events, key, frozenEventId, "ignored after replacement");
                    Assert.Equal(2, await ReadCountAsync(frozenEventId, matched: false));
                }

                gate.Hold = true;
                await InHostAsync(initialize: false, async (_, _, starts, runs, events) =>
                {
                    await MatchedAsync(frozenEventId);
                    await MatchedAsync("foreign");
                    Assert.Equal(0, await ReadCountAsync(frozenEventId, matched: false));
                    var targets = await starts.ListAsync(null, token);
                    Assert.Equal(2, targets.Count);
                    Assert.All(targets, target => Assert.Equal(frozenEventId, target.EventId));
                    gate.Hold = false;
                    foreach (var subscriber in subscribers)
                    {
                        await UntilAsync(async () => (await OutputsAsync(runs, subscriber)).Length == 4);
                        Assert.Equal(["A", "B", "C", "authored"], await OutputsAsync(runs, subscriber));
                    }
                    Assert.Empty(await OutputsAsync(runs, newSubscriber));
                    await SendAsync(events, key, "d", "D");
                    await MatchedAsync("d");
                    await UntilAsync(async () => (await OutputsAsync(runs, newSubscriber)).Length == 1);
                    Assert.Equal(["D"], await OutputsAsync(runs, newSubscriber));
                    foreach (var subscriber in subscribers)
                    {
                        Assert.Equal(["A", "B", "C", "authored"], await OutputsAsync(runs, subscriber));
                        var slot = slots[subscriber.Identity.DefinitionId];
                        Assert.True(await starts.ConfirmDrainedAsync(slot.SlotId, slot.Revision, token));
                    }
                    foreach (var waiter in waiters) Assert.Equal(["A"], await OutputsAsync(runs, waiter));
                    Assert.Empty(await starts.ListAsync(null, token));
                });

                async Task InHostAsync(bool initialize, Func<WebApplication, IServiceScopeFactory, IEventStartAdmissions, KernelRuns,
                    Elsa.Activities.IWorkflowEvents, Task> action)
                {
                    await using var app = OpenShell();
                    var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
                    if (initialize) await MigrateAsync(scopes);
                    var shell = app.Services.GetRequiredService<KernelShellRuntime>();
                    await shell.StartAsync(token);
                    try
                    {
                        await app.StartAsync(token);
                        await action(app, scopes, app.Services.GetRequiredService<KernelShellStorage>().BindEventStarts(Tenant),
                            app.Services.GetRequiredService<KernelRuns>(), app.Services.GetRequiredService<Elsa.Activities.IWorkflowEvents>());
                    }
                    finally
                    {
                        await app.StopAsync(CancellationToken.None);
                        await shell.StopAsync(CancellationToken.None);
                    }
                }

                Task MatchedAsync(string id) => UntilAsync(async () => await ReadCountAsync(id, matched: true) == 1);

                async Task<long> ReadCountAsync(string id, bool matched)
                {
                    await using System.Data.Common.DbConnection db = postgres ? new NpgsqlConnection(foundation) :
                        new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString());
                    await db.OpenAsync(token);
                    await using var command = db.CreateCommand();
                    command.CommandText = matched ? """
                        SELECT count(*) FROM "FoundationPublicEventPublications" p
                        JOIN "FoundationPublicEventDispatch" d ON d."Occurrence" = p."Occurrence"
                        WHERE p."EventId" = @id AND d."Status" = 1 AND d."LiveComplete" AND d."StartsComplete"
                        """ : """
                        SELECT count(*) FROM "FoundationPublicEventPublications" p
                        JOIN "FoundationPagedEventStarts" s ON s."Occurrence" = p."Occurrence"
                        WHERE p."EventId" = @id
                        """;
                    var value = command.CreateParameter();
                    value.ParameterName = "id";
                    value.Value = JsonSerializer.Serialize(id);
                    command.Parameters.Add(value);
                    return Convert.ToInt64(await command.ExecuteScalarAsync(token));
                }

                async Task<string[]> OutputsAsync(KernelRuns runs, WorkflowExecutable executable)
                {
                    var output = new List<string>();
                    await foreach (var (actor, run) in runs.ListAsync(executable.Identity.DefinitionId, token))
                        if (actor.Header.Status == Contract.ActorStatus.Finished && run.Workflow == executable.Identity.ArtifactId)
                        {
                            var result = await runs.ReadTerminalOutputAsync(actor.Header.Ref, actor.Header.EndedAt!.Value, true, token);
                            output.Add(JsonNode.Parse(result!.Values!)!["seen"]!.GetValue<string>());
                        }
                    return output.Order(StringComparer.Ordinal).ToArray();
                }

                Task SendAsync(Elsa.Activities.IWorkflowEvents events, string name, string id, string body) =>
                    events.PublishAsync(name, JsonSerializer.SerializeToElement(body), new(id, TimeSpan.Zero), token).AsTask();

                static WorkflowExecutable Waiter(string id) => ExecutableOf(id, id, Sequence("body",
                    Node("wait", Types.Event, [Literal("EventName", "Changed", "String"), Literal("CanStartWorkflow", false, "Boolean")]),
                    SetOutput("seen", "seen", Result("value", "wait", "Payload"))));
            }

            async Task MigrateAsync(IServiceScopeFactory services)
            {
                await using var initialize = await services.CreateAsyncScopeAsync(Persistence);
                await initialize.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                await initialize.ServiceProvider.GetRequiredService<PublishingSnapshotReviewDbContext>().Database.MigrateAsync(token);
            }

            async Task<RuntimeKernelEventPublication?> ReadGenerationAsync(IServiceScopeFactory services, WorkflowActivationSlot slot)
            {
                await using var read = await services.CreateAsyncScopeAsync(Persistence);
                return await read.ServiceProvider.GetRequiredService<IRuntimeKernelEventPublicationStore>()
                    .FindAsync(Scope, slot.SlotId, slot.Revision, token);
            }

            async Task CheckGenericStartRefusedAsync(WebApplication app)
            {
                var storage = app.Services.GetRequiredService<KernelShellStorage>();
                var foundation = await storage.OpenAsync(token);
                var generic = new Contract.StartSpec(Kernel.WorkflowActor.WorkflowActor.ActorType, "fixture", "{}");
                await Assert.ThrowsAsync<NotSupportedException>(() =>
                    foundation.Ingress.SetStartAsync(Tenant, "event:Changed", "unprotected", generic, token).AsTask());
            }

            WebApplication OpenShell(bool priorCapabilities = false, AdoptionRace? adoptionRace = null, string? removedActivity = null)
            {
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
                builder.Logging.SetMinimumLevel(LogLevel.Warning);
                var services = builder.Services;
                services.AddElsaEndpoints();
                services.AddHttpContextAccessor();
                services.AddAuthentication("KernelExecuteFixture")
                    .AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>("KernelExecuteFixture", _ => { });
                services.AddFoundationIdentityAbstractions(options =>
                    options.NormalizedAuthenticationTypes = new HashSet<string>(StringComparer.Ordinal) { "KernelExecuteFixture" });
                services.AddAuthorization();
                services.AddSingleton<IWorkflowExecutableStartPolicy, FixturePolicy>();
                services.AddSingleton<IWellKnownTypeRegistry, FixtureTypes>();
                KernelRuntimeFixture.Add(services, provider, runtime);
                services.Replace(ServiceDescriptor.Singleton(new PersistenceModeOptions { Mode = gate.DefaultMode }));
                services.AddPublishingEntityFrameworkCore(new() { Provider = provider, ConnectionString = runtime });
                services.AddScoped<PublicationActivator>();
                services.AddScoped<UnpublishPublicationSlotRequestHandler>();
                var api = new WorkflowsRuntimeKernelRetainedApiFeature();
                api.ConfigureServices(services);
                new Elsa.Workflows.Runtime.Scheduling.WorkflowsRuntimeScheduleCalculationFeature().ConfigureServices(services);
                new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature().ConfigureServices(services);
                var hosting = new WorkflowsRuntimeKernelHostingFeature { Provider = provider, SqlitePath = path, PostgresConnectionString = foundation };
                if (publicEventHost)
                    hosting.ConfigureServices(services, KernelShellStorage.CreatePublicEventHostQualification(provider, path, foundation),
                        protectChildExecutables: true);
                else if (shipped && !priorCapabilities)
                    hosting.ConfigureServices(services);
                else
                {
                    // The prior-capability shell seeds Runtime publications only. The shipped owner installs the Foundation store.
                    var storage = priorCapabilities ? KernelShellStorage.CreatePreparedStartsQualification(provider, path, foundation)
                        : KernelShellStorage.CreateEventStartScanQualification(provider, path, foundation);
                    hosting.ConfigureServices(services, storage, protectChildExecutables: true);
                }
                if (!priorCapabilities)
                {
                    Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(KernelEventPublicationRelay));
                    services.Replace(ServiceDescriptor.Singleton(sp =>
                    {
                        var storage = sp.GetRequiredService<KernelShellStorage>();
                        Assert.Equal(shipped, storage.TakesInlineStarts);
                        return new KernelEventPublicationRelay(sp.GetRequiredService<IServiceScopeFactory>(), Scope,
                            Tenant, sp.GetRequiredService<KernelServing>().Capabilities, () => new PausableAdmissions(storage.BindEventStarts(Tenant), gate),
                            TimeProvider.System, sp.GetRequiredService<ILogger<KernelEventPublicationRelay>>(), storage.RetainsEventStartReceipts,
                            storage.TakesOrderedEventScan, adoptExisting: storage.TakesInlineStarts && storage.TakesOrderedEventScan);
                    }));
                }
                if (adoptionRace is not null)
                    services.Replace(ServiceDescriptor.Singleton<IKernelEventPublicationRegistration>(sp =>
                        new InterruptAdoptionRead(sp.GetRequiredService<KernelEventPublicationRelay>(), adoptionRace)));
                new Elsa.Activities.Primitives.ActivitiesPrimitivesFeature().ConfigureServices(services);
                if (moduleKey || verifyHistoricalModuleKey)
                {
                    Elsa.Activities.ActivityServiceCollectionExtensions.AddActivityKeys(services, "qa-module");
                    if (verifyHistoricalModuleKey)
                    {
                        services.AddSingleton<Elsa.Activities.ITriggerIndex>(_ => new ModuleKeyIndex(ModuleKeySubscriber.Type, allowReplay: true));
                        services.AddKeyedSingleton<Elsa.Activities.ITriggerIndex>(Elsa.Activities.TriggerReach.Publish,
                            (sp, _) => sp.GetServices<Elsa.Activities.ITriggerIndex>().OfType<ModuleKeyIndex>().Single());
                    }
                    else
                    {
                        services.RemoveAll<Elsa.Activities.ITriggerIndex>();
                        services.AddSingleton<Elsa.Activities.ITriggerIndex, ModuleKeyIndex>();
                    }
                }
                RegisterFixtureActivities(services);
                if (permission is not null)
                {
                    new ActorDecisionsWorkflowsFeature().ConfigureServices(services);
                    services.AddSingleton(permission);
                    services.ReplaceCurrentSubjectPermissionAuthorizer<DecisionPermission>();
                    services.AddScoped<IDecisionEvaluator, UnreachableDecisionEvaluator>();
                }
                if (registeredEvents || waitOnly || heldWaitCohort || recurringEvents || publicPublish || verifyFreshKey && !moduleKey || adoptStock && !priorCapabilities)
                {
                    Elsa.Activities.ActivityServiceCollectionExtensions.AddActivitySource<LegacyActivitySource>(services);
                    new Elsa.Activities.Flowchart.ActivitiesFlowchartFeature().ConfigureServices(services);
                    services.Replace(ServiceDescriptor.Singleton<Elsa.Activities.IActivityRegistry>(sp =>
                    {
                        using var scope = sp.CreateScope();
                        var installed = scope.ServiceProvider.GetServices<Elsa.Activities.IActivitySource>()
                            .OfType<LegacyActivitySource>().SelectMany(source => source.Activities())
                            .Concat(scope.ServiceProvider.GetServices<Elsa.Activities.ActivityRegistration>())
                            .Where(registration => registration.Descriptor.Type is Types.Event or Types.PublishEvent or Types.Flowchart)
                            .ToArray();
                        Assert.Equal(3, installed.Length);
                        return new KernelActivityRegistry(
                            FixtureActivityRegistry(sp.GetRequiredService<KernelServing>().Capabilities).All
                                .Where(registration => registration.Descriptor.Type is not (Types.Event or Types.PublishEvent or Types.Flowchart))
                                .Concat(installed)
                                .Concat(decisionRefusal is null ? [] : [MappingDecisionBindingsTests.RegisteredDecision(permission is null
                                    ? null : invocation => invocation.GetRequiredKeyedService<ObjectFactory<Elsa.Activities.IActivity>>(
                                        typeof(EvaluateDecision))(invocation, null))]), [], sp);
                    }));
                }
                if (moduleKey || verifyHistoricalModuleKey)
                {
                    if (moduleKey)
                        new Elsa.Activities.Flowchart.ActivitiesFlowchartFeature().ConfigureServices(services);
                    Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<ModuleKeyProducer>(
                        services, options => options.UsesKeys("qa-module"));
                    if (verifyHistoricalModuleKey)
                        Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<ModuleKeySubscriber>(
                            services, options => options.UsesKeys("qa-module"));
                    services.Replace(ServiceDescriptor.Singleton<Elsa.Activities.IActivityRegistry>(sp =>
                    {
                        using var scope = sp.CreateScope();
                        var registrations = FixtureActivityRegistry(sp.GetRequiredService<KernelServing>().Capabilities,
                            additional: scope.ServiceProvider.GetServices<Elsa.Activities.ActivityRegistration>());
                        return new KernelActivityRegistry(registrations.All, [], sp);
                    }));
                }
                if (removedActivity is not null)
                    services.AddSingleton<Elsa.Activities.IActivityRegistry>(sp => new Elsa.Activities.ActivityRegistry(
                        FixtureActivityRegistry(sp.GetRequiredService<KernelServing>().Capabilities).All
                            .Where(registration => registration.Descriptor.Type != removedActivity)));
                new WorkflowsRuntimeKernelFeature().PostConfigureServices(services);
                api.PostConfigureServices(services);
                var app = builder.Build();
                app.UseAuthentication();
                app.UseAuthorization();
                api.MapEndpoints(app, app.Environment);
                return app;
            }

            Task<PublicationActivationResult> SeedHistoricalPublicationAsync(IServiceScopeFactory services, WorkflowExecutable executable) =>
                PublishAsync(services, executable, 0, null, historical: true);

            async Task<PublicationActivationResult> PublishAsync(IServiceScopeFactory scopes, WorkflowExecutable executable, long previous, string? tenant, bool historical = false)
            {
                await using var scope = await scopes.CreateAsyncScopeAsync(Persistence);
                var id = executable.Identity;
                await scope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
                var now = DateTimeOffset.UtcNow;
                var activationId = "publish-" + id.ArtifactId;
                var slotName = KernelServing.DefaultSlotName;
                var slotId = WorkflowActivationSlotIdentity.Create(id.DefinitionId, slotName);
                var referenceId = WorkflowActivationReferenceIdentity.Create(activationId);
                var source = new WorkflowExecutableSourceReference(referenceId, id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                    id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published,
                    ActivationId: activationId, SlotId: slotId, TenantId: tenant);
                var journal = new PublicationRecord(activationId, slotId, id.DefinitionId, id.DefinitionVersionId, id.ArtifactId,
                    referenceId, previous, PublicationStatus.Candidate, now, null, null, null, slotName);
                if (!historical)
                    return await scope.ServiceProvider.GetRequiredService<PublicationActivator>().ActivateAsync(new(journal, executable, source), token);

                // Recreate a pre-capability publication in the provider stores. Current publication now rejects it.
                var providerServices = scope.ServiceProvider;
                await providerServices.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(source, token);
                await providerServices.GetRequiredService<IWorkflowTriggerBindingStore>().PrepareActivationAsync(activationId, [], token);
                if (providerServices.GetService<IRecurringTriggerScheduleStore>() is { } recurring)
                    await recurring.PrepareActivationAsync(activationId, [], token);
                var transition = await providerServices.GetRequiredService<IWorkflowActivationSwitch>().TryActivateAsync(
                    new(id.DefinitionId, slotName, activationId, WorkflowActivationSource.Publishing, previous, now), token);
                Assert.True(transition.Succeeded, transition.Diagnostic);
                var active = journal with { Status = PublicationStatus.Active, ActivatedAt = now };
                await providerServices.GetRequiredService<IPublicationRecordStore>().SaveAsync(active, token);
                return new(true, active, transition.Slot);
            }

            async Task ExecuteAsync(WebApplication app, WorkflowExecutable executable, bool expectTerminal = true)
            {
                var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
                using var http = new HttpClient { BaseAddress = new(address) };
                var inline = executable.PersistenceMode == PersistenceMode.Ephemeral;
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                while (true)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
                        { Content = JsonContent.Create(new { }) };
                    request.Headers.Add("X-Fixture-Subject", "accepted");
                    using var response = await http.SendAsync(request, token);
                    if (!inline)
                    {
                        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
                        return;
                    }
                    var receipt = await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token);
                    Assert.NotNull(receipt);
                    if (response.StatusCode == HttpStatusCode.TooManyRequests && receipt.PersistenceOutcome == "Unavailable" &&
                        System.Diagnostics.Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(8))
                    {
                        await Task.Delay(100, token);
                        continue;
                    }
                    Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token));
                    Assert.Equal("Committed", receipt.PersistenceOutcome);
                    Assert.NotNull(receipt.WorkflowExecutionId);
                    if (!expectTerminal) return;
                    var runs = app.Services.GetRequiredService<KernelRuns>();
                    await UntilAsync(async () =>
                    {
                        await foreach (var (actor, run) in runs.ListAsync(executable.Identity.DefinitionId, token))
                            if (run.Workflow == executable.Identity.ArtifactId && actor.Header.Status == Contract.ActorStatus.Finished)
                                return true;
                        return false;
                    });
                    return;
                }
            }

            async Task UntilAsync(Func<Task<bool>> condition)
            {
                while (!await condition()) await Task.Delay(30, token);
            }
        }
        finally { directory?.Delete(recursive: true); }
    }

    private static WorkflowExecutable Subscriber(bool flowchart, PersistenceMode? mode = null, string definition = Definition,
        string? artifact = null)
    {
        var start = Node("start", Types.Event, [Literal("EventName", "Changed", "String")]);
        var output = SetOutput("seen", "seen", Result("value", "start", "Payload"));
        var root = flowchart ? Node("chart", Types.Flowchart,
            structure: Structure("elsa.flowchart.structure", new
            {
                startNodeId = "start",
                connections = new[] { new { source = new { nodeId = "start", port = "Done" }, target = new { nodeId = "seen" } } }
            }), slots: [Slot("Flowchart.Activities", start, output)]) : Sequence("sequence", start, output);
        artifact ??= mode == PersistenceMode.Ephemeral ? "subscriber-ephemeral" : flowchart ? "subscriber-flowchart" : "subscriber-native";
        var model = ExecutableOf(artifact, definition, root);
        return new(model.Identity, model.RootActivity, model.ResumeTargets, model.CreatedAt, model.CompatibilityMetadata,
            model.InputContract, model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy,
            persistenceMode: mode);
    }

    private static bool Completed(Contract.SequencedJournalEntry entry, string node)
    {
        if (entry.Entry is null) return false;
        using var document = JsonDocument.Parse(entry.Entry);
        var row = document.RootElement;
        return row.ValueKind == JsonValueKind.Object && row.TryGetProperty("NativeStructure", out _) &&
            row.GetProperty("Kind").GetInt32() == 3 && row.GetProperty("Node").GetString() == node;
    }

    private static WorkflowExecutable Producer(string artifact, string? payload, string eventName = "Changed", PersistenceMode? mode = null)
    {
        var model = ExecutableOf(artifact, artifact, Node("emit", "Elsa.PublishEvent",
            [Literal("EventName", eventName, "String"), Literal("Payload", payload)]));
        return mode is null ? model : new(model.Identity, model.RootActivity, model.ResumeTargets, model.CreatedAt,
            model.CompatibilityMetadata, model.InputContract, model.Dependencies, model.RuntimeRequirements,
            model.StorageDriverRequirements, model.IncidentStrategy, persistenceMode: mode);
    }

    [Elsa.Activities.Activity(ModuleKeyProducer.Type), Elsa.Activities.Version("1.0.0"), Elsa.Activities.ActivityOutcome("Done")]
    public sealed class ModuleKeyProducer : Elsa.Activities.IActivity
    {
        public const string Type = "Qa.ModuleKeyProducer";
        internal const string Key = "qa-module:ModuleSelected";

        public ValueTask<Elsa.Activities.ActivityTransition> ExecuteAsync(Elsa.Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Elsa.Activities.ActivityTransition(Elsa.Activities.ActivityTransitionKind.Complete)
                .With(Elsa.Activities.Effect.Publish(Key, JsonSerializer.SerializeToElement("module-key"))));
    }

    [Elsa.Activities.Activity(ModuleKeySubscriber.Type), Elsa.Activities.Version("1.0.0"), Elsa.Activities.TriggerActivity,
     Elsa.Activities.ActivityOutcome("Done")]
    public sealed class ModuleKeySubscriber : Elsa.Activities.IActivity
    {
        public const string Type = "Qa.ModuleKeySubscriber";

        [Elsa.Activities.ActivityInput]
        public string EventName { get; set; } = "";

        public ValueTask<Elsa.Activities.ActivityTransition> ExecuteAsync(Elsa.Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Elsa.Activities.ActivityTransition(Elsa.Activities.ActivityTransitionKind.Complete));
    }

    private sealed record IndexSnapshot(long Generation, IReadOnlyList<Elsa.Activities.ServedTrigger> Triggers);

    private sealed class ModuleKeyIndex(string activityType, bool allowReplay) : Elsa.Activities.ITriggerIndex
    {
        public ModuleKeyIndex() : this(Types.Event, allowReplay: false) { }

        internal volatile IndexSnapshot? Latest;
        public string KeyPrefix => "qa-module";
        public IReadOnlySet<string> ActivityTypes { get; } = new HashSet<string>(StringComparer.Ordinal) { activityType };

        public Elsa.Activities.TriggerCheck Check(IReadOnlyList<Elsa.Activities.ServedTrigger> candidates,
            IReadOnlyList<Elsa.Activities.ServedTrigger> served) =>
            new(candidates.Where(candidate => candidate.StartsRun).ToDictionary(candidate => candidate.ActivityId,
                _ => new Elsa.Activities.TriggerStart(ModuleKeyProducer.Key, Elsa.Activities.TriggerReach.Publish)), []);

        public ValueTask ApplyAsync(IReadOnlyList<Elsa.Activities.ServedTrigger> triggers, long generation,
            CancellationToken cancellationToken = default)
        {
            if (Latest is { } previous)
            {
                if (allowReplay && generation == previous.Generation)
                {
                    Assert.Equal(previous.Triggers.Select(trigger => (trigger.Workflow, trigger.ActivityId, trigger.Start?.Key)),
                        triggers.Select(trigger => (trigger.Workflow, trigger.ActivityId, trigger.Start?.Key)));
                    return ValueTask.CompletedTask;
                }
                Assert.True(generation > previous.Generation);
            }
            Latest = new(generation, triggers);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RelayGate
    {
        internal volatile bool Hold;
        internal PersistenceMode DefaultMode = PersistenceMode.Balanced;
        internal long? InterruptRevision;
        internal bool FailBeforeCommit;
        internal ApplyRace? Race;
        internal volatile string? BlockedTarget;
        internal readonly TaskCompletionSource TimedOut = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record ApplyRace(string Slot, long Revision, bool AfterProvider, Func<Task> Win)
    {
        internal EventRegistrationResult? Observed;
    }

    private sealed record AdoptionRace(WorkflowActivationSlot Slot, bool AfterAdoption, Func<RuntimeKernelEventPublication?, Task> Drain);

    private sealed class InterruptAdoptionRead(IKernelEventPublicationRegistration inner, AdoptionRace race) : IKernelEventPublicationRegistration
    {
        private bool _drained;

        public bool SupportsDurableMode => inner.SupportsDurableMode;
        public bool AdoptsExistingPublications => inner.AdoptsExistingPublications;

        public void Validate(KernelServingPlan plan, WorkflowExecutableIdentity identity, WorkflowExecutableSourceReference reference,
            long revision, IReadOnlyList<WorkflowTriggerBinding> claims) => inner.Validate(plan, identity, reference, revision, claims);

        public async ValueTask<RuntimeKernelEventPublication?> ReadAsync(string slotId, long revision, CancellationToken token)
        {
            var publication = await inner.ReadAsync(slotId, revision, token);
            if (_drained || slotId != race.Slot.SlotId || revision != race.Slot.Revision || (publication is not null) != race.AfterAdoption)
                return publication;
            _drained = true;
            await race.Drain(publication);
            return await inner.ReadAsync(slotId, revision, token);
        }

        public ValueTask ApplyAsync(RuntimeKernelEventPublication publication, CancellationToken token) => inner.ApplyAsync(publication, token);
    }

    private sealed class DecisionPermissionState
    {
        internal bool Revoked { get; private set; }
        internal List<CurrentSubjectPermissionRequest> Requests { get; } = [];

        internal void Revoke() => Revoked = true;
    }

    private sealed class DecisionPermission(DecisionPermissionState state) : ICurrentSubjectPermissionAuthorizer
    {

        public ValueTask<CurrentSubjectPermissionResult> AuthorizeAsync(CurrentSubjectPermissionRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state.Requests.Add(request);
            return ValueTask.FromResult(state.Revoked ? CurrentSubjectPermissionResult.Denied("revoked") : CurrentSubjectPermissionResult.Granted);
        }
    }

    private sealed class UnreachableDecisionEvaluator : IDecisionEvaluator
    {
        public DecisionEvaluation Evaluate(DecisionArtifact artifact, IReadOnlyDictionary<string, DecisionValue> inputs, int operationBudget,
            CancellationToken cancellationToken) => throw new InvalidOperationException("The revoked decision must not run.");
    }

    private sealed class SlotSnapshot(WorkflowActivationSlot snapshot) : IWorkflowActivationAuthority
    {
        public ValueTask<WorkflowActivationSlot?> FindAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken) =>
            ValueTask.FromResult<WorkflowActivationSlot?>(snapshot);
        public ValueTask<IReadOnlyCollection<WorkflowActivationSlot>> ListByDefinitionAsync(string workflowDefinitionId,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(string workflowDefinitionId, string slotName,
            WorkflowActivationSource source, long expectedRevision, DateTimeOffset updatedAt, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class PausableAdmissions(IEventStartAdmissions inner, RelayGate gate) : IOrderedEventStartAdmissions
    {
        public async Task<EventRegistrationResult> ApplyAsync(string slot, long revision, IReadOnlyList<EventStartRegistration> items, CancellationToken token)
        {
            if (gate.InterruptRevision == revision && gate.FailBeforeCommit)
            {
                gate.InterruptRevision = null;
                throw new IOException("Injected interruption before provider registration.");
            }
            var race = gate.Race;
            if (race is not null && race.Slot == slot && race.Revision == revision)
            {
                gate.Race = null;
                if (!race.AfterProvider) await race.Win();
            }
            else race = null;
            var result = await inner.ApplyAsync(slot, revision, items, token);
            if (race is not null)
            {
                race.Observed = result;
                if (race.AfterProvider) await race.Win();
            }
            if (gate.InterruptRevision == revision)
            {
                gate.InterruptRevision = null;
                throw new IOException("Injected loss of the committed provider acknowledgment.");
            }
            return result;
        }

        public Task<IReadOnlyList<EventStartTarget>> ListAsync(string? after, CancellationToken token) => inner.ListAsync(after, token);

        public Task<long> ReadPendingTailAsync(CancellationToken token) => ((IOrderedEventStartAdmissions)inner).ReadPendingTailAsync(token);

        public Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(long after, long through, int limit, CancellationToken token) =>
            ((IOrderedEventStartAdmissions)inner).ReadPendingPageAsync(after, through, limit, token);

        public async Task<Contract.Admission> AdmitAsync(string target, Func<EventStartTarget, Contract.StartSpec> start, ProtectRootStartAsync protect,
            CancellationToken token)
        {
            if (gate.Hold)
                return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy);
            if (gate.BlockedTarget == target)
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    gate.TimedOut.TrySetResult();
                    throw;
                }
            }
            return await inner.AdmitAsync(target, start, protect, token);
        }

        public Task<int> PruneSettledAsync(CancellationToken cancellationToken) => inner.PruneSettledAsync(cancellationToken);

        public Task<bool> ConfirmDrainedAsync(string slot, long revision, CancellationToken token) => inner.ConfirmDrainedAsync(slot, revision, token);
    }

    private sealed class PostgresTestSchema(string maintenance, string name) : IAsyncDisposable
    {
        public string ConnectionString { get; } = new NpgsqlConnectionStringBuilder(maintenance) { SearchPath = name }.ConnectionString;

        public static async Task<PostgresTestSchema> CreateAsync(string maintenance, CancellationToken token)
        {
            var name = $"elsa_event_{Guid.NewGuid():N}";
            await ExecuteAsync(maintenance, $"CREATE SCHEMA \"{name}\"", token);
            return new(maintenance, name);
        }

        public async ValueTask DisposeAsync()
        {
            await using var connection = new NpgsqlConnection(ConnectionString);
            NpgsqlConnection.ClearPool(connection);
            await ExecuteAsync(maintenance, $"DROP SCHEMA IF EXISTS \"{name}\" CASCADE", CancellationToken.None);
        }

        private static async Task ExecuteAsync(string maintenance, string sql, CancellationToken token)
        {
            await using var connection = new NpgsqlConnection(maintenance);
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(token);
        }
    }
}
