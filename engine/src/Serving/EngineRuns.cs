using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>The separate Foundation namespace for scoped Test Run reads.</summary>
internal sealed record EngineTestRuns(EngineRuns Reads);

/// <summary>
/// The workflow runs an engine host's foundation holds, for an engine shell's run reads (Studio's Runs page): the
/// foundation's reads and the one tenant the host binds them to. The engine's hosting feature registers it. A caller sees
/// these runs only in that tenant.
/// </summary>
public sealed class EngineRuns
{
    private readonly Func<CancellationToken, ValueTask<IActorReads>> _reads;

    /// <param name="tenant">The tenant the host's foundation binds: its runs are this tenant's.</param>
    /// <param name="reads">The foundation's reads, opened when first needed.</param>
    public EngineRuns(BoundScope tenant, Func<CancellationToken, ValueTask<IActorReads>> reads)
    {
        Tenant = tenant ?? throw new ArgumentNullException(nameof(tenant));
        _reads = reads ?? throw new ArgumentNullException(nameof(reads));
    }

    /// <summary>The tenant the host's foundation binds.</summary>
    public BoundScope Tenant { get; }

    internal ValueTask<IActorReads> OpenReadsAsync(CancellationToken token) => _reads(token);

    /// <summary>Reads the committed workflow run with this exact reference. A non-workflow actor still occupies the reference.</summary>
    public async ValueTask<(bool Missing, (ActorView View, WorkflowRunHeader Run)? Run)> GetAsync(ActorRef actor,
        CancellationToken cancellationToken = default)
    {
        var reads = await _reads(cancellationToken);
        var view = await reads.GetAsync(Tenant, actor, cancellationToken);
        if (view is null)
            return (true, null);
        if (view.Header.Ref != actor || view.Header.Tenant != Tenant.Tenant ||
            WorkflowActor.DescribeRun(view.Header) is not { Model: not DetachedRegisteredWork.ModelKey } run)
            return (false, null);
        return (false, (view, run));
    }

    /// <summary>Reads committed output from this exact end in the host's tenant.</summary>
    public async ValueTask<ActorTerminalOutput?> ReadTerminalOutputAsync(ActorRef actor, long endedAt, bool includeValues,
        CancellationToken cancellationToken = default)
    {
        var reads = await _reads(cancellationToken);
        return reads is IActorTerminalOutputReads output
            ? await output.ReadTerminalOutputAsync(Tenant, actor, endedAt, includeValues, cancellationToken)
            : null;
    }

    /// <summary>
    /// Reads this run's committed state in the host's tenant, for inspection (spec 1266); null when the foundation offers
    /// no such read or holds no state for the run.
    /// </summary>
    internal async ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(ActorRef actor, CancellationToken cancellationToken = default) =>
        await _reads(cancellationToken) is IActorCommittedStateReads state
            ? await state.ReadCommittedStateAsync(Tenant, actor, cancellationToken)
            : null;

    /// <summary>
    /// Whether this run has done all it can for now: it goes on when an event or a timer reaches it, or when an operator
    /// steps in. A run that waits for its own background work or for a child run is still working.
    /// </summary>
    public async ValueTask<bool> IsWaitingAsync(ActorRef actor, CancellationToken cancellationToken = default) =>
        await ReadCommittedStateAsync(actor, cancellationToken) is { Status: ActorStatus.Running } run &&
        (run.Parked || run.State is { } json && JsonSerializer.Deserialize<NativeState>(json) is
            { Agenda.Count: 0, Waits: { Count: > 0 } waits } && waits.Values.All(wait => wait.Kind is "event" or "timer"));

    /// <summary>The message of the fault that ended this run, when its journal recorded one.</summary>
    public async ValueTask<string?> ReadFaultAsync(ActorRef actor, CancellationToken cancellationToken = default)
    {
        PageToken? from = null;
        do
        {
            var page = await TailAsync(actor, from, cancellationToken);
            foreach (var entry in page.Items)
            {
                using var json = JsonDocument.Parse(entry.Entry);
                if (NativeStructuralJournal.Read(json.RootElement, out var record) && record is { Kind: NativeJournalKind.Incident, Open: false })
                    return record.Message ?? record.Code;
            }
            from = page.Items.Count == 0 ? null : page.Next;
        } while (from is not null);
        return null;
    }

    internal async ValueTask<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(ActorRef actor, string activityExecution, CancellationToken token) =>
        await _reads(token) is IActorRecordedValues values ? await values.ListRecordedValuesAsync(Tenant, actor, activityExecution, token) : [];

    internal async ValueTask<ActorRecordedValuePayload?> ReadRecordedValueAsync(ActorRef actor, string activityExecution, long revision,
        int ordinal, string subject, string correlation, CancellationToken token) =>
        await _reads(token) is IActorRecordedValues values
            ? await values.ReadRecordedValueAsync(Tenant, actor, activityExecution, revision, ordinal, subject, correlation, token)
            : null;

    internal async ValueTask<bool> EraseRecordedValueAsync(ActorRef actor, string activityExecution, long revision, int ordinal, CancellationToken token) =>
        await _reads(token) is IActorRecordedValues values &&
        await values.EraseRecordedValueAsync(Tenant, actor, activityExecution, revision, ordinal, token);

    /// <summary>Reads a committed journal page for this run in the host's tenant.</summary>
    public async ValueTask<Page<JournalEntry>> TailAsync(ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default)
    {
        var reads = await _reads(cancellationToken);
        return await reads.TailAsync(Tenant, actor, from, cancellationToken);
    }

    /// <summary>Whether this host's selected foundation supports sequenced journal reads.</summary>
    public async ValueTask<bool> SupportsSequencedJournalAsync(CancellationToken cancellationToken = default) =>
        await _reads(cancellationToken) is IActorSequencedJournalReads;

    /// <summary>Whether the selected foundation can read kept delivery metadata for an exact Park.</summary>
    public async ValueTask<bool> SupportsParkInboxAsync(CancellationToken cancellationToken = default) =>
        await _reads(cancellationToken) is IActorParkInboxReads;

    /// <summary>Reads a kept delivery page for the selected Park in the host's bound tenant.</summary>
    public async ValueTask<Page<ParkInboxEntry>?> ReadParkInboxAsync(ActorRef actor, string selection, PageToken? from,
        CancellationToken cancellationToken = default)
    {
        var reads = await _reads(cancellationToken);
        return reads is IActorParkInboxReads inbox
            ? await inbox.ReadParkInboxAsync(Tenant, actor, selection, from, cancellationToken)
            : null;
    }

    /// <summary>Whether the selected foundation carries indexed playback.</summary>
    public async ValueTask<bool> SupportsPlaybackAsync(CancellationToken cancellationToken = default) =>
        await _reads(cancellationToken) is IActorPlaybackReads;

    /// <summary>Reads a ranked occurrence window in the host's tenant.</summary>
    public async ValueTask<ActorPlaybackPage?> ReadPlaybackAsync(ActorRef actor, ActorPlaybackQuery query,
        CancellationToken cancellationToken = default)
    {
        var reads = await _reads(cancellationToken);
        return reads is IActorPlaybackReads playback
            ? await playback.ReadPlaybackAsync(Tenant, actor, query, cancellationToken)
            : throw new NotSupportedException("The configured foundation does not expose indexed playback.");
    }

    /// <summary>Reads a bounded retained sequence window in the host's bound tenant.</summary>
    public async ValueTask<ActorSequencedJournalPage?> ReadSequencedJournalAsync(ActorRef actor, long afterSequence,
        long? upperSequence, int limit, CancellationToken cancellationToken = default)
    {
        var reads = await _reads(cancellationToken);
        return reads is IActorSequencedJournalReads sequenced
            ? await sequenced.ReadSequencedJournalAsync(Tenant, actor, afterSequence, upperSequence, limit, cancellationToken)
            : throw new NotSupportedException("The configured foundation does not expose a sequenced journal.");
    }

    /// <summary>
    /// The workflow runs of the host's tenant, one page after another until the last, filtered by definition when one is
    /// given. Each is the actor's view and what its header says about the run.
    /// </summary>
    public IAsyncEnumerable<(ActorView View, WorkflowRunHeader Run)> ListAsync(string? definition,
        CancellationToken cancellationToken = default) => ListAsync(ByDefinition(definition), isolated: false, cancellationToken);

    /// <summary>The same runs, only those of one definition that run one executable now.</summary>
    internal IAsyncEnumerable<(ActorView View, WorkflowRunHeader Run)> ListAsync(string definition, string executable,
        CancellationToken cancellationToken) => ListAsync(new ActorQuery(Labels: new Dictionary<string, string>
        {
            [WorkflowActor.DefinitionLabel] = definition,
            [WorkflowActor.ExecutableLabel] = executable
        }), isolated: false, cancellationToken);

    internal IAsyncEnumerable<(ActorView View, WorkflowRunHeader Run)> ListTestRunsAsync(
        CancellationToken cancellationToken) => ListAsync(new ActorQuery(), isolated: true, cancellationToken);

    /// <summary>How many workflow runs of the host's tenant each executable has. A run counts for the executable it runs now.</summary>
    internal async ValueTask<IReadOnlyDictionary<string, int>> CountByExecutableAsync(CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (await _reads(cancellationToken) is not IActorLabelCounts labels)
        {
            await foreach (var (_, run) in ListAsync(definition: null, cancellationToken)) Add(run.Workflow, 1);
            return counts;
        }

        var labelled = await labels.CountByLabelAsync(Tenant, WorkflowActor.ActorType,
            WorkflowActor.ExecutableLabel, cancellationToken);
        foreach (var (executable, count) in labelled.Counts)
            if (executable != DetachedRegisteredWork.ModelKey) Add(executable, count);
        foreach (var view in labelled.Unlabelled)
            if (Project(view, isolated: false) is { Run: var run }) Add(run.Workflow, 1);
        return counts;

        void Add(string executable, int count) => counts[executable] = counts.GetValueOrDefault(executable) + count;
    }

    private async IAsyncEnumerable<(ActorView View, WorkflowRunHeader Run)> ListAsync(ActorQuery query, bool isolated,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var candidate in ListCandidatesAsync(query, isolated, cancellationToken))
            if (candidate is { } run)
                yield return run;
    }

    // A bounded consumer must account for each row in the physical scan, including rows it cannot project.
    internal IAsyncEnumerable<(ActorView View, WorkflowRunHeader Run)?> ListCandidatesAsync(
        string? definition, bool isolated, CancellationToken cancellationToken) => ListCandidatesAsync(ByDefinition(definition), isolated, cancellationToken);

    private static ActorQuery ByDefinition(string? definition) => new(Labels: definition is null ? null
        : new Dictionary<string, string> { [WorkflowActor.DefinitionLabel] = definition });

    private async IAsyncEnumerable<(ActorView View, WorkflowRunHeader Run)?> ListCandidatesAsync(
        ActorQuery query, bool isolated, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        PageToken? from = null;
        do
        {
            var page = await ReadPageAsync(query, from, isolated, cancellationToken);
            foreach (var candidate in page.Items) yield return candidate;
            from = page.Next;
        } while (from is not null);
    }

    /// <summary>Reads one page of the tenant's published runs in the query's order. A row that is not such a run is null.</summary>
    internal ValueTask<Page<(ActorView View, WorkflowRunHeader Run)?>> ReadPageAsync(ActorQuery query, PageToken? from,
        CancellationToken cancellationToken) => ReadPageAsync(query, from, isolated: false, cancellationToken);

    private async ValueTask<Page<(ActorView View, WorkflowRunHeader Run)?>> ReadPageAsync(ActorQuery query, PageToken? from,
        bool isolated, CancellationToken cancellationToken)
    {
        var reads = await _reads(cancellationToken);
        var page = await reads.ListAsync(Tenant, query with { Type = WorkflowActor.ActorType }, from, cancellationToken);
        return new(page.Items.Select(view => Project(view, isolated)).ToArray(), page.Next, page.AsOf);
    }

    private (ActorView View, WorkflowRunHeader Run)? Project(ActorView view, bool isolated) =>
        view.Header.Tenant == Tenant.Tenant && WorkflowActor.DescribeRun(view.Header) is { Model: not DetachedRegisteredWork.ModelKey } run &&
            (run.TestStart is not null) == isolated ? (view, run) : null;
}
