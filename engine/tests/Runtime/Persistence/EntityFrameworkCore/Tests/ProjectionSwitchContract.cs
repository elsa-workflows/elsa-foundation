using System.Data.Common;
using System.Globalization;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using static Elsa.Persistence.EntityFrameworkCore.Tests.ProviderFailures;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

/// <summary>
/// How the EF activation switch retries, and how the trigger-binding store's read of a projection's state does (#2265):
/// what they read again, what they report once their attempts run out, and what they must not retry. Every scenario
/// starts with an empty slot and <see cref="Candidate"/> prepared, with one row in the store it names.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Scenarios"/> inject the race at a fixed point. The commit scenarios make the switch's save fail; that is
/// the same save whichever store's rows it writes, so they run once. The projection scenarios run for each store: a state
/// moved inside the switch's own transaction, or rows that disagree with their state. The state-read scenarios, for the
/// trigger-binding store alone (the schedule store answers from the state and reads no rows), let another context commit
/// between two of the read's statements, which run outside any transaction.
/// </para>
/// <para>
/// <see cref="InterleavedSwitchScenarios"/> let another context commit while a switch's transaction is open. SQLite begins
/// it with <c>BEGIN IMMEDIATE</c>, so that cannot happen there, and they run on PostgreSQL.
/// </para>
/// </remarks>
internal static class ProjectionSwitchContract
{
    public const string TriggerBindings = "trigger-bindings";
    public const string RecurringSchedules = "recurring-schedules";
    private const string Candidate = "activation-a";
    private const string Other = "activation-b";
    private static readonly string[] BothStores = [TriggerBindings, RecurringSchedules];
    private static readonly string CandidateSwitch = ProjectionStoreHarness.SwitchName(Candidate);

    private static readonly Dictionary<string, Func<ProjectionStoreHarness, Task>> Commits = new()
    {
        ["a-switch-that-lost-its-write-reads-again-and-switches"] = async harness =>
        {
            var saves = new FailingSaveInterceptor(LostRace, failures: 1);

            Assert.Null((await SwitchAsync(harness, saves)).Failure);

            Assert.Equal(2, saves.Attempts);
            await AssertServesAsync(harness);
        },
        ["a-switch-that-keeps-losing-its-write-reports-it-changed-concurrently-and-rolls-back"] = async harness =>
        {
            var saves = new FailingSaveInterceptor(LostRace);

            var (failure, tracked) = await SwitchAsync(harness, saves);

            Assert.Equal($"{CandidateSwitch} changed concurrently; retry the operation.", Assert.IsType<InvalidOperationException>(failure).Message);
            Assert.IsType<DbUpdateConcurrencyException>(failure.InnerException);
            Assert.Equal((EfWriteRetry.DefaultMaxAttempts, 0), (saves.Attempts, tracked));
            await AssertPreparedAsync(harness);
        },
        // A deadlock victim's transaction is gone, so the switch reads again in a new one. Switches of two slots that
        // write shared rows in opposite orders can deadlock.
        ["a-switch-chosen-as-a-deadlock-victim-retries-and-switches"] = async harness =>
        {
            var saves = FailingSaveInterceptor.WrappedDeadlock(failures: 1);

            Assert.Null((await SwitchAsync(harness, saves)).Failure);

            Assert.Equal(2, saves.Attempts);
            await AssertServesAsync(harness);
        },
        ["a-switch-that-keeps-deadlocking-reports-the-transient-conflict-and-rolls-back"] = async harness =>
        {
            var saves = FailingSaveInterceptor.WrappedDeadlock();

            var (failure, tracked) = await SwitchAsync(harness, saves);

            Assert.Equal($"{CandidateSwitch} encountered a transient write conflict; retry the operation.", Assert.IsType<InvalidOperationException>(failure).Message);
            Assert.Equal((EfWriteRetry.DefaultMaxAttempts, 0), (saves.Attempts, tracked));
            await AssertPreparedAsync(harness);
        },
        // The direction a wider retry would hide: a provider failure that is no write conflict is reported at once.
        ["a-switch-whose-provider-fails-otherwise-is-not-retried"] = async harness =>
        {
            var saves = FailingSaveInterceptor.WrappedProviderFailure();

            var (failure, tracked) = await SwitchAsync(harness, saves);

            Assert.Equal($"{CandidateSwitch} could not be committed.", Assert.IsType<InvalidOperationException>(failure).Message);
            Assert.Equal((1, 0), (saves.Attempts, tracked));
            await AssertPreparedAsync(harness);
        }
    };

    private static readonly Dictionary<string, Func<ProjectionStoreHarness, Task>> Projections = new()
    {
        // The state moves after the switch read it and before it reads the rows. The switch reads again before it writes
        // anything: a switch that wrote first would lose its write to the revision and also converge, with two saves.
        ["a-switch-whose-state-moved-while-it-read-reads-again-before-it-writes"] = async harness =>
        {
            var moves = MoveStatesBeforeRows(harness, times: 1);
            var saves = new SaveCounter();

            Assert.Null((await SwitchAsync(harness, moves, saves)).Failure);

            Assert.Equal((1, 1), (moves.Interleaved, saves.Saves));
            await AssertServesAsync(harness);
        },
        ["a-switch-whose-state-keeps-moving-while-it-reads-reports-it-changed-concurrently-and-rolls-back"] = async harness =>
        {
            var moves = MoveStatesBeforeRows(harness);
            var saves = new SaveCounter();

            var (failure, tracked) = await SwitchAsync(harness, moves, saves);

            Assert.Equal($"{CandidateSwitch} changed concurrently; retry the operation.", Assert.IsType<InvalidOperationException>(failure).Message);
            Assert.Null(failure.InnerException);
            Assert.Equal((EfWriteRetry.DefaultMaxAttempts, 0, 0), (moves.Interleaved, saves.Saves, tracked));
            await AssertPreparedAsync(harness);
        },
        // The direction a retry must not hide: rows that disagree with a state nothing moved are corrupt, reported as such
        // at once, not retried as a concurrent switch until the attempts run out.
        ["a-switch-whose-rows-disagree-with-a-state-that-stood-still-reports-the-projection-corrupt"] = async harness =>
        {
            await harness.DeleteRowsAsync(Candidate);

            var (failure, _) = await SwitchAsync(harness);

            Assert.StartsWith($"{harness.Projection(Candidate)} does not match its", Assert.IsType<InvalidDataException>(failure).Message, StringComparison.Ordinal);
        }
    };

    private static readonly Dictionary<string, Func<ProjectionStoreHarness, Task>> StateReads = new()
    {
        ["a-state-read-that-a-switch-interleaved-answers-after-it"] = async harness =>
        {
            var switches = await SwitchBackAndForthBeforeRowsAsync(harness, times: 1);
            await using var context = harness.Open(switches);

            Assert.Equal(WorkflowActivationProjectionState.Replaced, await harness.FindStateAsync(context, Candidate));

            Assert.Equal(1, switches.Interleaved);
        },
        ["a-state-read-that-switches-keep-interleaving-reports-it-changed-concurrently"] = async harness =>
        {
            var switches = await SwitchBackAndForthBeforeRowsAsync(harness);
            await using var context = harness.Open(switches);

            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => harness.FindStateAsync(context, Candidate).AsTask());

            Assert.Equal($"{harness.Projection(Candidate)} changed concurrently; retry the operation.", failure.Message);
            Assert.Equal(EfWriteRetry.DefaultMaxAttempts, switches.Interleaved);
        },
        // The state read is of the first generation, its rows of the second. Both generations start at the creation
        // revision, so a read that compared revisions alone would report the new projection corrupt.
        ["a-state-read-across-a-projection-deleted-and-prepared-again-answers-for-the-new-one"] = async harness =>
        {
            var again = PrepareAgainBeforeRows(harness, inTransaction: false);
            await using var context = harness.Open(again);

            Assert.Equal(WorkflowActivationProjectionState.Prepared, await harness.FindStateAsync(context, Candidate));

            Assert.Equal(1, again.Interleaved);
            Assert.Equal([(2, false)], await harness.RowsAsync(Candidate));
        }
    };

    private static readonly Dictionary<string, Func<ProjectionStoreHarness, Task>> InterleavedSwitches = new()
    {
        // Another host discards the candidate and prepares it again with other content while the switch's transaction is
        // open. The switch still reads the first generation, so its write must lose: it reads again and switches the second.
        ["a-switch-across-a-projection-discarded-and-prepared-again-reads-again-and-switches-the-new-one"] = async harness =>
        {
            var again = PrepareAgainBeforeRows(harness, inTransaction: true);
            await using var context = harness.Open(again);

            await harness.SwitchAsync(context, Candidate);

            Assert.Equal(1, again.Interleaved);
            await AssertServesAsync(harness, generation: 2);
        }
    };

    private static readonly Dictionary<string, Func<ProjectionStoreHarness, Task>> AllScenarios =
        Commits.Concat(Projections).Concat(StateReads).Concat(InterleavedSwitches).ToDictionary(scenario => scenario.Key, scenario => scenario.Value);

    public static TheoryData<string, string> Scenarios =>
        Cases(([TriggerBindings], Commits.Keys), (BothStores, Projections.Keys), ([TriggerBindings], StateReads.Keys));

    public static TheoryData<string, string> InterleavedSwitchScenarios => Cases((BothStores, InterleavedSwitches.Keys));

    /// <summary>Runs a scenario of either set against <paramref name="store"/>, over contexts <paramref name="open"/> starts with the given interceptors.</summary>
    public static async Task RunAsync(string store, string scenario, Func<IInterceptor[], RuntimeDbContext> open, string scope)
    {
        var harness = ProjectionStoreHarness.For(store, open, scope);
        await using (var context = harness.Open())
            await context.Database.EnsureCreatedAsync();
        await harness.PrepareAsync(Candidate);

        await AllScenarios[scenario](harness);
    }

    private static TheoryData<string, string> Cases(params (string[] Stores, IEnumerable<string> Scenarios)[] sets)
    {
        var data = new TheoryData<string, string>();
        foreach (var (stores, scenarios) in sets)
        foreach (var store in stores)
        foreach (var scenario in scenarios)
            data.Add(store, scenario);
        return data;
    }

    private static DbUpdateConcurrencyException LostRace() => new("Another writer moved a revision.");

    /// <summary>Switches the slot to <see cref="Candidate"/> through a context that carries <paramref name="interceptors"/>: what it threw, and how many entries it still tracks.</summary>
    private static async Task<(Exception? Failure, int Tracked)> SwitchAsync(ProjectionStoreHarness harness, params IInterceptor[] interceptors)
    {
        await using var context = harness.Open(interceptors);
        var failure = await Record.ExceptionAsync(() => harness.SwitchAsync(context, Candidate));
        return (failure, context.ChangeTracker.Entries().Count());
    }

    /// <summary>Discards <see cref="Candidate"/> and prepares it again with other content, once, between a read of its state and of its rows.</summary>
    private static InterleaveProjectionRead PrepareAgainBeforeRows(ProjectionStoreHarness harness, bool inTransaction) =>
        new(harness.StateTable, inTransaction, async _ =>
        {
            await harness.DiscardAsync(Candidate);
            await harness.PrepareAgainAsync(Candidate);
        }, times: 1);

    /// <summary>Moves the states inside a switch's own transaction, between its read of a state and of its rows.</summary>
    private static InterleaveProjectionRead MoveStatesBeforeRows(ProjectionStoreHarness harness, int times = int.MaxValue) =>
        new(harness.StateTable, inTransaction: true, harness.MoveStatesAsync, times);

    /// <summary>
    /// Serves <see cref="Candidate"/> beside a prepared <see cref="Other"/>, and switches the slot from one to the other,
    /// through a context of its own, each time a state read reaches the rows.
    /// </summary>
    private static async Task<InterleaveProjectionRead> SwitchBackAndForthBeforeRowsAsync(ProjectionStoreHarness harness, int times = int.MaxValue)
    {
        await harness.PrepareAsync(Other);
        await harness.SwitchAsync(Candidate);
        var serving = Candidate;
        return new(harness.StateTable, inTransaction: false, async _ =>
        {
            serving = serving == Candidate ? Other : Candidate;
            await harness.SwitchAsync(serving);
        }, times);
    }

    private static async Task AssertServesAsync(ProjectionStoreHarness harness, int generation = 1)
    {
        Assert.Equal(WorkflowActivationProjectionState.Active, await harness.FindStateAsync(Candidate));
        Assert.Equal([(generation, true)], await harness.RowsAsync(Candidate));
    }

    private static async Task AssertPreparedAsync(ProjectionStoreHarness harness)
    {
        Assert.Equal(WorkflowActivationProjectionState.Prepared, await harness.FindStateAsync(Candidate));
        Assert.Equal([(1, false)], await harness.RowsAsync(Candidate));
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Saves { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Saves++;
            return ValueTask.FromResult(result);
        }
    }
}

/// <summary>
/// Runs <c>interleave</c> after a projection's state was read and before its rows are, at most <c>times</c> times. A read
/// of <c>stateTable</c> is a state read and any other a rows read; only reads inside a transaction count, or only reads
/// outside one, as <c>inTransaction</c> says: a switch reads inside its own, a state read outside any. The two reads belong
/// to one transaction, so a switch's next attempt starts afresh.
/// </summary>
internal sealed class InterleaveProjectionRead(
    string stateTable,
    bool inTransaction,
    Func<DbCommand, Task> interleave,
    int times = int.MaxValue) : DbCommandInterceptor
{
    private DbTransaction? _transaction;
    private bool _previousWasStateRead;

    public int Interleaved { get; private set; }

    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        if ((command.Transaction is not null) != inTransaction)
            return result;
        if (!ReferenceEquals(command.Transaction, _transaction))
            (_transaction, _previousWasStateRead) = (command.Transaction, false);
        var stateRead = command.CommandText.Contains(stateTable, StringComparison.Ordinal);
        if (_previousWasStateRead && !stateRead && Interleaved < times)
        {
            Interleaved++;
            await interleave(command);
        }
        _previousWasStateRead = stateRead;
        return result;
    }
}

/// <summary>
/// One slot and one EF projection store over one database and persistence scope, as <see cref="ProjectionSwitchContract"/>
/// drives them. Each activation it prepares has one row in that store, whose content carries a generation, so a projection
/// prepared again with other content can be told from the first, and no row in the other store.
/// </summary>
internal abstract class ProjectionStoreHarness(Func<IInterceptor[], RuntimeDbContext> open, string scope)
{
    protected const string DefinitionId = "definition-a";
    private const string SlotName = "default";
    protected static readonly string SlotId = WorkflowActivationSlotIdentity.Create(DefinitionId, SlotName);
    private static readonly DateTimeOffset Now = WorkflowActivationCrashContract.Now;
    protected static readonly DateTimeOffset NextOccurrence = new(2026, 9, 15, 12, 0, 0, TimeSpan.Zero);

    /// <summary>How the switch names a switch of the slot to an activation in its failures.</summary>
    public static string SwitchName(string activationId) => $"Activation '{activationId}' of definition '{DefinitionId}' slot '{SlotName}'";

    public static ProjectionStoreHarness For(string store, Func<IInterceptor[], RuntimeDbContext> open, string scope) => store switch
    {
        ProjectionSwitchContract.TriggerBindings => new TriggerBindingHarness(open, scope),
        ProjectionSwitchContract.RecurringSchedules => new RecurringScheduleHarness(open, scope),
        _ => throw new ArgumentOutOfRangeException(nameof(store), store, null)
    };

    public abstract string StateTable { get; }

    /// <summary>How the store names an activation's projection in its failures.</summary>
    public abstract string Projection(string activationId);

    protected string ScopeKey { get; } = EfRelationalIdentity.Encode(scope);

    public RuntimeDbContext Open(params IInterceptor[] interceptors) => open(interceptors);

    /// <summary>Switches the slot to the activation, in place of the one it names, through <paramref name="context"/>.</summary>
    public async Task SwitchAsync(RuntimeDbContext context, string activationId)
    {
        var stores = Stores(context);
        var slot = await stores.Authority.FindAsync(DefinitionId, SlotName);
        var transition = await stores.Switch.TryActivateAsync(new(DefinitionId, SlotName, activationId, WorkflowActivationSource.Publishing, slot?.Revision ?? 0, Now));
        Assert.True(transition.Succeeded, transition.Diagnostic);
    }

    public ValueTask<WorkflowActivationProjectionState> FindStateAsync(RuntimeDbContext context, string activationId) =>
        FindStateAsync(Stores(context), activationId);

    /// <summary>Stores what a switch needs of an activation: its executable, its source reference and its prepared projections.</summary>
    public Task PrepareAsync(string activationId) => ThroughAsync(async context =>
    {
        var stores = Stores(context);
        var artifactId = $"artifact-of-{activationId}";
        await stores.Executables.SaveAsync(RuntimeEventExecutableTestFixture.Create(
            new(artifactId, DefinitionId, "version-1", "1.0.0", $"sha256:{artifactId}"), "node-a", "projection-switch", Now));
        await stores.References.SaveAsync(new(
            SourceReferenceId: WorkflowActivationReferenceIdentity.Create(activationId),
            ArtifactId: artifactId,
            SourceKind: "workflow-definition-version",
            SourceId: "version-1",
            SourceVersion: "1.0.0",
            DefinitionId: DefinitionId,
            DefinitionVersionId: "version-1",
            ArtifactVersion: "1.0.0",
            CreatedAt: Now,
            PublishedAt: Now,
            Scope: WorkflowExecutableReferenceScope.Published)
        {
            ActivationId = activationId,
            SlotId = SlotId
        });
        await PrepareAsync(stores, activationId, generation: 1);
    });

    /// <summary>Prepares a discarded activation's projections again, with other content. A discard leaves its executable and its source reference.</summary>
    public Task PrepareAgainAsync(string activationId) => ThroughAsync(context => PrepareAsync(Stores(context), activationId, generation: 2));

    public Task SwitchAsync(string activationId) => ThroughAsync(context => SwitchAsync(context, activationId));

    public Task<WorkflowActivationProjectionState> FindStateAsync(string activationId) => ThroughAsync(context => FindStateAsync(context, activationId).AsTask());

    /// <summary>Discards an activation that does not serve, as the call that prepared it does when it gives up.</summary>
    public Task DiscardAsync(string activationId) => ThroughAsync(async context => Assert.True(await Stores(context).Switch.TryDiscardAsync(activationId)));

    /// <summary>The generation and serving flag of each of the activation's rows.</summary>
    public Task<(int Generation, bool IsActive)[]> RowsAsync(string activationId) => ThroughAsync(context => RowsAsync(Stores(context), activationId));

    /// <summary>Deletes the activation's rows and leaves its state as it stands.</summary>
    public Task DeleteRowsAsync(string activationId) => ThroughAsync(context => DeleteRowsAsync(context, EfRelationalIdentity.Encode(activationId)));

    /// <summary>Moves every projection state of the scope on a revision, switching nothing, inside the transaction <paramref name="command"/> runs in.</summary>
    public async Task MoveStatesAsync(DbCommand command)
    {
        await using var context = Open();
        context.Database.SetDbConnection(command.Connection);
        await context.Database.UseTransactionAsync(command.Transaction);
        await MoveRevisionsAsync(context);
    }

    protected abstract Task PrepareAsync(ActivationStores stores, string activationId, int generation);
    protected abstract ValueTask<WorkflowActivationProjectionState> FindStateAsync(ActivationStores stores, string activationId);
    protected abstract Task<(int Generation, bool IsActive)[]> RowsAsync(ActivationStores stores, string activationId);
    protected abstract Task DeleteRowsAsync(RuntimeDbContext context, string encodedActivationId);
    protected abstract Task MoveRevisionsAsync(RuntimeDbContext context);

    private ActivationStores Stores(RuntimeDbContext context) => ActivationStores.EntityFramework(context, scope);

    private async Task ThroughAsync(Func<RuntimeDbContext, Task> run)
    {
        await using var context = Open();
        await run(context);
    }

    private async Task<T> ThroughAsync<T>(Func<RuntimeDbContext, Task<T>> run)
    {
        await using var context = Open();
        return await run(context);
    }

    private sealed class TriggerBindingHarness(Func<IInterceptor[], RuntimeDbContext> open, string scope) : ProjectionStoreHarness(open, scope)
    {
        private const string GenerationKey = "generation";

        public override string StateTable => RuntimeTriggerBindingEfModule.ProjectionStateTableName;

        public override string Projection(string activationId) => $"Trigger-binding activation projection '{activationId}'";

        protected override async Task PrepareAsync(ActivationStores stores, string activationId, int generation)
        {
            await stores.Bindings.PrepareActivationAsync(activationId,
            [
                new(WorkflowTriggerBinding.BuildId(activationId, "artifact-a", "node-a", "hash-a"), "artifact-a", DefinitionId, "1", "artifact-hash",
                    "node-a", "Event", "hash-a", null, new Dictionary<string, string> { [GenerationKey] = generation.ToString(CultureInfo.InvariantCulture) },
                    DateTimeOffset.UnixEpoch, activationId, SlotId)
            ]);
            await stores.Schedules.PrepareActivationAsync(activationId, []);
        }

        protected override ValueTask<WorkflowActivationProjectionState> FindStateAsync(ActivationStores stores, string activationId) =>
            stores.Bindings.FindActivationStateAsync(activationId);

        protected override async Task<(int Generation, bool IsActive)[]> RowsAsync(ActivationStores stores, string activationId) =>
            (await stores.Bindings.ListByActivationAsync(activationId))
            .Select(binding => (int.Parse(binding.Metadata[GenerationKey], CultureInfo.InvariantCulture), binding.IsActive))
            .ToArray();

        protected override Task DeleteRowsAsync(RuntimeDbContext context, string encodedActivationId) =>
            context.WorkflowTriggerBindings.Where(x => x.ScopeKey == ScopeKey && x.ActivationId == encodedActivationId).ExecuteDeleteAsync();

        protected override Task MoveRevisionsAsync(RuntimeDbContext context) =>
            context.WorkflowTriggerBindingProjectionStates.Where(x => x.ScopeKey == ScopeKey).ExecuteUpdateAsync(state => state.SetProperty(x => x.Revision, x => x.Revision + 1));
    }

    private sealed class RecurringScheduleHarness(Func<IInterceptor[], RuntimeDbContext> open, string scope) : ProjectionStoreHarness(open, scope)
    {
        public override string StateTable => RuntimeOperationalStateEfModule.RecurringScheduleProjectionStateTableName;

        public override string Projection(string activationId) => $"Recurring-schedule activation projection '{activationId}'";

        // The generation is the interval in minutes, so a second generation differs in the content its fingerprints cover.
        protected override async Task PrepareAsync(ActivationStores stores, string activationId, int generation)
        {
            await stores.Schedules.PrepareActivationAsync(activationId,
            [
                new(RecurringTriggerSchedule.BuildId(activationId, "artifact-a", "node-a"), "artifact-a", "node-a", "Timer", "hash-a",
                    RecurringScheduleKind.Interval, $"PT{generation}M", NextOccurrence, DateTimeOffset.UnixEpoch, activationId, SlotId)
            ]);
            await stores.Bindings.PrepareActivationAsync(activationId, []);
        }

        protected override ValueTask<WorkflowActivationProjectionState> FindStateAsync(ActivationStores stores, string activationId) =>
            stores.Schedules.FindActivationStateAsync(activationId);

        protected override async Task<(int Generation, bool IsActive)[]> RowsAsync(ActivationStores stores, string activationId) =>
            (await stores.Schedules.ListByActivationAsync(activationId))
            .Select(schedule => (int.Parse(schedule.Expression[2..^1], CultureInfo.InvariantCulture), schedule.IsActive))
            .ToArray();

        protected override Task DeleteRowsAsync(RuntimeDbContext context, string encodedActivationId) =>
            context.RecurringTriggerSchedules.Where(x => x.ScopeKey == ScopeKey && x.ActivationId == encodedActivationId).ExecuteDeleteAsync();

        protected override Task MoveRevisionsAsync(RuntimeDbContext context) =>
            context.RecurringTriggerScheduleProjectionStates.Where(x => x.ScopeKey == ScopeKey).ExecuteUpdateAsync(state => state.SetProperty(x => x.Revision, x => x.Revision + 1));
    }
}
