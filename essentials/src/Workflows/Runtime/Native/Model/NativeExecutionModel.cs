using System.Text.Json;
using System.Text.Json.Nodes;
using Contract = Kernel.Foundation.Contracts;
using Models = Kernel.Model.Contracts;

namespace Kernel.Native;

/// <summary>The Native execution model hosted through the public workflow turn.</summary>
public sealed class NativeExecutionModel(WorkflowRegistry registry, NativeExecutionOptions? options = null) : Models.IExecutionModel, Models.IModelMetadata, Models.IModelTerminalDeletionGuard, Models.ISimpleModelMigration
{
    private readonly NativeExecutionOptions _options = options ?? new();
    // A later registration with the same id must not replace the workflow approved for this job.
    internal NativeExecutionModel BoundTo(Workflow host) => new(new WorkflowRegistry().Add(host), _options);

    public const string ModelKey = "native";
    public string Key => ModelKey;
    public Type StateType => typeof(NativeState);
    private const int WaitRecipeStateVersion = 14;
    private const int InputEvaluationStateVersion = 15;
    private const int CompositeInputEvaluationStateVersion = 16;
    private const int CurrentStateVersion = CompositeInputEvaluationStateVersion;
    public int StateVersion => CurrentStateVersion;
    // Older owners can still read ordinary checkpoints. A queued retry inherits its requirement from the archived source.
    int Models.IExecutionModel.CheckpointVersion(object state) => state switch
    {
        NativeState native when NativeInputEvaluation.CompositePresent(native) => CompositeInputEvaluationStateVersion,
        NativeState native when NativeInputEvaluation.Present(native) => InputEvaluationStateVersion,
        _ => WaitRecipeStateVersion
    };

    /// <param name="workflow">The workflow to run (<see cref="Workflow.Id"/>).</param>
    /// <param name="definition">
    /// Its <see cref="Workflow.Definition"/>, when it is not the workflow itself. A publishing host starts a published version
    /// with <see cref="Start(Workflow, string, JsonObject?, string?)"/>, which passes it; without it, the instance's definition is the
    /// workflow.
    /// </param>
    public static Models.WorkflowStart Start(string workflow, string mode = Modes.Balanced, JsonObject? input = null,
        string? triggerNode = null, JsonNode? trigger = null, string? definition = null, string? correlationId = null) =>
        new(ModelKey, workflow, JsonSerializer.Serialize(new NativeStart(mode, input, triggerNode, trigger) { CorrelationId = correlationId }),
            Ephemeral: mode == Modes.Ephemeral, Definition: definition == workflow ? null : definition);

    /// <summary>A start of a registered workflow, under its definition.</summary>
    public static Models.WorkflowStart Start(Workflow workflow, string mode = Modes.Balanced, JsonObject? input = null, string? correlationId = null) =>
        Start(workflow.Id, mode, input, definition: workflow.Definition, correlationId: correlationId) with { ExecutableSelection = workflow.ExecutableSelection };

    public object CreateState(Models.WorkflowStart start) => NewState(start.Input);

    internal static NativeState NewState(string? input) =>
        new() { Mode = JsonSerializer.Deserialize<NativeStart>(input ?? "{}")!.Mode };

    public object UpgradeState(string state, int fromVersion) =>
        Upgrade(state, fromVersion);

    public string? ValidateMigration(Models.InstanceInfo source, object state, string target)
        => ValidateMigration(source, state, target, out _);

    public string? ValidateMigration(Models.InstanceInfo source, object state, string target, out string? targetExecutableSelection) =>
        PrepareMigration(source, state, target, out targetExecutableSelection, out _);

    public string? PrepareMigration(Models.InstanceInfo source, object state, string target, out string? targetExecutableSelection,
        out object? preparedState)
    {
        targetExecutableSelection = null;
        preparedState = null;
        if (!registry.TryGet(source.Workflow, out var before) || !registry.TryGet(target, out var after) ||
            source.ExecutableSelection is { } expected && !MatchesSelection(before, expected))
            return "DefinitionUnavailable";
        // A migration moves an instance between versions of its definition, and its definition label stays: a published
        // version does not move to another definition's.
        var definition = source.ExecutableSelection is null ? before.Definition : source.Definition ?? before.Definition;
        if (definition != after.Definition && (definition != before.Id || after.Definition != after.Id))
            return "DefinitionChanged";
        var native = (NativeState)state;
        if (StructuredMigration.Validate(before, after, native, _options.HostedComposites, out var migratedStates) is { } finding)
            return finding.ToString();
        if (migratedStates.Count != 0)
        {
            var copy = JsonSerializer.Deserialize<NativeState>(JsonSerializer.SerializeToElement(native))!;
            foreach (var (frame, stateForFrame) in migratedStates) copy.Frames[frame].State = stateForFrame;
            preparedState = copy;
        }
        if (source.ExecutableSelection is not null) targetExecutableSelection = after.ExecutableSelection;
        return null;
    }

    internal static NativeState Upgrade(string state, int fromVersion)
    {
        if (fromVersion < 1 || fromVersion >= CurrentStateVersion)
            throw new NotSupportedException($"native state has no version {fromVersion}");
        var native = System.Text.Json.JsonSerializer.Deserialize<NativeState>(state);
        // A failed initial turn can leave a genuine JSON-null checkpoint; preserve its existing missing-state behavior.
        if (native is null)
            return fromVersion == WaitRecipeStateVersion ? throw new InvalidOperationException("The workflow state is absent.") : null!;
        if (fromVersion < 4 && LexicalScopes.Present(native)) throw new InvalidOperationException("Legacy native state contains unsupported lexical scope data.");
        if (fromVersion < 5 && NativeInterventions.Present(native)) throw new InvalidOperationException("Legacy native state contains unsupported recovery data.");
        if (fromVersion < 6 && NativeRetries.Present(native)) throw new InvalidOperationException("Legacy native state contains unsupported successor data.");
        if (fromVersion < 7 && native.InterventionPolicy != 0) throw new InvalidOperationException("Legacy native state contains unsupported recovery policy data.");
        if (fromVersion < 12 && (native.CheckpointControl || native.Inboxes?.Values.Any(i => i.Receipts.Values.Any(r => r.Status == "Evaluating" || r.EvaluationStarted)) == true))
            throw new InvalidOperationException("Legacy native state contains unsupported evaluation data.");
        if (fromVersion < CompositeInputEvaluationStateVersion && NativeInputEvaluation.CompositePresent(native))
            throw new InvalidOperationException("Legacy native state contains unsupported composite input evaluation data.");
        if (fromVersion < InputEvaluationStateVersion && NativeInputEvaluation.Present(native))
            throw new InvalidOperationException("Legacy native state contains unsupported input evaluation data.");
        if (native.InterventionPolicy < 0 || native.InterventionPolicy > (fromVersion < 8 ? 2 : fromVersion < 9 ? 3 : fromVersion < 11 ? 4 : 5) ||
            fromVersion < 8 && NativeStatefulRecovery.Present(native)) throw new InvalidOperationException("Legacy native state contains unsupported stateful recovery data.");
        return native;
    }

    private sealed record InlineMaterial(NativeExecutionModel Owner, Workflow Workflow);

    /// <summary>Captures the already-authorized exact executable for a trusted owner-local start.</summary>
    /// <remarks>The returned token is process-local and belongs to this model instance. The turn must select the same executable identity.</remarks>
    public object CaptureInlineMaterial(Workflow executable)
    {
        ArgumentNullException.ThrowIfNull(executable);
        if (string.IsNullOrWhiteSpace(executable.ExecutableSelection))
            throw new ArgumentException("Inline material requires an exact executable identity.", nameof(executable));
        return new InlineMaterial(this, executable);
    }

    /// <summary>Checks an opaque local capture against the exact executable and definition in an admitted start.</summary>
    public bool MatchesInlineMaterial(object material, string workflow, string definition, string? selection) =>
        material is InlineMaterial local && ReferenceEquals(this, local.Owner) &&
        selection is not null && MatchesSelection(local.Workflow, selection) &&
        local.Workflow.Id == workflow && local.Workflow.Definition == definition;

    public ValueTask TurnAsync(Models.ITurn turn, CancellationToken cancellationToken)
    {
        if (turn.Ambient is InlineMaterial local)
        {
            var instance = turn.Instance;
            if (!MatchesInlineMaterial(local, instance.Workflow, instance.Definition ?? instance.Workflow, instance.ExecutableSelection))
                throw SelectionUnavailable();
            return RunTurnAsync(Begin(turn), cancellationToken, local.Workflow);
        }
        return turn.Instance.ExecutableSelection is { } selection
            ? SelectedTurnAsync(turn, selection, cancellationToken)
            : Resolves(turn.Instance.Workflow) ? ResolvedTurnAsync(turn, cancellationToken) : RunTurnAsync(Begin(turn), cancellationToken);
    }

    private async ValueTask SelectedTurnAsync(Models.ITurn turn, string selection, CancellationToken cancellationToken)
    {
        var bridge = Begin(turn);
        var executable = await SelectAsync(turn.Instance.Workflow, selection, cancellationToken);
        await RunTurnAsync(bridge, cancellationToken, executable);
    }

    private async ValueTask ResolvedTurnAsync(Models.ITurn turn, CancellationToken cancellationToken)
    {
        var bridge = Begin(turn);
        await ResolveAsync(turn.Instance.Workflow, cancellationToken);
        await RunTurnAsync(bridge, cancellationToken);
    }

    /// <summary>Starts the turn's step clock. Call it before loading the workflow, so that a delay doesn't lose the time that takes.</summary>
    private ContractTurn Begin(Models.ITurn turn) =>
        new(turn, structuralJournal: _options.UseStructuralJournal, stepClock: _options.StepClock);

    private ValueTask RunTurnAsync(ContractTurn bridge, CancellationToken cancellationToken, Workflow? executable = null)
    {
        bridge.RecordClock();
        return new Burst(registry, _options, bridge, cancellationToken, executable: executable).RunAsync();
    }

    /// <summary>Whether <paramref name="workflow"/> is one the registry lacks and the host may load (<see cref="NativeExecutionOptions.ResolveWorkflow"/>).</summary>
    private bool Resolves(string workflow) => _options.ResolveWorkflow is not null && !registry.Contains(workflow);

    private async ValueTask<Workflow?> ResolveAsync(string workflow, CancellationToken cancellationToken, string? selection = null)
    {
        if (_options.ResolveWorkflow is not { } resolve || await resolve(workflow, cancellationToken) is not { } found)
            return null;
        if (!StringComparer.Ordinal.Equals(found.Id, workflow))
            throw new InvalidOperationException($"The host resolved workflow '{workflow}' to '{found.Id}'.");
        if (selection is not null && !MatchesSelection(found, selection)) return null;
        registry.Add(found);
        return found;
    }

    private async ValueTask<Workflow> SelectAsync(string workflow, string selection, CancellationToken cancellationToken) =>
        await TrySelectAsync(workflow, selection, cancellationToken) ?? throw SelectionUnavailable();

    private ValueTask<Workflow?> TrySelectAsync(string workflow, string selection, CancellationToken cancellationToken) =>
        registry.TryGet(workflow, out var cached) && MatchesSelection(cached, selection)
            ? ValueTask.FromResult<Workflow?>(cached)
            : ResolveAsync(workflow, cancellationToken, selection);

    private static bool MatchesSelection(Workflow workflow, string selection) =>
        StringComparer.Ordinal.Equals(workflow.ExecutableSelection, selection);

    private static InvalidOperationException SelectionUnavailable() =>
        new("The exact executable selected for this workflow is unavailable.");

    internal async ValueTask<bool> CanRouteRegisteredWaitAsync(string pinned, string selection, string node, CancellationToken token)
    {
        var executable = await TrySelectAsync(pinned, selection, token);
        return executable is not null && SupportsRegisteredWait(executable, node);
    }

    internal static bool SupportsRegisteredWait(Workflow executable, string node) =>
        executable.Nodes.TryGetValue(node, out var item) &&
        item.Type == typeof(RegisteredLeaf) && item.Hosted is { Waiting: true };

    /// <summary>The background activity of a published workflow that <paramref name="job"/> runs, or null when this host does not have it.</summary>
    internal async ValueTask<Node?> FindPublishedLeafAsync(string pinned, BackgroundArgs job, CancellationToken token)
    {
        if (string.IsNullOrEmpty(job.ExecutableSelection) || !ValidBackgroundArgs(pinned, job)) return null;
        return await TrySelectAsync(pinned, job.ExecutableSelection, token) is { } executable ? FindBackgroundNode(executable, job) : null;
    }

    internal static bool ValidBackgroundArgs(string workflow, BackgroundArgs job) =>
        job.Workflow == workflow && !string.IsNullOrEmpty(job.Node) && job.EffectKey is not null &&
        job.IterationPath is not null && !string.IsNullOrEmpty(job.Frame) && job.Inputs is not null;

    /// <summary>The background activity of a host workflow that <paramref name="job"/> runs, or null when the workflow does not have it.</summary>
    internal static Node? FindHostLeaf(Workflow host, BackgroundArgs job) =>
        host.ExecutableSelection is null && job.ExecutableSelection is null && ValidBackgroundArgs(host.Id, job) ? FindBackgroundNode(host, job) : null;

    private static Node? FindBackgroundNode(Workflow executable, BackgroundArgs job) =>
        executable.Nodes.TryGetValue(job.Node, out var node) && node.Background ? node : null;

    public async ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken)
    {
        if (RegisteredWork.WaitId(job.Key) is { } registered)
        {
            if (_options.RunRegisteredWork is not { } run || job.Arguments is not { } json ||
                JsonSerializer.Deserialize<RegisteredWorkRequest>(json) is not { } request || request.WaitId != registered)
                throw new InvalidOperationException("The job does not own this registered activity work.");
            return await run(job, request, cancellationToken);
        }
        var args = JsonSerializer.Deserialize<BackgroundArgs>(job.Arguments!)!;
        if (args.ExecutableSelection is null && Resolves(args.Workflow))
            await ResolveAsync(args.Workflow, cancellationToken);
        var executable = args.ExecutableSelection is { } selection
            ? await SelectAsync(args.Workflow, selection, cancellationToken)
            : registry.Get(args.Workflow);
        var result = await ExecuteBackground(executable, job.Actor, args, cancellationToken, _options.PrototypeBackgroundServices, job.Tenant,
            _options.RunRegisteredLeaf);
        if (result.Fault is not { IsRetryable: true } || executable.Nodes[args.Node].Hosted is not { } activity) return result;
        // The activity may report the cancellation as its fault. A job that its host gives back has not failed.
        cancellationToken.ThrowIfCancellationRequested();
        return _options.RetryDelay?.Invoke(activity, job.FailedAttempts) is { } delay ? new Contract.RetryableJobFailure(delay, result) : result;
    }

    internal static async ValueTask<object?> ExecuteBackground(WorkflowRegistry registry, Contract.ActorRef actor,
        string? arguments, CancellationToken cancellationToken, object? prototypeServices = null)
    {
        var args = JsonSerializer.Deserialize<BackgroundArgs>(arguments!)!;
        var executable = registry.Get(args.Workflow);
        if (args.ExecutableSelection is { } selection && !MatchesSelection(executable, selection))
            throw SelectionUnavailable();
        return await ExecuteBackground(executable, actor, args, cancellationToken, prototypeServices);
    }

    private static async ValueTask<BackgroundResult> ExecuteBackground(Workflow executable, Contract.ActorRef actor,
        BackgroundArgs args, CancellationToken cancellationToken, object? prototypeServices, string? jobTenant = null,
        Func<NativeHostedCall, CancellationToken, ValueTask<Transition>>? runRegisteredLeaf = null)
    {
        var node = executable.Nodes[args.Node];
        if (node.PreExecutionRefusal is { } refused)
            return new BackgroundResult(TransitionKind.Fault, null, "Faulted", refused);
        var path = args.IterationPath ?? throw new InvalidOperationException("A background job needs an iteration path.");
        var key = args.EffectKey ?? throw new InvalidOperationException("A background job needs an effect key.");
        var startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (args.TimeLimit is not { } limit) return Result(await RunAsync(cancellationToken));

        if (await TimeLimited.RunAsync(RunAsync, TimeSpan.FromMilliseconds(limit), cancellationToken) is { } completed) return Result(await completed);
        return Result(node.BackgroundPlacement?.TimeoutOutcome is { } outcome
            ? new(TransitionKind.Complete, null, outcome)
            : new(TransitionKind.Fault, null, "Faulted", new ActivityFault("job", "timeout")));

        async Task<Transition> RunAsync(CancellationToken token)
        {
            var context = new ActivityContext(actor, args.Frame, node.Id, args.Attempt, token, path, key)
            {
                // The workflow's null reading, as an inline step has it (spec 1263 FR-008); a job has no frame to record a warning on.
                UndefinedAsNull = executable.UndefinedAsNull, DefaultOnNull = executable.DefaultOnNull,
                PrototypeBackgroundServices = prototypeServices, JobTenant = jobTenant, RunRegisteredLeaf = runRegisteredLeaf
            };
            return node.Type == typeof(RegisteredLeaf)
                ? await RegisteredLeaf.ExecuteAsync(node.Hosted!, args.Inputs, context)
                : await ((ILeaf)Hydrator.Create(node, args.Inputs)).ExecuteAsync(context);
        }

        BackgroundResult Result(Transition result) =>
            new(result.Kind, result.Result, result.Outcome, result.Fault, result.Outcomes) { StartedAt = startedAt };
    }

    public Contract.RestorePlan RestoreWaits(Models.InstanceInfo instance, object state)
    {
        var timers = new List<Contract.TimerSpec>();
        var jobs = new List<Contract.JobSpec>();
        var subscriptions = new List<Contract.SubscriptionSpec>();
        var native = (NativeState)state;
        var queuedResumes = native.Agenda.Where(work => work.Resume && !work.Gone).Select(work => work.Wait)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (wait, entry) in native.Waits)
        {
            switch (entry.Kind)
            {
                case "timer" when entry.Key.Length > 0:
                    timers.Add(new(entry.Key, NativeKinds.Timer, JsonSerializer.Serialize(new TimerFired(wait)),
                        entry.Due ?? throw new InvalidOperationException("The timer checkpoint has no original due time.")));
                    break;
                case "job" or RegisteredWork.Kind when !queuedResumes.Contains(wait):
                    jobs.Add(entry.Job ?? throw new InvalidOperationException("The job checkpoint has no invocation recipe."));
                    break;
                case "event":
                    subscriptions.Add(new(entry.Key, wait, Keep: false));
                    if (entry.CorrelationKey is { } correlationKey) subscriptions.Add(new(correlationKey, wait, Keep: false));
                    break;
            }
        }
        if (native.JobQueueWait is { Message: { } message } queue) timers.Add(new(message, NativeKinds.Continue, null, queue.Due));
        return new(timers, jobs, subscriptions);
    }

    public long TerminalGrowth(Models.InstanceInfo instance, object state) => ((NativeState)state).Inboxes?.Values
        .Where(inbox => inbox.Closed is null)
        .Sum(inbox => 7 + 23L * inbox.Receipts.Values.Count(receipt => receipt.Status is "Queued" or "Evaluating" or "Selected")) ?? 0;

    public bool HandlesMetadata(Contract.Message message) => Burst.HandlesMetadata(message.Kind);
    public ValueTask MetadataAsync(Models.ITurn turn, Contract.ActorStatus status, long? endedAt, CancellationToken cancellationToken)
    {
        var bridge = new ContractTurn(turn, endedAt, structuralJournal: _options.UseStructuralJournal, stepClock: _options.StepClock);
        if (_options.UseStructuralJournal) bridge.RecordClock();
        return turn.State is NativeState
            ? new Burst(registry, _options, bridge, cancellationToken, status).MetadataAsync()
            : InvocationLifetime.Missing(bridge);
    }

    public void TerminateMetadata(object state)
    {
        if (state is NativeState native)
        {
            InvocationLifetime.Terminate(native, new ModelReceiptClock(0).Terminal, "cancelled");
            LexicalScopes.Terminate(native);
        }
    }

    bool Models.IModelTerminalDeletionGuard.HasExternalDeletionGuard =>
        _options.ReadAcknowledgedRegisteredWaits is not null;

    async ValueTask<bool> Models.IModelTerminalDeletionGuard.ProtectsTerminalDeletionAsync(Contract.ActorHeader header, object state,
        long now, CancellationToken cancellationToken)
    {
        if (state is null) return false;
        if (state is not NativeState native || InvocationLifetime.Protected(native, now, new ModelReceiptClock(now, header.EndedAt)))
            return true;
        if (native.RegisteredWaitReceipts is { Count: > 0 } receipts)
        {
            if (_options.ReadAcknowledgedRegisteredWaits is not { } read) return true;
            var acknowledged = await read(header.Tenant, header.Ref,
                receipts.ToDictionary(pair => pair.Key, pair => pair.Value.EventId), cancellationToken);
            if (acknowledged.Count != receipts.Count) return true;
        }
        return false;
    }

    public bool ProtectsDeletion(object state, long? endedAt, long now) =>
        state is NativeState native && (native.RegisteredWaitReceipts is { Count: > 0 } ||
            InvocationLifetime.Protected(native, now, new ModelReceiptClock(now, endedAt)));
}
