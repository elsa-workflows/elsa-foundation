using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CShells.Lifecycle;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.HostMigration;
using Elsa.Primitives.Exceptions;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Diagnostics;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Runtime.Persistence;
using Elsa.Workflows.Runtime.Services.Values;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Admission = Elsa.Actors.Core.Admission;

namespace Elsa.Workflows.Engine.Hosting;

internal sealed class EngineShellRuntime(EngineShellStorage storage, EngineServing serving, PortableNativeExpressions expressions, IServiceScopeFactory scopes,
    ILoggerFactory logs, PersistenceScope persistenceScope, BoundScope tenant, EngineRetentionActivation retention, TimeProvider clock,
    BoundScope testTenant, EngineJobs jobs, TimeSpan jobStopGrace, CancellationToken hostStopping, IRuntimeDurableValueStorageDriverRegistry storageDrivers, Func<IJobDispatcher?> findJobDispatcher, Action<string> endProcess,
    EngineEventPublicationRelay? events = null,
    bool preparedStandaloneStarts = false, ValueRecordingLimits? valueRecording = null)
    : IAsyncDisposable
{
    private static readonly TimeSpan MaintenanceStopBudget = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PeerPublicationRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ActivationRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan InlineSettlementBudget = TimeSpan.FromSeconds(5);

    private IEngineOwner? _owner;
    private EngineStoreAccess? _foundation;
    private EngineExecutableProtection? _protection;
    internal EngineExecutableProtection? Protection => _protection;
    private (EngineScheduleReconciliationWorker Worker, ICronCalendar Calendar, EngineScheduleProvider Provider)? _schedules;
    private bool _prepared;
    private IProtectedRootStarts? _publishedStarts;
    private IProtectedRootStarts? _testStarts;
    private IPreparedRootStartHandoff? _standaloneStarts;
    private IAuthoredStandaloneEventOutbox? _authoredStandaloneEvents;
    private sealed record InlineStarts(InlineRootRequests Requests, NativeExecutionModel Model);
    private InlineStarts? _publishedInlineStarts;
    private readonly CancellationTokenSource _maintenanceStop = new();
    private Task? _maintenance;

    /// <summary>Logs how long one phase of the engine's start took. The shell's activation reports the exception of one that failed.</summary>
    internal async Task RunStartupPhaseAsync(string phase, Func<CancellationToken, Task> run, CancellationToken token)
    {
        var logger = logs.CreateLogger<EngineShellRuntime>();
        var began = Stopwatch.GetTimestamp();
        try
        {
            await run(token);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Workflow engine start: {Phase} failed after {DurationMs} ms: {Error}.", phase, ElapsedMs(), exception.GetType().Name);
            throw;
        }
        logger.LogInformation("Workflow engine start: {Phase} ready in {DurationMs} ms.", phase, ElapsedMs());

        long ElapsedMs() => (long)Stopwatch.GetElapsedTime(began).TotalMilliseconds;
    }

    /// <summary>
    /// Prepare phase, beside the other EF modules: decides the engine's connection, then applies or validates its migrations.
    /// </summary>
    internal async Task PrepareStoreAsync(CancellationToken token)
    {
        await storage.ResolveAtomicModeAsync(scopes, persistenceScope, logs.CreateLogger<EngineShellRuntime>(), token);
        await storage.PrepareStoreAsync(token);
    }

    /// <summary>Applies the engine's migrations whatever policy the host starts under, for a run that only migrates.</summary>
    internal Task MigrateStoreAsync(CancellationToken token)
    {
        storage.MigrateOptions = storage.MigrateOptions.WithPolicy(EfMigratePolicy.AutoMigrate);
        return PrepareStoreAsync(token);
    }

    internal async Task PreparePublicationsAsync(CancellationToken token)
    {
        if (_prepared) return;
        await expressions.LoadLanguagesAsync();
        await storage.ResolveAtomicModeAsync(scopes, persistenceScope, logs.CreateLogger<EngineShellRuntime>(), token);

        if (preparedStandaloneStarts)
        {
            await using var runtime = await scopes.CreateAsyncScopeAsync(persistenceScope);
            if (runtime.ServiceProvider.GetRequiredService<IRuntimeIngressDeliveryStore>() is not IRuntimePreparedStartHandoff)
                throw new InvalidOperationException("Prepared standalone starts require the selected Runtime EF handoff.");
            if (storage.ServesStandaloneSources)
                _ = runtime.ServiceProvider.GetRequiredService<IRuntimeAuthoredStandaloneEventIngress>();
        }
        _protection = new EngineExecutableProtection(scopes, persistenceScope, tenant, storage, clock,
            logs.CreateLogger<EngineExecutableProtection>(), testTenant);
        await storage.InstallAsync(_protection.ProtectHeldStartAsync, token);
        _foundation = await storage.OpenAsync(token);
        _schedules = await CreateScheduleWorkerAsync(token);
        await _protection.RequireAsync(token);
        await ServePublicationsAsync(token);
        _prepared = true;
    }

    public async Task StartAsync(CancellationToken token)
    {
        await PreparePublicationsAsync(token);
        var protection = _protection!;
        var schedules = _schedules;
        if (events is not null) await events.RestoreAsync(token);

        var queue = new EngineJobQueue(logs.CreateLogger<EngineJobQueue>());
        var model = new NativeExecutionModel(serving.Registry, new NativeExecutionOptions
        {
            RunRegisteredLeaf = RunRegisteredLeafAsync,
            RunRegisteredWork = RunRegisteredWorkAsync,
            // One rule with the activities: milliseconds or a time span, at most a day.
            ReadBackgroundTimeout = value => BoundedTimeout.TryParse(value, BoundedTimeout.OneDay, out var timeout) ? timeout : null,
            RetryDelay = jobs.DelayAfterFault,
            RefuseLostJob = jobs.RefuseLostJob,
            DetachedRegisteredWork = true,
            JobPool = jobs.Settings.PoolOf,
            JobQueueIsFull = queue.IsFull,
            HostedComposites = new InstalledComposites(scopes),
            ReadAcknowledgedRegisteredWaits = ReadAcknowledgedRegisteredWaitsAsync,
            ValueRecording = valueRecording,
            Expressions = expressions,
            ValueStorage = new HostValueStorage(storageDrivers),
            RepeatableRegisteredInputs = true, // Portable bindings admit the read-only, effect-free function contract.
            ValidateGraphOutput = ValidateGraphOutput,
            SelfSends = serving.Capabilities.SelfSends,
            UseStructuralJournal = Foundation.Reads is IActorSequencedJournalReads,
            StepClock = clock,
            ServedWorkflow = serving.ServedWorkflow,
            PrepareChildStart = PrepareChildStartAsync,
            ActivateChild = ActivateChildAsync,
            ResolveWorkflow = ResolveWorkflowAsync
        });
        bool storesRuntimeData;
        await using (var runtime = await scopes.CreateAsyncScopeAsync(persistenceScope))
            storesRuntimeData = runtime.ServiceProvider.GetService<IUnusedRuntimeData>() is not null;
        InlineRootRequests inline = new(tenant, WorkflowActor.ActorType, MatchesInlineMaterial, protection.ProtectHeldStartAsync,
            testTenant)
        {
            AtomicPrimaryProtection = storage.AtomicFirstTurn ? protection.ProtectInlineCommitAsync : null,
            CommitOwners = storage.AtomicFirstTurnOwners,
            GroupCommit = storage.AtomicGroupCommit,
            GroupCommitInFlight = storage.AtomicGroupCommitInFlight,
            // One receipt per operation on both routes, so the first turn keeps it as long as durable admission does.
            DeduplicationWindow = storage.AtomicFirstTurn ? storage.PublishedStartDeduplicationWindow : TimeSpan.FromHours(1),
            OnUnsavedFault = ReportUnsavedFault
        };

        bool MatchesInlineMaterial(StartSpec spec, object material) =>
            WorkflowActor.DescribeStart(spec.Type, spec.TypeData) is { } selected &&
            model.MatchesInlineMaterial(material, selected.Workflow, selected.Definition, selected.ExecutableSelection);
        var actor = new WorkflowActor([model, new DetachedRegisteredWork(RunDetachedRegisteredWorkAsync, jobs.Settings.PoolOf)]);
        var auxiliary = schedules is null ? null : new ScheduleActor(schedules.Value.Calendar, schedules.Value.Worker.CreateAcceptor());
        var handlers = new EngineJobHandlers(jobs, persistenceScope, tenant, model, actor, auxiliary);
        var jobDispatcher = findJobDispatcher();
        _owner = storage.CreateOwner(new(actor, auxiliary, protection.ProtectAsync, inline, endProcess, logs,
            new(handlers, [tenant, testTenant], jobs.Settings.Pools, jobs.Settings.OtherPools, jobs.Settings.PerHost, jobs.Settings.PerWorkflow, queue.Changed, jobStopGrace,
                jobDispatcher is null ? null : (offer, stopping) => jobDispatcher.DispatchAsync(new(offer.Reference, offer.Name, offer.Pool), stopping),
                hostStopping, jobs.Settings.ByWorkloadClass)));
        await _owner.StartAsync(token);
        Volatile.Write(ref _publishedStarts, storage.AtomicAdmission
            ? storage.BindAtomicPublishedStarts(tenant, protection) : storage.BindPublishedStarts(tenant));
        Volatile.Write(ref _testStarts, storage.BindPublishedStarts(testTenant));
        if (preparedStandaloneStarts) Volatile.Write(ref _standaloneStarts, storage.BindPreparedStartQualification(tenant));
        Volatile.Write(ref _publishedInlineStarts, new(inline, model));
        var worker = new EngineRetentionWorker(Foundation.RetentionPolicies, actor, tenant,
            token => retention.InitializeAsync(Foundation.RetentionPolicies, token),
            token => retention.RefreshAsync(Foundation.RetentionPolicies, token),
            retention.Unavailable, clock, logs.CreateLogger<EngineRetentionWorker>());
        var maintenanceToken = _maintenanceStop.Token;
        List<Task> maintenance = [Task.Run(() => worker.RunAsync(maintenanceToken))];
        if (Foundation.Reads is IActorCommittedRetirementReads retirements)
            maintenance.Add(Task.Run(() => new RegisteredWaitAcknowledgmentCleanup(scopes, persistenceScope, tenant, retirements,
                logs.CreateLogger<RegisteredWaitAcknowledgmentCleanup>()).RunAsync(maintenanceToken)));
        if (storesRuntimeData)
            maintenance.Add(Task.Run(() => new UnusedRuntimeDataCleanup(scopes, persistenceScope, clock,
                logs.CreateLogger<UnusedRuntimeDataCleanup>()).RunAsync(maintenanceToken)));
        if (Foundation.Reads is IActorRecordedValues recordedValues)
            maintenance.Add(Task.Run(() => ExpireRecordedValuesAsync(recordedValues, maintenanceToken)));
        if (storage.CanSharePublicationState)
            maintenance.Add(Task.Run(() => RefreshPeerPublicationsAsync(maintenanceToken)));
        if (schedules is { } managed) maintenance.Add(Task.Run(() => managed.Worker.RunAsync(maintenanceToken)));
        maintenance.Add(Task.Run(() => protection.RunAsync(maintenanceToken)));
        var expired = new EngineDirectTestRunRetirement(testTenant, Foundation.Reads, storage.OpenOperatorsAsync, clock,
            logs.CreateLogger<EngineDirectTestRunRetirement>());
        maintenance.Add(Task.Run(() => expired.RunAsync(maintenanceToken)));
        if (events is not null) maintenance.Add(Task.Run(() => events.RunAsync(protection, maintenanceToken)));
        if (storage.ServesStandaloneSources)
        {
            var outbox = storage.BindAuthoredStandaloneEvents(tenant);
            var relay = new EngineStandaloneEventRelay(outbox, scopes, new(persistenceScope, tenant.Tenant), clock,
                logs.CreateLogger<EngineStandaloneEventRelay>());
            Volatile.Write(ref _authoredStandaloneEvents, outbox);
            maintenance.Add(Task.Run(() => relay.RunAsync(maintenanceToken)));
        }
        _maintenance = Task.WhenAll(maintenance);
    }

    internal Task RunJobAsync(string reference, CancellationToken token) =>
        (_owner ?? throw new InvalidOperationException("This host has not started yet.")).RunJobAsync(reference, token);

    public async Task StopAsync(CancellationToken token)
    {
        var inline = CloseAdmissions();
        using var maintenanceDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        maintenanceDeadline.CancelAfter(MaintenanceStopBudget);
        try { await StopMaintenanceAsync(maintenanceDeadline.Token); }
        finally
        {
            if (_owner is not null) await _owner.StopAsync(token);
            if (inline is not null) await inline.DrainSettlementsAsync(token);
        }
    }

    internal IPreparedRootStartHandoff StandaloneStarts() => Volatile.Read(ref _standaloneStarts) ??
        throw new InvalidOperationException("The Foundation owner is not accepting prepared standalone starts.");

    internal bool SupportsAuthoredStandaloneEvents(PersistenceScope scope) =>
        scope == persistenceScope && Volatile.Read(ref _authoredStandaloneEvents) is not null;

    private InlineRootRequests? CloseAdmissions()
    {
        Volatile.Write(ref _publishedStarts, null);
        Volatile.Write(ref _testStarts, null);
        Volatile.Write(ref _standaloneStarts, null);
        Volatile.Write(ref _authoredStandaloneEvents, null);
        // Keep the closed edge so disposal can rejoin its settlements after an interrupted stop.
        var inline = Volatile.Read(ref _publishedInlineStarts)?.Requests;
        inline?.Close();
        return inline;
    }

    private async Task<bool> StopMaintenanceAsync(CancellationToken token)
    {
        if (_maintenance is null) return true;
        try
        {
            await _maintenanceStop.CancelAsync().WaitAsync(token);
            await _maintenance.WaitAsync(token);
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            logs.CreateLogger<EngineShellRuntime>().LogWarning("Engine maintenance did not stop within the shell's shutdown deadline.");
            return false;
        }
    }

    public ValueTask<IIngress> IngressAsync(CancellationToken token) => ValueTask.FromResult(Foundation.Ingress);

    // The instances the local owners keep in memory, for the host tests. Only the owners of first-turn starts are counted.
    internal int ResidentActors => Volatile.Read(ref _publishedInlineStarts)?.Requests.ResidentActors ?? 0;

    // The local owners' group commit of first turns (#6350), for the host tests: merged writes, the steps they took, and steps committed alone.
    internal (long Groups, long GroupedSteps, long AloneSteps) GroupCommitCounts =>
        Volatile.Read(ref _publishedInlineStarts)?.Requests.GroupCommitCounts ?? default;

    internal (long[] StartsPerCommit, long[] StepsPerGroup) GroupCommitSizes =>
        Volatile.Read(ref _publishedInlineStarts)?.Requests.GroupCommitSizes ?? (new long[8], new long[9]);

    internal int OwnersHoldingPartitions => Volatile.Read(ref _publishedInlineStarts)?.Requests.OwnersHoldingPartitions ?? 0;

    internal int GroupCommitWaiting => Volatile.Read(ref _publishedInlineStarts)?.Requests.GroupCommitWaiting ?? 0;

    public ValueTask<Admission> StartPublishedAsync(string operationId, StartSpec start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Volatile.Read(ref _publishedStarts) is { } starts
            ? starts.StartAsync(operationId, start, token)
            : ValueTask.FromResult(new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.NodeBusy, RetryAfter: TimeSpan.FromSeconds(1)));
    }

    public ValueTask<Admission> StartDirectTestAsync(string operationId, StartSpec start, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Volatile.Read(ref _testStarts) is { } starts
            ? starts.StartAsync(operationId, start, token)
            : ValueTask.FromResult(new Admission(AdmissionOutcome.Refused, Reason: RefusalReason.NodeBusy, RetryAfter: TimeSpan.FromSeconds(1)));
    }

    public async ValueTask<Reply> StartHeldTestAsync(string operationId, StartSpec start, WorkflowTestRunReplyBudget budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _testStarts) is null)
            return new(null, null, Error: "lost") { RefusalReason = RefusalReason.NodeBusy, RetryAfter = TimeSpan.FromSeconds(1) };
        var now = await storage.ReadClockAsync(token);
        var remaining = budget.Remaining;
        if (remaining <= TimeSpan.Zero) return new(null, null, Error: "timeout");
        var deadline = checked(now + (long)Math.Ceiling(remaining.TotalMilliseconds));
        return await Foundation.Ingress.RequestAsync(testTenant, new Target.Start(start), operationId, Kinds.Start, null,
            null, new(null, deadline), token);
    }

    public Task<RootStartProof> ConfirmPreparedTestAsync(ActorRef actor, string issuance, CancellationToken token) =>
        storage.ConfirmPreparedStartAsync(testTenant, actor, issuance, token);

    internal async ValueTask<InlineStartOutcome> StartInlineTestAsync(WorkflowTestScope test, StartSpec start, Workflow executable,
        CancellationToken token)
    {
        if (Volatile.Read(ref _publishedInlineStarts) is { } inline)
            return await inline.Requests.StartAdditionalAsync(test.ScopeId, start, inline.Model.CaptureInlineMaterial(executable),
                outcome => SettleInlineTestOutcomeAsync(test, outcome), token);
        var unavailable = await SettleInlineTestOutcomeAsync(test, new(InlineStartDisposition.Unavailable));
        token.ThrowIfCancellationRequested();
        return unavailable;
    }

    internal async ValueTask<InlineHeldStartOutcome> StartInlineHeldTestAsync(WorkflowTestScope test, Guid attempt, StartSpec start,
        Workflow executable, WorkflowTestRunReplyBudget budget, CancellationToken token)
    {
        if (Volatile.Read(ref _publishedInlineStarts) is not { } inline)
            return new(await SettleUnqueuedAsync(new(InlineStartDisposition.Unavailable)), null);

        long now;
        try { now = await storage.ReadClockAsync(token); }
        catch
        {
            await SettleUnqueuedAsync(new(InlineStartDisposition.Unavailable));
            throw;
        }
        var remaining = budget.Remaining;
        if (remaining <= TimeSpan.Zero)
            return new(await SettleUnqueuedAsync(new(InlineStartDisposition.Unavailable)),
                new(null, null, Error: "timeout"));
        var deadline = checked(now + (long)Math.Ceiling(remaining.TotalMilliseconds));
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(token);
        observation.CancelAfter(remaining);
        try
        {
            return await inline.Requests.StartAdditionalHeldAsync(test.ScopeId, start, inline.Model.CaptureInlineMaterial(executable), deadline,
                outcome => SettleInlineTestOutcomeAsync(test, outcome, attempt), SettleUnqueuedAsync, observation.Token);
        }
        catch (OperationCanceledException) when (observation.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return new(new(InlineStartDisposition.Unknown), new(null, null, Error: "timeout"));
        }

        async ValueTask<InlineStartOutcome> SettleUnqueuedAsync(InlineStartOutcome outcome)
        {
            if (outcome.Disposition != InlineStartDisposition.Unavailable)
                return await SettleInlineTestOutcomeAsync(test, outcome, attempt);
            return await SettleInlineTestAsync(test, null, attempt) ? outcome : new(InlineStartDisposition.Unknown);
        }
    }

    private async ValueTask<InlineStartOutcome> SettleInlineTestOutcomeAsync(WorkflowTestScope test, InlineStartOutcome outcome, Guid? attempt = null)
    {
        var settlement = outcome switch
        {
            { Disposition: InlineStartDisposition.Volatile } => throw new InvalidOperationException("An inline Test Run must leave a record."),
            { Disposition: InlineStartDisposition.Refused } => WorkflowTestRunInlineState.Refused,
            { Disposition: InlineStartDisposition.Unavailable, RefusalReason: RefusalReason.RateLimited } => WorkflowTestRunInlineState.RateLimited,
            { Disposition: InlineStartDisposition.Unavailable } => WorkflowTestRunInlineState.Unavailable,
            _ => (WorkflowTestRunInlineState?)null
        };
        if (settlement is { } definite && !await SettleInlineTestAsync(test, definite, attempt))
            return new(InlineStartDisposition.Unknown);
        return outcome;
    }

    internal async ValueTask<bool> SettleInlineTestAsync(WorkflowTestScope test, WorkflowTestRunInlineState? outcome, Guid? attempt = null)
    {
        // The exact Test Run scope is durable and can outlive the original request's service scope.
        using var budget = new CancellationTokenSource(InlineSettlementBudget, clock);
        try
        {
            await using var runtime = await scopes.CreateAsyncScopeAsync(persistenceScope);
            var admissions = runtime.ServiceProvider.GetRequiredService<IWorkflowTestScopeAdmissionStore>();
            return attempt is { } held
                ? await admissions.SettleHeldInlineStartAsync(test, held, outcome, budget.Token)
                : await admissions.SettleInlineStartAsync(test, outcome!.Value, budget.Token);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested) { return false; }
        catch (Exception error)
        {
            logs.CreateLogger<EngineShellRuntime>().LogError(error, "Failed to settle inline Test Run {TestRunId}.", test.ScopeId);
            return false;
        }
    }

    internal ValueTask<InlineStartOutcome> StartInlinePublishedAsync(string operationId, StartSpec start, Workflow executable,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Volatile.Read(ref _publishedInlineStarts) is { } inline
            ? inline.Requests.StartAsync(operationId, start, inline.Model.CaptureInlineMaterial(executable), token)
            : ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Unavailable));
    }

    /// <summary>As <see cref="StartInlinePublishedAsync"/>, and holds the caller until the run's first response or its end.</summary>
    internal ValueTask<InlineHeldStartOutcome> StartInlineHeldPublishedAsync(string operationId, StartSpec start, Workflow executable,
        DateTimeOffset deadline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Volatile.Read(ref _publishedInlineStarts) is { } inline
            ? inline.Requests.StartHeldAsync(operationId, start, inline.Model.CaptureInlineMaterial(executable), deadline.ToUnixTimeMilliseconds(), token)
            : ValueTask.FromResult(new InlineHeldStartOutcome(new(InlineStartDisposition.Unavailable), null));
    }

    private void ReportUnsavedFault(StartSpec start) => logs.CreateLogger<EngineShellRuntime>().LogError(
        "An Ephemeral run of workflow {Workflow} faulted, and the first attempt to save its record failed. The run is listed only if a later attempt succeeds.",
        EngineExecutableSelection.Read(start.Type, start.TypeData)?.Workflow);

    /// <summary>Whether the stored publication slot still names what this node serves. A start that writes nothing has no commit to check it.</summary>
    internal async ValueTask<bool> IsCurrentAsync(EngineServedSlot served, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        return served.IsNamedBy(await scope.ServiceProvider.GetRequiredService<IWorkflowActivationAuthority>()
            .FindAsync(served.DefinitionId, served.SlotName, token));
    }

    /// <summary>Whether a start and its first turn can be stored in one commit.</summary>
    internal bool CommitsFirstTurns => storage.AtomicFirstTurn;

    // The first turn of a durable published start, run on a local owner and committed with its executable pin.
    internal ValueTask<InlineStartOutcome> StartDurableInlinePublishedAsync(string operationId, StartSpec start, Workflow executable,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Volatile.Read(ref _publishedInlineStarts) is { } inline
            ? inline.Requests.StartCommittedAsync(operationId, start, inline.Model.CaptureInlineMaterial(executable), token)
            : ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Unavailable));
    }

    /// <summary>As <see cref="StartDurableInlinePublishedAsync"/>, for a message that otherwise starts the run through the ingress.</summary>
    internal ValueTask<InlineStartOutcome> StartDurableInlineMessageAsync(string messageId, StartSpec start, Workflow executable, CancellationToken token) =>
        Volatile.Read(ref _publishedInlineStarts) is { } inline
            ? inline.Requests.StartCommittedMessageAsync(messageId, start, inline.Model.CaptureInlineMaterial(executable), token)
            : ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Unavailable));

    /// <summary>As <see cref="StartDurableInlineMessageAsync"/>, and holds the caller until the run's first response or its end.</summary>
    internal ValueTask<InlineHeldStartOutcome> StartDurableInlineHeldPublishedAsync(string messageId, StartSpec start, Workflow executable,
        DateTimeOffset deadline, CancellationToken token) =>
        Volatile.Read(ref _publishedInlineStarts) is { } inline
            ? inline.Requests.StartCommittedHeldAsync(messageId, start, inline.Model.CaptureInlineMaterial(executable), deadline.ToUnixTimeMilliseconds(), token)
            : ValueTask.FromResult(new InlineHeldStartOutcome(new(InlineStartDisposition.Unavailable), null));

    public ValueTask<IActorReads> ReadAsync(CancellationToken token) => ValueTask.FromResult(Foundation.Reads);

    private async Task ExpireRecordedValuesAsync(IActorRecordedValues store, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        var logger = logs.CreateLogger<EngineShellRuntime>();
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    while (await store.ExpireRecordedValuesAsync(tenant, token) > 0)
                        await Task.Delay(TimeSpan.FromMilliseconds(50), clock, token);
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning("Expired recorded values could not all be removed ({ErrorType}).", error.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public ValueTask<EngineRetentionStatus> ReadRetentionStatusAsync(CancellationToken token) =>
        retention.ReadStatusAsync(Foundation.RetentionPolicies, token);

    private EngineStoreAccess Foundation => _foundation ??
        throw new InvalidOperationException("The engine shell has not opened its workflow engine.");

    internal ValueTask<ScheduleControlResult> ApplyRecurringEventControlAsync(string key, long revision, ScheduleControlKind kind,
        string? header, CancellationToken token) => _schedules?.Provider.ApplyRecurringEventAsync is { } apply
        ? apply(key, revision, kind, header, token)
        : ValueTask.FromException<ScheduleControlResult>(new NotSupportedException("This host does not support durable recurring events."));

    private async ValueTask<(EngineScheduleReconciliationWorker Worker, ICronCalendar Calendar, EngineScheduleProvider Provider)?>
        CreateScheduleWorkerAsync(CancellationToken token)
    {
        if (!serving.Capabilities.Schedules) return null;
        await using var runtime = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var services = runtime.ServiceProvider;
        _ = services.GetRequiredService<IRuntimeScheduleControlScanStore>();
        _ = services.GetRequiredService<IRuntimeScheduleOccurrenceStore>();
        _ = services.GetRequiredService<IRuntimeScheduleOccurrenceDeliveryStore>();
        _ = services.GetRequiredService<IRuntimeScheduleOccurrenceRetirementStore>();
        var scope = RuntimeScheduleControl.CanonicalScope(new(persistenceScope, tenant.Tenant));
        var provider = await storage.OpenSchedulesAsync(tenant, token);
        var calendar = new CronosCalendar();
        return (new(scopes, scope, tenant, serving.Capabilities, serving.SchedulesOf, provider, storage.ReadClockAsync,
            clock, logs.CreateLogger<EngineScheduleReconciliationWorker>()), calendar, provider);
    }

    private async Task ServePublicationsAsync(CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        if (scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>() is not EngineActivationCoordinator coordinator)
            throw new InvalidOperationException("The engine shell requires the engine publication coordinator.");
        var results = await coordinator.ServeActiveSlotsAsync(token);
        var failures = results.Where(result => !result.Succeeded).ToArray();
        var logger = logs.CreateLogger<EngineShellRuntime>();
        foreach (var result in failures)
            logger.LogError("Definition {DefinitionId} slot {SlotName} did not resume serving on the engine: {Diagnostic}",
                result.Slot.WorkflowDefinitionId, result.Slot.SlotName, result.Diagnostic);
        if (failures.Any(result => result.FailedStep != WorkflowActivationStep.ActivityRegistration))
            throw new InvalidOperationException("The engine shell could not serve all active publications. See the host log for the affected slots.");
    }

    private async Task RefreshPeerPublicationsAsync(CancellationToken token)
    {
        var logger = logs.CreateLogger<EngineShellRuntime>();
        using var timer = new PeriodicTimer(PeerPublicationRefreshInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
                    if (scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>() is not EngineActivationCoordinator
                        { CanRefreshPeerPublications: true } coordinator)
                        return;
                    await coordinator.RefreshPeerPublicationsAsync(token);
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException || DatabaseFailures.IsTemporary(error))
                {
                    logger.LogWarning(error, "Engine publication refresh failed for tenant {Tenant}. The next pass will retry.", tenant.Tenant);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError(error, "Engine publication refresh stopped for tenant {Tenant}. Restart the shell after correcting the fault.", tenant.Tenant);
        }
    }

    private async ValueTask<Workflow?> ResolveWorkflowAsync(string artifactId, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var executable = await scope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().FindAsync(artifactId, token);
        // A stored actor already passed admission. The runtime only rebuilds its execution model here. Published
        // routes still use their strict mapping and separate serving authority.
        var reconstruction = EngineHostCapabilities.All with { HasStorageDriver = serving.Capabilities.HasStorageDriver };
        return executable is null ? null : NativeExecutableMapper.MapForRun(executable, reconstruction, definition: null,
            scope.ServiceProvider.GetService<Elsa.Activities.IActivityRegistry>());
    }

    private bool ValidateGraphOutput(GraphOutputAssignment output, JsonNode value)
    {
        using var scope = scopes.CreateScope();
        return IsValidGraphOutput(scope.ServiceProvider.GetRequiredService<IWorkflowExecutableInputValidator>(), output, value);
    }

    internal static bool IsValidGraphOutput(IWorkflowExecutableInputValidator validator, GraphOutputAssignment output, JsonNode value)
    {
        if (!Enum.TryParse<CollectionKind>(output.CollectionKind, out var collectionKind) || !Enum.IsDefined(collectionKind))
            return false;
        // Elsa.Any and Object are older names that read as Any (spec 1228 FR-018).
        var isAny = TypeAliasConvention.ReadAlias(output.TypeAlias) == TypeAliasConvention.AnyAlias;
        if (isAny && collectionKind == CollectionKind.Single)
            return true;

        const string name = "value";
        var type = new TypeReference(isAny ? TypeAliasConvention.AnyAlias : output.TypeAlias, collectionKind);
        var contract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion,
            [new WorkflowDeclaredInput(name, type, isRequired: true)]);
        return validator.Validate(contract, [KeyValuePair.Create(name, JsonSerializer.SerializeToElement(value))]).IsValid;
    }

    private async ValueTask<(JsonObject? Inputs, string? Mode, ActivityFault? Refusal)> PrepareChildStartAsync(
        ChildSelection selection, JsonObject? supplied, bool testRun, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var services = scope.ServiceProvider;
        var executable = await services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(selection.ArtifactId, token);
        if (executable is null || executable.Identity != NativeExecutableMapper.ReadMaterialSelection(selection.ExecutableSelection, selection.ArtifactId) ||
            executable.InputContract is not { Version: WorkflowExecutableInputContract.CurrentVersion } contract)
            return (null, null, new(WorkflowTargetFault.Code, WorkflowTargetFault.RepublishNeeded(selection.Definition)));

        var inputs = supplied?.Select(input => KeyValuePair.Create(input.Key, JsonSerializer.SerializeToElement(input.Value))) ?? [];
        var result = services.GetRequiredService<IWorkflowExecutableInputValidator>().Validate(contract, inputs);
        if (!result.IsValid)
            return (null, null, new(testRun ? "dispatch.test.invalid-input" : "dispatch.input.invalid",
                string.Join(" ", result.Findings.Select(finding => finding.Message))));

        var mode = services.GetRequiredService<IRuntimePersistenceModeResolver>().Resolve(executable);
        if (!testRun && mode is not (PersistenceMode.Balanced or PersistenceMode.Durable))
            return (null, null, new("dispatch.persistence-mode-unsupported", $"The selected child '{selection.Definition}' cannot start with persistence mode '{mode}' through a durable child start."));
        var normalized = new JsonObject();
        foreach (var input in result.NormalizedInputs)
            normalized.Add(input.Key, JsonNode.Parse(input.Value.GetRawText()));
        // Attached Test Runs keep the trigger's existing mode for selections outside the persisted child modes.
        return (normalized, mode is PersistenceMode.Balanced or PersistenceMode.Durable ? mode.ToString() : null, null);
    }

    private async ValueTask<ActivityFault?> ActivateChildAsync(Workflow workflow, string? correlationId, ActorRef run, CancellationToken token)
    {
        string? key;
        await using (var scope = await scopes.CreateAsyncScopeAsync(persistenceScope))
        {
            try { key = scope.ServiceProvider.GetRequiredService<WorkflowActivationStrategies>().GetExclusiveKey(workflow, correlationId); }
            catch (WorkflowExecutableStartRejectedException refused) { return new("activation.correlation-id-required", refused.Message); }
            // A run that is set aside before its first step cannot be resumed, so its parent would wait for ever.
            catch (Exception error) { return new("activation.strategy-failed", error.Message); }
        }
        if (key is null) return null;
        while (true)
        {
            try
            {
                return await storage.ClaimExclusiveKeyAsync(tenant, run, key, token) is { } active
                    ? new("activation.already-running", $"The workflow did not run, because run '{active.Id}' is active and has the same activation strategy.")
                    : null;
            }
            // An error would set the run aside, and after a lost answer it would hold its key until someone cancels it.
            catch (Exception error) when (DatabaseFailures.IsTemporary(error))
            {
                logs.CreateLogger<EngineShellRuntime>().LogWarning(error, "The activation strategy of run {Run} will be checked again.", run.Id);
                await Task.Delay(ActivationRetryDelay, clock, token);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        var inline = CloseAdmissions();
        using var stop = new CancellationTokenSource(MaintenanceStopBudget);
        try
        {
            if (await StopMaintenanceAsync(stop.Token)) _maintenanceStop.Dispose();
        }
        finally
        {
            try
            {
                if (_owner is not null) await _owner.DisposeAsync();
            }
            finally
            {
                if (inline is not null) await DrainInlineSettlementsAsync(inline);
            }
        }
    }

    private async Task DrainInlineSettlementsAsync(InlineRootRequests inline)
    {
        using var drain = new CancellationTokenSource(InlineSettlementBudget, clock);
        try { await inline.DrainSettlementsAsync(drain.Token); }
        catch (OperationCanceledException) when (drain.IsCancellationRequested)
        {
            logs.CreateLogger<EngineShellRuntime>().LogWarning("Inline Test Run settlements did not finish within the shell's disposal deadline.");
        }
    }

    // An installed activity gets its services from a scope of the shell's partition, one per activation. Its
    // connections and its credentials' secrets are the shell tenant's, so they are applied only to a run the foundation admitted under that tenant or
    // under the shell's own Test Run namespace (#6396, spec 1261).
    private async ValueTask<Transition> RunRegisteredLeafAsync(NativeHostedCall call, CancellationToken cancellationToken)
    {
        // The invoker disposes the scope before releasing the mask, so a disposal failure is masked too.
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var admitted = ConnectionTenantFor(call.Tenant);
        return await scope.ServiceProvider.GetRequiredService<RegisteredLeafInvocation>().RunInScopeAsync(scope, call, cancellationToken,
            appliesConnections: admitted is not null, secretTenant: admitted);
    }

    private ValueTask<object?> RunRegisteredWorkAsync(IJob job, RegisteredWorkRequest request, CancellationToken cancellationToken) =>
        RunRegisteredWorkAsync(job, job.Actor.Id, request.PublicWaitId ?? request.WaitId, request, cancellationToken);

    private ValueTask<object?> RunDetachedRegisteredWorkAsync(IJob job, DetachedRegisteredWorkRequest request,
        CancellationToken cancellationToken) => RunRegisteredWorkAsync(job, request.RunId, null, request.Work, cancellationToken);

    internal async ValueTask<IReadOnlySet<string>> ReadAcknowledgedRegisteredWaitsAsync(string actorTenant, ActorRef actor,
        IReadOnlyDictionary<string, string> receipts, CancellationToken token)
    {
        if (!StringComparer.Ordinal.Equals(actorTenant, tenant.Tenant)) return new HashSet<string>(StringComparer.Ordinal);
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var store = scope.ServiceProvider.GetService<IRegisteredWaitAcknowledgments>();
        return store is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : await store.FindAcknowledgedAsync(actorTenant, actor.Id, receipts, token);
    }

    internal async ValueTask AcknowledgeRegisteredWaitAsync(string runId, string waitId, string eventId, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var store = scope.ServiceProvider.GetService<IRegisteredWaitAcknowledgments>() ??
            throw new NotSupportedException("The selected Runtime store does not support durable workflow wait acknowledgement.");
        await store.AcknowledgeAsync(tenant.Tenant, runId, waitId, eventId, token);
    }

    private async ValueTask<object?> RunRegisteredWorkAsync(IJob job, string runId, string? waitId, RegisteredWorkRequest request,
        CancellationToken cancellationToken)
    {
        if (ConnectionTenantFor(job.Tenant) is null)
            throw new InvalidOperationException("The background job belongs to another shell.");
        var registration = jobs.Find(request.Name) ?? throw new InvalidOperationException($"No module of this host registers the background job '{request.Name}'.");
        jobs.RefuseLostJob(registration.Name, runId, job.LostAttempts);
        if (await TimeLimited.RunAsync(RunAttemptAsync, request.TimeLimit, cancellationToken) is { } attempt) return await attempt;
        // A job that its host gives back has not failed, however long its code goes on.
        cancellationToken.ThrowIfCancellationRequested();
        var timeout = new TimeoutException(RegisteredWork.TimeoutError);
        jobs.ReportFailure(registration.Name, runId, timeout);
        throw timeout;

        async Task<object?> RunAttemptAsync(CancellationToken token)
        {
            await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
            var arguments = request.Arguments is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(request.Arguments);
            Func<JsonElement?>? readResult = null;
            try
            {
                readResult = await registration.RunAsync(scope.ServiceProvider, arguments,
                    new(runId, request.Node, waitId, request.EffectKey, job.AttemptNumber) { LostAttempts = job.LostAttempts }, token);
                return waitId is null ? null : readResult();
            }
            // The cancellation may have caused the failure. A job that its host gives back has not failed.
            catch (Exception failure) when (!token.IsCancellationRequested)
            {
                jobs.ReportFailure(registration.Name, runId, failure);
                // A job that has done its work does not run again because its result cannot be saved.
                if (readResult is null && jobs.DelayAfterFailure(registration, failure, job.FailedAttempts) is { } delay)
                    return new RetryableJobFailure(delay, Error: failure);
                throw;
            }
        }
    }

    /// <summary>
    /// The tenant whose connections a run admitted under <paramref name="admitted"/> gets, or null for none: the shell's
    /// <paramref name="tenant"/>, for a run of that tenant and for a direct Test Run, whose actors live in the shell's private
    /// Test Run namespace <paramref name="testTenant"/> but which belongs to the shell's tenant (spec 1261). The namespace
    /// holds no connections of its own, so a Test Run's are resolved under the shell's tenant. Any other scope gets none.
    /// </summary>
    internal static string? ConnectionTenant(string? admitted, string tenant, string? testTenant) =>
        admitted is not null && (StringComparer.Ordinal.Equals(admitted, tenant) ||
            testTenant is not null && StringComparer.Ordinal.Equals(admitted, testTenant)) ? tenant : null;

    /// <summary>The tenant whose connections a run admitted under <paramref name="admitted"/> gets on this shell, or null.</summary>
    internal string? ConnectionTenantFor(string? admitted) => ConnectionTenant(admitted, tenant.Tenant, testTenant.Tenant);
}

internal sealed class PrepareEngineShell(IShell shell) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        const string defaultShell = "default";
        if (!StringComparer.Ordinal.Equals(shell.Descriptor.Name, defaultShell))
            throw new InvalidOperationException("Engine hosting is available on the default shell only.");
        return Task.CompletedTask;
    }
}

internal sealed class PrepareEngineStore(EngineShellRuntime runtime) : IShellInitializer, IElsaStoreMigration
{
    public bool HostOwned => false;
    public Task InitializeAsync(CancellationToken cancellationToken) => runtime.RunStartupPhaseAsync("store", runtime.PrepareStoreAsync, cancellationToken);
    public Task MigrateAsync(CancellationToken cancellationToken) => runtime.MigrateStoreAsync(cancellationToken);
}

internal sealed class PrepareEnginePublications(EngineShellRuntime runtime) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => runtime.RunStartupPhaseAsync("published workflows", runtime.PreparePublicationsAsync, cancellationToken);
}

internal sealed class StartEngineShell(EngineShellRuntime runtime) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => runtime.RunStartupPhaseAsync("runs, timers and jobs", runtime.StartAsync, cancellationToken);
}

internal sealed class StopEngineShell(EngineShellRuntime runtime) : IShellTerminator
{
    public Task TerminateAsync(CancellationToken cancellationToken) => runtime.StopAsync(cancellationToken);
}
