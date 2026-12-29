using Elsa.Workflows.Publishing.Testing;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Testing;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Core.Requests;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Triggers;
using Elsa.Workflows.Runtime.Tests.Fixtures;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Tests;

/// <summary>Runs <see cref="PublicationJournalConvergence"/> on SQLite, each module in its own database file.</summary>
public sealed class PublicationJournalConvergenceSqliteTests : IAsyncLifetime
{
    private SqliteTestDatabase publishing = null!;
    private SqliteTestDatabase runtime = null!;

    public static TheoryData<string> Scenarios => PublicationJournalConvergence.Scenarios;

    public async Task InitializeAsync()
    {
        publishing = await SqliteTestDatabase.CreateAsync<PublishingSnapshotReviewSqliteDbContext>(options => new(options));
        runtime = await SqliteTestDatabase.CreateAsync<RuntimeSqliteDbContext>(options => new(options));
    }

    public async Task DisposeAsync()
    {
        await publishing.DisposeAsync();
        await runtime.DisposeAsync();
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public Task Sqlite(string scenario) =>
        PublicationJournalConvergence.RunAsync(scenario, new(PublishingNativeProvider.Sqlite, publishing.ConnectionString, runtime.ConnectionString));
}

/// <summary>Runs <see cref="PublicationJournalConvergence"/> on PostgreSQL, in a database per module for each scenario.</summary>
[Collection(PublishingPostgreSqlContainerFixture.CollectionName)]
public sealed class PublicationJournalConvergencePostgreSqlTests(PublishingPostgreSqlContainerFixture fixture)
{
    public static TheoryData<string> Scenarios => PublicationJournalConvergence.Scenarios;

    [SkippableTheory]
    [MemberData(nameof(Scenarios))]
    public async Task PostgreSql(string scenario)
    {
        var server = PublishingProviderContainerSupport.Require(fixture.IsAvailable, fixture.SkipReason, "PostgreSQL", () => fixture.ConnectionString);
        var provider = PublishingNativeProvider.PostgreSql;
        var prefix = $"elsa_journal_{Guid.NewGuid().ToString("N")[..12]}";
        // Each scenario has databases of its own. Pools that outlive it add up to more connections than the server allows.
        var databases = new JournalDatabases(
            provider,
            PublishingLedgerNativeProviderSmoke.WithDatabase(server, $"{prefix}_pub") + ";Pooling=False",
            PublishingLedgerNativeProviderSmoke.WithDatabase(server, $"{prefix}_rt") + ";Pooling=False");
        await using (var context = provider.Publishing(databases.Publishing, []))
            await context.Database.EnsureCreatedAsync();
        await using (var context = provider.Runtime(databases.Runtime, []))
            await context.Database.EnsureCreatedAsync();

        await PublicationJournalConvergence.RunAsync(scenario, databases);
    }
}

/// <summary>The publishing and runtime databases every process of one scenario shares.</summary>
internal sealed record JournalDatabases(PublishingNativeProvider Provider, string Publishing, string Runtime);

/// <summary>
/// The publication journal across a publish that stops after its switch (#2223), written once and run on EF Core over
/// SQLite and PostgreSQL.
/// </summary>
/// <remarks>
/// A crash is a publish whose process stops for good once its switch commits (<see cref="PauseAfterSwitch"/> with nothing
/// to resume it). The slot, the projections and the replaced publication's reference switched in that one commit (#2230),
/// so the new publication serves; no journal write ran, so its record is still a candidate and the one it replaced is still
/// active. Each scenario then works through another process over the same databases, publishing through the real
/// <see cref="PublishWorkflowRequestHandler"/>, and checks the journal, the slot and what serves.
/// <para>
/// The switch and the stores are the real EF ones. The coordinator is <see cref="SlotActivationCoordinator"/>, a stand-in
/// that moves the slot through that switch: what a host's own coordinator does around the switch is the engine's to prove.
/// </para>
/// </remarks>
internal static class PublicationJournalConvergence
{
    private const string DefinitionId = "definition-journal";
    private const string SlotName = "default";
    private const string NodeId = "node-start";
    private static readonly string SlotId = WorkflowActivationSlotIdentity.Create(DefinitionId, SlotName);

    private static readonly Dictionary<string, Func<JournalDatabases, Task>> All = new()
    {
        ["same-version-republish-converges-the-journal-of-an-interrupted-replacement"] = SameVersionRepublishConvergesAnInterruptedReplacementAsync,
        ["same-version-republish-converges-the-journal-of-an-interrupted-first-publication"] = SameVersionRepublishConvergesAnInterruptedFirstPublicationAsync,
        ["shell-start-converges-the-journal-of-an-interrupted-replacement"] = ShellStartConvergesAnInterruptedReplacementAsync,
        ["replacing-an-interrupted-replacement-retires-it-without-a-journal-error"] = ReplacingAnInterruptedReplacementRetiresItAsync,
        ["same-version-republish-converges-a-journal-written-after-the-runtime-finished"] = SameVersionRepublishConvergesAfterTheRuntimeFinishedAsync,
        ["same-version-republish-of-a-slot-whose-publication-does-not-serve-is-refused"] = SameVersionRepublishOfASlotWhosePublicationDoesNotServeIsRefusedAsync,
        ["a-stop-before-the-last-journal-write-leaves-the-candidate-lagging-until-the-next-completion"] = AStopBeforeTheLastJournalWriteLeavesTheCandidateLaggingAsync,
        ["two-nodes-completing-one-slot-converge-to-one-journal-state"] = TwoNodesCompletingOneSlotConvergeAsync,
        ["a-same-version-publish-that-read-the-slot-before-it-moved-is-answered-with-the-slots-publication"] = SameVersionPublishThatReadTheSlotBeforeItMovedAsync,
        ["two-same-version-publishes-racing-leave-one-active-record"] = TwoSameVersionPublishesRacingAsync,
        ["an-unpublish-that-stopped-halfway-is-finished-by-the-next-one"] = UnpublishAfterAnInterruptedUnpublishAsync,
        ["restore-after-an-unpublish-that-stopped-halfway-brings-the-unpublished-version-back"] = RestoreAfterAnInterruptedUnpublishAsync,
        ["restore-after-a-publish-and-its-unpublish-that-both-stopped-halfway-brings-that-version-back"] = RestoreAfterAnInterruptedPublishAndUnpublishAsync,
        ["restore-brings-back-the-last-unpublished-version-when-an-earlier-unpublish-stopped-halfway"] = RestoreAfterAnEarlierInterruptedUnpublishAsync,
        ["shell-start-finishes-an-unpublish-that-stopped-halfway-before-a-publish-that-did-too"] = ShellStartFinishesAnInterruptedUnpublishAsync,
        ["a-restore-that-loses-to-an-unpublish-being-undone-leaves-the-publication-serving"] = RestoreBesideAnUnpublishBeingUndoneAsync
    };

    public static TheoryData<string> Scenarios
    {
        get
        {
            var scenarios = new TheoryData<string>();
            foreach (var scenario in All.Keys)
                scenarios.Add(scenario);
            return scenarios;
        }
    }

    public static Task RunAsync(string scenario, JournalDatabases databases) => All[scenario](databases);

    /// <summary>
    /// The direction that looks like success: the new publication serves and nothing failed, yet its record is a candidate
    /// and the one it replaced is still active. Publishing the same version again brings the journal into line and answers
    /// with it.
    /// </summary>
    private static async Task SameVersionRepublishConvergesAnInterruptedReplacementAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        var interrupted = await StopAfterSwitchAsync(databases, "version-2");
        await using var node = new PublishingNode(databases);
        await node.AssertLaggingAsync(interrupted, first);
        await node.AssertServingAsync(interrupted);

        var republished = await node.PublishAsync("version-2");

        Assert.False(republished.WasCreated);
        Assert.Equal(interrupted, republished.PublicationId);
        Assert.Equal(PublicationStatusView.Active, republished.Status);
        await node.AssertConvergedAsync(interrupted, first);
        await node.AssertServingAsync(interrupted);
        Assert.Equal(interrupted, (await node.PublishAsync("version-2")).PublicationId);
        await node.AssertConvergedAsync(interrupted, first);
    }

    /// <summary>A first publication has nothing to replace; it serves, and its record still lags the slot until it is completed.</summary>
    private static async Task SameVersionRepublishConvergesAnInterruptedFirstPublicationAsync(JournalDatabases databases)
    {
        var interrupted = await StopAfterSwitchAsync(databases, "version-1");
        await using var node = new PublishingNode(databases);
        await node.AssertLaggingAsync(interrupted);
        await node.AssertServingAsync(interrupted);

        var republished = await node.PublishAsync("version-1");

        Assert.Equal(interrupted, republished.PublicationId);
        await node.AssertConvergedAsync(interrupted);
        await node.AssertServingAsync(interrupted);
    }

    /// <summary>
    /// Nothing publishes a designer-published workflow again on its own, so shell start converges its journal. A second
    /// start changes nothing.
    /// </summary>
    private static async Task ShellStartConvergesAnInterruptedReplacementAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        var interrupted = await StopAfterSwitchAsync(databases, "version-2");
        await using var node = new PublishingNode(databases);

        await node.StartShellAsync();

        await node.AssertConvergedAsync(interrupted, first);
        await node.AssertServingAsync(interrupted);
        var converged = await node.JournalAsync();
        await node.StartShellAsync();
        Assert.Equal(converged, await node.JournalAsync());
    }

    /// <summary>
    /// Replacing an interrupted replacement brings its journal into line before replacing it. Retiring it as the replaced
    /// publication then finds it active rather than a candidate, so no journal transition fails.
    /// </summary>
    private static async Task ReplacingAnInterruptedReplacementRetiresItAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        var interrupted = await StopAfterSwitchAsync(databases, "version-2");
        await using var node = new PublishingNode(databases);

        var replacement = await node.PublishAsync("version-3");

        Assert.True(replacement.WasCreated);
        await node.AssertConvergedAsync(replacement.PublicationId, first, interrupted);
        await node.AssertServingAsync(replacement.PublicationId);
        Assert.DoesNotContain(node.Log.Entries, entry => entry.Level >= LogLevel.Error);
    }

    /// <summary>
    /// A process can also stop after the runtime finished, before the journal is written. The runtime then has nothing
    /// left to complete, so the journal has to be compared with the slot, not told by the runtime that it completed
    /// something.
    /// </summary>
    private static async Task SameVersionRepublishConvergesAfterTheRuntimeFinishedAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        PauseOnTransition? stopping = null;
        await using (var stopped = new PublishingNode(databases, wrapRecords: records => stopping = new PauseOnTransition(records, transitionNumber: 1)))
        {
            var publish = stopped.PublishAsync("version-2");
            Assert.Same(stopping!.Paused, await Task.WhenAny(publish, stopping.Paused));
        }

        await using var node = new PublishingNode(databases);
        var interrupted = (await node.SlotPublicationAsync())!;
        await node.AssertLaggingAsync(interrupted, first);
        await node.AssertServingAsync(interrupted);

        var republished = await node.PublishAsync("version-2");

        Assert.Equal(interrupted, republished.PublicationId);
        await node.AssertConvergedAsync(interrupted, first);
    }

    /// <summary>
    /// The direction a convergence must not paper over: a slot that names a publication that does not serve, which only a
    /// fault or a manual change leaves. A republish is then refused as a failed activation, not answered as published and
    /// not failed as a server error, and the journal is left as it was.
    /// </summary>
    private static async Task SameVersionRepublishOfASlotWhosePublicationDoesNotServeIsRefusedAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        var interrupted = await StopAfterSwitchAsync(databases, "version-2", slotOnly: true);
        await using var node = new PublishingNode(databases);

        var refusal = await Assert.ThrowsAsync<PublicationActivationException>(() => node.PublishAsync("version-2"));

        Assert.Equal(PublicationFailureCodes.ProjectionActivationFailed, refusal.Code);
        await node.AssertLaggingAsync(interrupted, first);
        await node.AssertServingAsync(first);
    }

    /// <summary>
    /// Marking the slot's publication active is the last journal write, so a process that stops just before it has
    /// retired the publication it replaced and left the slot's own record a candidate. That record lags, and the next
    /// completion finishes the job; had it been written first, nothing would be left to tell the journal it was behind.
    /// </summary>
    private static async Task AStopBeforeTheLastJournalWriteLeavesTheCandidateLaggingAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        PauseOnTransition? stopping = null;
        await using (var stopped = new PublishingNode(databases, wrapRecords: records => stopping = new PauseOnTransition(records, transitionNumber: 2)))
        {
            var publish = stopped.PublishAsync("version-2");
            Assert.Same(stopping!.Paused, await Task.WhenAny(publish, stopping.Paused));
        }

        await using var node = new PublishingNode(databases);
        var interrupted = (await node.SlotPublicationAsync())!;
        await node.AssertLaggingAsync(interrupted);
        await node.AssertStatusAsync(first, PublicationStatus.Retired);
        await node.AssertServingAsync(interrupted);

        var completion = await node.CompleteAsync();

        Assert.True(completion.Succeeded);
        Assert.Equal(interrupted, completion.Publication!.PublicationId);
        await node.AssertConvergedAsync(interrupted, first);
        await node.AssertServingAsync(interrupted);
    }

    /// <summary>
    /// Two nodes bring the same lagging slot into line at once. The runtime's check writes nothing, and every journal
    /// transition is a compare-and-swap, so the journal settles once.
    /// </summary>
    private static async Task TwoNodesCompletingOneSlotConvergeAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        var interrupted = await StopAfterSwitchAsync(databases, "version-2");
        await using var one = new PublishingNode(databases);
        await using var other = new PublishingNode(databases);

        var completions = await Task.WhenAll(one.CompleteAsync(), other.CompleteAsync());

        Assert.All(completions, completion => Assert.Equal(interrupted, completion.Publication!.PublicationId));
        await one.AssertConvergedAsync(interrupted, first);
        await one.AssertServingAsync(interrupted);
        Assert.DoesNotContain(one.Log.Entries.Concat(other.Log.Entries), entry => entry.Level >= LogLevel.Error);
    }

    /// <summary>
    /// The loser of a same-version race preflights before the winner's slot transition and so skips the handler's early
    /// return; its candidate then reaches a coordinator that finds the artifact already serving. It is answered with the
    /// winner's publication, and its own record is failed: a second active record would hold a source reference nothing
    /// minted, and nothing would ever retire it.
    /// </summary>
    private static async Task SameVersionPublishThatReadTheSlotBeforeItMovedAsync(JournalDatabases databases)
    {
        var first = await PublishAsync(databases, "version-1");
        await using var loser = new PublishingNode(databases, preflightSlotsBeforeTheyMoved: true);

        var republished = await loser.PublishAsync("version-1");

        Assert.False(republished.WasCreated);
        Assert.Equal(first, republished.PublicationId);
        Assert.Equal(PublicationStatusView.Active, republished.Status);
        await loser.AssertConvergedAsync(first);
        await loser.AssertServingAsync(first);
        var twin = Assert.Single(await loser.JournalAsync(), publication => publication.PublicationId != first);
        Assert.Equal((PublicationStatus.Failed, PublicationFailureCodes.ArtifactAlreadyServing), (twin.Status, twin.Failure?.Code));
    }

    /// <summary>
    /// Two nodes publish one version at once. Whichever interleaving the coordinator sees, exactly one record of the slot
    /// is active, it is the one the slot names, and no caller is told its publication serves when it does not.
    /// </summary>
    private static async Task TwoSameVersionPublishesRacingAsync(JournalDatabases databases)
    {
        await using var one = new PublishingNode(databases);
        await using var other = new PublishingNode(databases);

        var outcomes = await Task.WhenAll(Attempt(one), Attempt(other));

        var published = outcomes.Select(outcome => outcome.View).OfType<PublishedWorkflowView>().ToList();
        Assert.All(outcomes.Select(outcome => outcome.Refusal).OfType<PublicationActivationException>(), refusal =>
            Assert.Equal(PublicationFailureCodes.SlotRevisionConflict, refusal.Code));
        Assert.NotEmpty(published);
        var slot = (await one.SlotPublicationAsync())!;
        Assert.All(published, view => Assert.Equal(slot, view.PublicationId));
        await one.AssertConvergedAsync(slot);
        await one.AssertServingAsync(slot);

        static async Task<(PublishedWorkflowView? View, Exception? Refusal)> Attempt(PublishingNode node)
        {
            try
            {
                return (await node.PublishAsync("version-1"), null);
            }
            catch (PublicationActivationException refusal)
            {
                return (null, refusal);
            }
        }
    }

    private static async Task UnpublishAfterAnInterruptedUnpublishAsync(JournalDatabases databases)
    {
        var unpublished = await PublishAsync(databases, "version-1");
        await using var node = new PublishingNode(databases);
        await node.StopAfterUnpublishSwitchAsync("version-1");
        await node.AssertStatusAsync(unpublished, PublicationStatus.Active);

        await node.UnpublishAsync();

        await node.AssertStatusAsync(unpublished, PublicationStatus.Retired);
    }

    /// <summary>
    /// The unpublish emptied the slot and stopped before it wrote the journal. Only that version's executable is sure to be
    /// kept; the one it replaced may be deleted already.
    /// </summary>
    private static async Task RestoreAfterAnInterruptedUnpublishAsync(JournalDatabases databases)
    {
        var replaced = await PublishAsync(databases, "version-1");
        var unpublished = await PublishAsync(databases, "version-2");
        await using var node = new PublishingNode(databases);
        await node.StopAfterUnpublishSwitchAsync("version-2");
        await node.AssertStatusAsync(replaced, PublicationStatus.Retired);
        await node.AssertStatusAsync(unpublished, PublicationStatus.Active);

        await AssertRestoresAsync(node, "version-2", unpublished, replaced);
    }

    /// <summary>The unpublished version served, although its record never became active.</summary>
    private static async Task RestoreAfterAnInterruptedPublishAndUnpublishAsync(JournalDatabases databases)
    {
        var replaced = await PublishAsync(databases, "version-1");
        var unpublished = await StopAfterSwitchAsync(databases, "version-2");
        await using var node = new PublishingNode(databases);
        await node.StopAfterUnpublishSwitchAsync("version-2");
        await node.AssertStatusAsync(replaced, PublicationStatus.Active);
        await node.AssertStatusAsync(unpublished, PublicationStatus.Candidate);

        await AssertRestoresAsync(node, "version-2", unpublished, replaced);
    }

    /// <summary>The next publish finishes the unpublish that stopped, so its record does not stay active.</summary>
    private static async Task RestoreAfterAnEarlierInterruptedUnpublishAsync(JournalDatabases databases)
    {
        var earlier = await PublishAsync(databases, "version-1");
        await using var node = new PublishingNode(databases);
        await node.StopAfterUnpublishSwitchAsync("version-1");
        var unpublished = (await node.PublishAsync("version-2")).PublicationId;
        await node.AssertConvergedAsync(unpublished, earlier);
        await node.UnpublishAsync();

        await AssertRestoresAsync(node, "version-2", unpublished, earlier);
    }

    private static async Task ShellStartFinishesAnInterruptedUnpublishAsync(JournalDatabases databases)
    {
        var unpublished = await PublishAsync(databases, "version-1");
        await using var node = new PublishingNode(databases);
        await node.StopAfterUnpublishSwitchAsync("version-1");
        var interrupted = await StopAfterSwitchAsync(databases, "version-2");
        await node.AssertLaggingAsync(interrupted, unpublished);

        await node.StartShellAsync();

        await node.AssertConvergedAsync(interrupted, unpublished);
        Assert.NotNull((await node.ReferenceAsync(unpublished)).DeletedAt);
    }

    /// <summary>
    /// An unpublish fails after its switch and serves its publication again. Until another activation holds the slot, nobody
    /// may retire that publication's record or reference.
    /// </summary>
    private static async Task RestoreBesideAnUnpublishBeingUndoneAsync(JournalDatabases databases)
    {
        var serving = await PublishAsync(databases, "version-1");
        DeactivationUndoneWhenResumed? undone = null;
        await using var unpublishing = new PublishingNode(databases, wrapSwitch: (inner, _, bindings) => undone = new DeactivationUndoneWhenResumed(inner, bindings));
        var unpublish = unpublishing.UnpublishAsync();
        Assert.Same(undone!.Paused, await Task.WhenAny(unpublish, undone.Paused));
        await using var restoring = new PublishingNode(databases, wrapSwitch: (inner, _, _) => new BeforeActivation(inner, async () =>
        {
            undone.Resume();
            await Task.WhenAny(unpublish);
        }));

        var refusal = await Assert.ThrowsAsync<PublicationActivationException>(restoring.RestoreAsync);

        Assert.Equal(PublicationFailureCodes.SlotRevisionConflict, refusal.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => unpublish);

        await using var node = new PublishingNode(databases);
        await node.AssertConvergedAsync(serving);
        await node.AssertServingAsync(serving);
        Assert.Null((await node.ReferenceAsync(serving)).DeletedAt);
    }

    private static async Task AssertRestoresAsync(PublishingNode node, string versionId, params string[] retired)
    {
        var restored = (await node.RestoreAsync()).ActiveActivationId!;

        Assert.Equal(ArtifactId(versionId), (await node.ReferenceAsync(restored)).ArtifactId);
        await node.AssertConvergedAsync(restored, retired);
        await node.AssertServingAsync(restored);
        foreach (var publicationId in retired)
            Assert.NotNull((await node.ReferenceAsync(publicationId)).DeletedAt);
    }

    private static async Task<string> PublishAsync(JournalDatabases databases, string versionId)
    {
        await using var node = new PublishingNode(databases);
        return (await node.PublishAsync(versionId)).PublicationId;
    }

    /// <summary>
    /// Publishes in a process that stops for good once its switch commits, and returns the publication the slot then names.
    /// With <paramref name="slotOnly"/> the switch moves the slot alone, which leaves it naming a publication that does not serve.
    /// </summary>
    private static async Task<string> StopAfterSwitchAsync(JournalDatabases databases, string versionId, bool slotOnly = false)
    {
        PauseAfterSwitch? stopping = null;
        await using (var stopped = new PublishingNode(databases, wrapSwitch: (inner, authority, _) => stopping = new PauseAfterSwitch(slotOnly ? new SlotOnlySwitch(inner, authority) : inner)))
        {
            var publish = stopped.PublishAsync(versionId);
            Assert.Same(stopping!.Paused, await Task.WhenAny(publish, stopping.Paused));
        }

        await using var node = new PublishingNode(databases);
        return (await node.SlotPublicationAsync())!;
    }

    private static string ArtifactId(string versionId) => $"artifact-{versionId}";

    private static WorkflowExecutable Executable(string versionId) => new(
        new WorkflowExecutableIdentity(ArtifactId(versionId), DefinitionId, versionId, "1.0.0", $"sha256:{ArtifactId(versionId)}"),
        new ExecutableNode(
            NodeId,
            NodeId,
            "test/activity",
            "1.0.0",
            "test",
            JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, RuntimeInputBinding>(),
            new Dictionary<string, string>()),
        DateTimeOffset.UtcNow,
        new Dictionary<string, string>(),
        IncidentStrategyBuiltIns.FaultReference);

    /// <summary>One process over the shared databases: its own contexts, EF stores, coordinator, activator, publish handler and shell-start pass.</summary>
    internal sealed class PublishingNode : IAsyncDisposable
    {
        private readonly PublishingSnapshotReviewDbContext _publishing;
        private readonly RuntimeDbContext _runtime;
        private readonly PublishWorkflowRequestHandler _handler;
        private readonly CompleteInterruptedPublicationsStartupTask _publishingShellStart;

        public PublishingNode(
            JournalDatabases databases,
            Func<IWorkflowActivationSwitch, IWorkflowActivationAuthority, IWorkflowTriggerBindingStore, IWorkflowActivationSwitch>? wrapSwitch = null,
            Func<IPublicationRecordStore, IPublicationRecordStore>? wrapRecords = null,
            bool preflightSlotsBeforeTheyMoved = false)
        {
            _publishing = databases.Provider.Publishing(databases.Publishing, []);
            _runtime = databases.Provider.Runtime(databases.Runtime, []);
            var access = TestAccess.Scoped("tenant-journal");
            var time = TimeProvider.System;
            Executables = new EfWorkflowExecutableStore(_runtime, access);
            Records = new EfPublicationRecordStore(_publishing, access);
            Authority = new EfWorkflowActivationAuthority(_runtime, access);
            Bindings = new EfWorkflowTriggerBindingStore(_runtime, access);
            References = new EfWorkflowExecutableSourceReferenceStore(_runtime, access, ActivityPublicationScope.RecoveryCodec);
            var activationSwitch = new EfWorkflowActivationSwitch(Authority, Bindings, References, access, time);
            var records = wrapRecords?.Invoke(Records) ?? Records;
            Coordinator = new(Authority, wrapSwitch?.Invoke(activationSwitch, Authority, Bindings) ?? activationSwitch, References, time, Bindings);
            Activator = new PublicationActivator(Coordinator, records, Authority, References, time, Log);
            _handler = new PublishWorkflowRequestHandler(
                new FixedCompiler(),
                Executables,
                References,
                new WorkflowTriggerBindingExtractor([]),
                Bindings,
                new EmptyWorkflowDefinitionVersionLayoutStore(),
                preflightSlotsBeforeTheyMoved ? new SlotsBeforeTheyMoved(Authority) : Authority,
                new InMemoryPublicationPolicyStore(),
                new PublicationPolicyResolver(),
                records,
                new PublicationPreflightService(),
                Activator,
                new ImmediateLockProvider(),
                time,
                workflowVersionStore: new EveryVersionStore(DefinitionId),
                expressionValidator: new ValidExpressions());
            _publishingShellStart = new(new OccupiedActivationSlots(References, Authority, time), Activator, NullLogger<CompleteInterruptedPublicationsStartupTask>.Instance);
        }

        public RecordingLogger<PublicationActivator> Log { get; } = new();
        private SlotActivationCoordinator Coordinator { get; }
        private PublicationActivator Activator { get; }
        private EfPublicationRecordStore Records { get; }
        private EfWorkflowActivationAuthority Authority { get; }
        private EfWorkflowTriggerBindingStore Bindings { get; }
        private EfWorkflowExecutableSourceReferenceStore References { get; }
        private IWorkflowExecutableStore Executables { get; }

        public Task<PublishedWorkflowView> PublishAsync(string versionId) =>
            _handler.Handle(new PublishWorkflow(versionId), CancellationToken.None);

        /// <summary>Unpublishes a version in a process that stops once its switch commits.</summary>
        public async Task StopAfterUnpublishSwitchAsync(string versionId)
        {
            var slot = (await Authority.FindAsync(DefinitionId, SlotName))!;
            Assert.True((await Coordinator.DeactivateAsync(new(Executable(versionId), SlotName, PublicationActivator.Source, slot.Revision))).Succeeded);
        }

        public Task UnpublishAsync() =>
            new PublicationSlotUnpublisher(Authority, Coordinator, Records, Executables, References, new ImmediateLockProvider(), TimeProvider.System)
                .UnpublishAsync(DefinitionId, SlotName, CancellationToken.None);

        public Task<WorkflowActivationSlot> RestoreAsync() =>
            new PublicationSlotRestorer(Authority, Records, Activator, Executables, References, new EveryVersionStore(DefinitionId), new ImmediateLockProvider(), TimeProvider.System)
                .RestoreAsync(DefinitionId, SlotName, CancellationToken.None);

        public async Task<PublicationCompletionResult> CompleteAsync() => await Activator.CompleteAsync(DefinitionId, SlotName);

        /// <summary>Publishing's shell-start pass.</summary>
        public Task StartShellAsync() => _publishingShellStart.ExecuteAsync(CancellationToken.None);

        public async Task<string?> SlotPublicationAsync() =>
            (await Authority.FindAsync(DefinitionId, SlotName))?.ActiveActivationId;

        public async Task<IReadOnlyCollection<PublicationRecord>> JournalAsync() => await Records.ListBySlotAsync(SlotId);

        public async Task<WorkflowExecutableSourceReference> ReferenceAsync(string publicationId) =>
            await References.FindAsync(WorkflowActivationReferenceIdentity.Create(publicationId))
            ?? throw new InvalidOperationException($"Publication '{publicationId}' has no source reference.");

        /// <summary>Asserts which of the journal's publications serve: those whose activation the switch has switched on.</summary>
        public async Task AssertServingAsync(params string[] activationIds)
        {
            var serving = new List<string>();
            foreach (var publication in await JournalAsync())
                if (await Bindings.FindActivationStateAsync(publication.PublicationId) == WorkflowActivationProjectionState.Active)
                    serving.Add(publication.PublicationId);
            Assert.Equal(activationIds.Order(StringComparer.Ordinal), serving.Order(StringComparer.Ordinal));
        }

        /// <summary>
        /// Asserts the journal an interrupted publish leaves behind: the slot names <paramref name="publicationId"/>, still
        /// a candidate with no activation time, and <paramref name="replaced"/> is still active.
        /// </summary>
        public async Task AssertLaggingAsync(string publicationId, params string[] replaced)
        {
            Assert.Equal(publicationId, await SlotPublicationAsync());
            var publication = await FindAsync(publicationId);
            Assert.Equal((PublicationStatus.Candidate, (DateTimeOffset?)null), (publication.Status, publication.ActivatedAt));
            foreach (var other in replaced)
                Assert.Equal(PublicationStatus.Active, (await FindAsync(other)).Status);
        }

        /// <summary>
        /// Asserts that the journal matches the slot: the slot names <paramref name="publicationId"/>, the only active
        /// publication, with an activation time, and each replaced publication is retired with both times.
        /// </summary>
        public async Task AssertConvergedAsync(string publicationId, params string[] replaced)
        {
            Assert.Equal(publicationId, await SlotPublicationAsync());
            var active = Assert.Single(await JournalAsync(), publication => publication.Status == PublicationStatus.Active);
            Assert.Equal(publicationId, active.PublicationId);
            Assert.NotNull(active.ActivatedAt);
            Assert.Null(active.RetiredAt);
            foreach (var other in replaced)
            {
                var retired = await FindAsync(other);
                Assert.Equal(PublicationStatus.Retired, retired.Status);
                Assert.NotNull(retired.ActivatedAt);
                Assert.NotNull(retired.RetiredAt);
            }
        }

        public async Task AssertStatusAsync(string publicationId, PublicationStatus status) =>
            Assert.Equal(status, (await FindAsync(publicationId)).Status);

        public async ValueTask DisposeAsync()
        {
            await _publishing.DisposeAsync();
            await _runtime.DisposeAsync();
        }

        private async Task<PublicationRecord> FindAsync(string publicationId) =>
            await Records.FindAsync(publicationId) ?? throw new InvalidOperationException($"Publication '{publicationId}' has no record.");
    }

    /// <summary>
    /// A deactivation that fails once it has committed, as a host's does when a trigger observer fails after an unpublish:
    /// it stops there until it is resumed, then switches the activation back on at the revision it produced and throws.
    /// </summary>
    private sealed class DeactivationUndoneWhenResumed(IWorkflowActivationSwitch inner, IWorkflowTriggerBindingStore bindings) : ForwardingActivationSwitch(inner)
    {
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Paused => _paused.Task;
        public void Resume() => _resumed.TrySetResult();

        public override async ValueTask<WorkflowActivationTransition> TryDeactivateAsync(WorkflowDeactivationSlotRequest request, CancellationToken cancellationToken = default)
        {
            var transition = await base.TryDeactivateAsync(request, cancellationToken);
            _paused.TrySetResult();
            await _resumed.Task;
            var activationId = transition.ReplacedActivationId!;
            await bindings.PrepareActivationAsync(activationId, [], CancellationToken.None);
            await base.TryActivateAsync(new(request.WorkflowDefinitionId, request.SlotName, activationId, request.Source,
                transition.Slot.Revision, request.UpdatedAt), CancellationToken.None);
            throw new InvalidOperationException("The trigger observers failed.");
        }
    }

    private sealed class BeforeActivation(IWorkflowActivationSwitch inner, Func<Task> before) : ForwardingActivationSwitch(inner)
    {
        public override async ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default)
        {
            await before();
            return await base.TryActivateAsync(request, cancellationToken);
        }
    }

    /// <summary>Preflight as a publish that read the slots before another node's activation moved them: every slot is empty.</summary>
    private sealed class SlotsBeforeTheyMoved(IWorkflowActivationAuthority inner) : IWorkflowActivationAuthority
    {
        public ValueTask<WorkflowActivationSlot?> FindAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<WorkflowActivationSlot?>(null);

        public ValueTask<IReadOnlyCollection<WorkflowActivationSlot>> ListByDefinitionAsync(string workflowDefinitionId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyCollection<WorkflowActivationSlot>>([]);

        public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) =>
            inner.TryActivateAsync(request, cancellationToken);

        public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(
            string workflowDefinitionId,
            string slotName,
            WorkflowActivationSource source,
            long expectedRevision,
            DateTimeOffset updatedAt,
            CancellationToken cancellationToken = default) =>
            inner.TryDeactivateAsync(workflowDefinitionId, slotName, source, expectedRevision, updatedAt, cancellationToken);
    }

    /// <summary>Compiles each version id to its own artifact with one start node.</summary>
    private sealed class FixedCompiler : IWorkflowExecutableCompiler
    {
        public ValueTask<WorkflowExecutable> CompileAsync(WorkflowExecutableCompileRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Executable(request.VersionId));
    }

    private sealed class ValidExpressions : IExpressionDraftSemanticValidator
    {
        public ValueTask<ExpressionDraftValidationResult> ValidateAsync(WorkflowDefinitionState state, string documentScope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new ExpressionDraftValidationResult(ExpressionDraftValidationState.Valid, []));
    }

    /// <summary>
    /// Holds the <paramref name="transitionNumber"/>th journal transition for good, as a process stopping just before it
    /// would: the slot, the projections and the references are complete, and the journal has been written up to there.
    /// </summary>
    private sealed class PauseOnTransition(IPublicationRecordStore inner, int transitionNumber) : IPublicationRecordStore
    {
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _transitions;

        public Task Paused => _paused.Task;

        public async ValueTask<bool> TryTransitionAsync(PublicationRecord publication, PublicationStatus expectedStatus, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _transitions) == transitionNumber)
            {
                _paused.SetResult();
                await new TaskCompletionSource().Task;
            }

            return await inner.TryTransitionAsync(publication, expectedStatus, cancellationToken);
        }

        public ValueTask SaveAsync(PublicationRecord publication, CancellationToken cancellationToken = default) => inner.SaveAsync(publication, cancellationToken);
        public ValueTask<PublicationRecord?> FindAsync(string publicationId, CancellationToken cancellationToken = default) => inner.FindAsync(publicationId, cancellationToken);
        public ValueTask<IReadOnlyCollection<PublicationRecord>> ListBySlotAsync(string slotId, CancellationToken cancellationToken = default) => inner.ListBySlotAsync(slotId, cancellationToken);
    }

    /// <summary>
    /// Moves the slot alone, which no switch does: the slot then names an activation whose projection is prepared and
    /// serves nothing, as only a fault or a manual change leaves one.
    /// </summary>
    private sealed class SlotOnlySwitch(IWorkflowActivationSwitch inner, IWorkflowActivationAuthority authority) : ForwardingActivationSwitch(inner)
    {
        public override ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default) =>
            authority.TryActivateAsync(request, cancellationToken);
    }
}
