using LocalWorkerPolicy = Kernel.Durable.LocalWorkerPolicy;
using ManagedPickupCandidate = Kernel.Durable.ManagedPickupCandidate;
using ManagedScheduleIdentity = Kernel.Durable.ManagedScheduleIdentity;
using PublishedPickupCandidate = Kernel.Durable.PublishedPickupCandidate;
using Elsa.Workflows.Runtime.Persistence;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using CShells.Lifecycle;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.Services.Values;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Kernel.Native;
using Kernel.WorkflowActor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Admission = Kernel.Foundation.Contracts.Admission;

namespace Elsa.Workflows.Runtime.KernelHosting;

internal sealed class KernelShellRuntime(KernelShellStorage storage, KernelServing serving, IServiceScopeFactory scopes,
    ILoggerFactory logs, PersistenceScope persistenceScope, BoundScope tenant, KernelRetentionActivation retention, TimeProvider clock,
    BoundScope testTenant, KernelEventPublicationRelay? events = null,
    bool preparedStandaloneStarts = false, NativeAssignmentCapturePolicy? assignmentCapture = null,
    Elsa.Activities.ActivityKeyRegistry? activityKeys = null)
    : IAsyncDisposable
{
    private static readonly TimeSpan MaintenanceStopBudget = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PeerPublicationRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan InlineSettlementBudget = TimeSpan.FromSeconds(5);

    private IEngineOwner? _owner;
    private EngineStoreAccess? _foundation;
    private KernelExecutableProtection? _protection;
    internal KernelExecutableProtection? Protection => _protection;
    private (KernelScheduleReconciliationWorker Worker, ICronCalendar Calendar, KernelScheduleProvider Provider)? _schedules;
    private bool _prepared;
    private IProtectedRootStarts? _publishedStarts;
    private IProtectedRootStarts? _testStarts;
    private IPreparedRootStartHandoff? _standaloneStarts;
    private IAuthoredStandaloneEventOutbox? _authoredStandaloneEvents;
    private sealed record InlineStarts(InlineRootRequests Requests, NativeExecutionModel Model);
    private InlineStarts? _publishedInlineStarts;
    private readonly CancellationTokenSource _maintenanceStop = new();
    private Task? _maintenance;

    /// <summary>
    /// Prepare phase, beside the other EF modules: decides the kernel's connection, then applies or validates its migrations.
    /// A command that only migrates runs this phase too.
    /// </summary>
    internal async Task PrepareStoreAsync(CancellationToken token)
    {
        await storage.ResolveAtomicModeAsync(scopes, persistenceScope, logs.CreateLogger<KernelShellRuntime>(), token);
        await storage.PrepareStoreAsync(token);
    }

    private sealed class ShellWorkerPolicy(KernelShellRuntime shell, NativeExecutionModel model, ScheduleActor? schedule,
        KernelShellStorage.PickupSettings settings) : LocalWorkerPolicy(settings.HostCapacity, settings.WorkflowCapacity)
    {
        protected override bool SharesJobOrigin(string actorType, string typeData) =>
            KernelExecutableSelection.IsDetachedWork(actorType, typeData);
        protected override ValueTask<bool> CanRouteDetachedAsync(string key, string? arguments, CancellationToken token) =>
            shell.CanRouteDetachedAsync(key, arguments, token);
        protected override ValueTask<bool> CanRoutePublishedAsync(PublishedPickupCandidate candidate, CancellationToken token) =>
            shell.CanRoutePublishedLeafAsync(model, candidate, token);
        protected override ManagedScheduleIdentity? ReadManagedSchedule(ManagedPickupCandidate candidate) =>
            shell.ReadManagedSchedule(schedule, candidate);
        protected override ValueTask<IActorType?> BindActorAsync(string key, string typeData, string? arguments, CancellationToken token) =>
            shell.BindHostAsync(model, key, typeData, arguments, token);
    }

    private ManagedScheduleIdentity? ReadManagedSchedule(ScheduleActor? schedule, ManagedPickupCandidate candidate)
    {
        if (schedule?.ReadPickupOccurrence(candidate.Tenant, candidate.Reference, candidate.Key,
                candidate.Arguments, candidate.Deadline, candidate.CommittedState) is not { } occurrence)
            return null;

        var scope = new TriggerScope(persistenceScope, persistenceScope.Value == PersistenceScope.DefaultValue ? null : tenant.Tenant);
        return KernelScheduleAuthority.ReadOffer(occurrence, scope, tenant, out _, out _) is { } selected
            ? new(selected.Executable.DefinitionId, selected.ScheduleKey)
            : null;
    }

    private async ValueTask<bool> CanRouteDetachedAsync(string key, string? body, CancellationToken token)
    {
        if (body is null || key != DetachedRegisteredWork.JobKey) return false;
        DetachedRegisteredWorkRequest? request;
        try
        {
            if (JsonSerializer.Deserialize<WorkflowActor.WorkflowJobArguments>(body) is not
                { Model: DetachedRegisteredWork.ModelKey, Arguments: { } inner }) return false;
            request = JsonSerializer.Deserialize<DetachedRegisteredWorkRequest>(inner);
        }
        catch (JsonException) { return false; }
        if (request is not { RunId.Length: > 0, Work: { Name.Length: > 0, Node.Length: > 0, WaitId.Length: > 0, EffectKey.Length: > 0 } })
            return false;
        token.ThrowIfCancellationRequested();
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        return scope.ServiceProvider.GetServices<Elsa.Activities.IActivityWork>().Count(
            handler => StringComparer.Ordinal.Equals(request.Work.Name, handler.Name)) == 1;
    }

    private async ValueTask<IActorType?> BindHostAsync(NativeExecutionModel model, string key, string typeData, string? body, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (body is null || KernelExecutableSelection.Read(WorkflowActor.ActorType, typeData) is not { Executable: null } start ||
            serving.FindHostWorkflow(start.Workflow, start.Definition) is not { } host) return null;

        try
        {
            if (JsonSerializer.Deserialize<WorkflowActor.WorkflowJobArguments>(body) is not
                { Model: NativeExecutionModel.ModelKey, Arguments: { } inner }) return null;
            if (RegisteredWork.WaitId(key) is not { } wait)
                return JsonSerializer.Deserialize<BackgroundArgs>(inner) is { } job && NativeExecutionModel.SupportsHostJob(host, job)
                    ? new WorkflowActor([model.BoundTo(host)]) : null;

            if (string.IsNullOrEmpty(wait) || JsonSerializer.Deserialize<RegisteredWorkRequest>(inner) is not { } work ||
                work.WaitId != wait || string.IsNullOrWhiteSpace(work.Name) || string.IsNullOrEmpty(work.Node) ||
                string.IsNullOrEmpty(work.EffectKey) || !NativeExecutionModel.SupportsRegisteredWait(host, work.Node)) return null;
            await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
            return scope.ServiceProvider.GetServices<Elsa.Activities.IActivityWork>().Count(
                candidate => StringComparer.Ordinal.Equals(candidate.Name, work.Name)) == 1
                ? new WorkflowActor([model.BoundTo(host)]) : null;
        }
        catch (JsonException) { return null; }
    }

    private async ValueTask<bool> CanRoutePublishedLeafAsync(NativeExecutionModel model, PublishedPickupCandidate candidate, CancellationToken token)
    {
        var (pinned, key, typeData, body) = candidate;
        if (body is null) return false;
        BackgroundArgs? arguments;
        try
        {
            if (JsonSerializer.Deserialize<WorkflowActor.WorkflowJobArguments>(body) is not
                { Model: NativeExecutionModel.ModelKey, Arguments: { } inner }) return false;
            if (RegisteredWork.WaitId(key) is { } wait)
            {
                if (string.IsNullOrEmpty(wait) || WorkflowActor.DescribeStart(WorkflowActor.ActorType, typeData) is not
                    { Model: NativeExecutionModel.ModelKey, ExecutableSelection: { Length: > 0 } selection, TestStart: null } start ||
                    candidate.Generated != (start.PublishedStart is null) ||
                    start.Workflow != pinned || JsonSerializer.Deserialize<RegisteredWorkRequest>(inner) is not { } work ||
                    work.WaitId != wait || string.IsNullOrWhiteSpace(work.Name) || string.IsNullOrEmpty(work.Node) ||
                    string.IsNullOrEmpty(work.EffectKey) || !await model.CanRouteRegisteredWaitAsync(pinned, selection, work.Node, token))
                    return false;
                await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
                return scope.ServiceProvider.GetServices<Elsa.Activities.IActivityWork>().Count(
                    candidate => StringComparer.Ordinal.Equals(candidate.Name, work.Name)) == 1;
            }
            arguments = JsonSerializer.Deserialize<BackgroundArgs>(inner);
            if (WorkflowActor.DescribeStart(WorkflowActor.ActorType, typeData) is not
                { Model: NativeExecutionModel.ModelKey, ExecutableSelection: { Length: > 0 } expected, TestStart: null } workflow ||
                workflow.Workflow != pinned || arguments?.ExecutableSelection != expected)
                return false;
        }
        catch (JsonException) { return false; }
        return arguments is not null && await model.CanRoutePublishedLeafAsync(pinned, arguments, token);
    }

    internal async Task PreparePublicationsAsync(CancellationToken token)
    {
        if (_prepared) return;
        await storage.ResolveAtomicModeAsync(scopes, persistenceScope, logs.CreateLogger<KernelShellRuntime>(), token);

        if (preparedStandaloneStarts)
        {
            await using var runtime = await scopes.CreateAsyncScopeAsync(persistenceScope);
            if (runtime.ServiceProvider.GetRequiredService<IRuntimeIngressDeliveryStore>() is not IRuntimePreparedStartHandoff)
                throw new InvalidOperationException("Prepared standalone starts require the selected Runtime EF handoff.");
            if (storage.ServesStandaloneSources)
                _ = runtime.ServiceProvider.GetRequiredService<IRuntimeAuthoredStandaloneEventIngress>();
        }
        _protection = new KernelExecutableProtection(scopes, persistenceScope, tenant, serving, storage, clock,
            logs.CreateLogger<KernelExecutableProtection>(), testTenant);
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

        var expressions = new PortableNativeExpressions(() =>
        {
            var scope = scopes.CreateAsyncScope();
            return (scope.ServiceProvider, scope);
        }, new LoggedExecutionWarnings(logs.CreateLogger<PortableNativeExpressions>()));
        var model = new NativeExecutionModel(serving.Registry, new NativeExecutionOptions
        {
            Scripts = new ScopedScripts(scopes),
            RunRegisteredLeaf = RunRegisteredLeafAsync,
            LegacyTestWaitLabel = ReadLegacyTestWaitKey,
            RunRegisteredWork = RunRegisteredWorkAsync,
            DetachedRegisteredWork = true,
            HostedComposites = new InstalledComposites(scopes),
            ReadAcknowledgedRegisteredWaits = ReadAcknowledgedRegisteredWaitsAsync,
            AssignmentCapture = assignmentCapture,
            ConsoleOutput = Console.Out,
            Expressions = expressions,
            ValidateGraphOutput = ValidateGraphOutput,
            SelfSends = serving.Capabilities.SelfSends,
            MaxOutstandingJobs = 1,
            AssignmentBackedJobAdmission = Foundation.AssignmentBackedJobAdmission,
            UseStructuralJournal = Foundation.Reads is IActorSequencedJournalReads { SupportsSequencedJournal: true },
            AuthoredEventStarts = true,
            ServedWorkflow = serving.ServedWorkflow,
            ValidateTestRunChildInputs = ValidateTestRunChildInputsAsync,
            ValidatePublishedChildInputs = ValidatePublishedChildInputsAsync,
            ResolveWorkflow = ResolveWorkflowAsync
        });
        bool recordCompletion;
        await using (var runtime = await scopes.CreateAsyncScopeAsync(persistenceScope))
            recordCompletion = runtime.ServiceProvider.GetRequiredService<PersistenceModeOptions>().RecordCompletion;
        InlineRootRequests inline = new(tenant, WorkflowActor.ActorType, MatchesInlineMaterial, protection.ProtectHeldStartAsync,
            testTenant, status => !recordCompletion && status == ActorStatus.Finished)
        {
            AtomicPrimaryProtection = storage.AtomicFirstTurn ? protection.ProtectInlineCommitAsync : null,
            CommitOwners = storage.AtomicFirstTurnOwners,
            GroupCommit = storage.AtomicGroupCommit,
            GroupCommitInFlight = storage.AtomicGroupCommitInFlight,
            // One receipt per operation on both routes, so the first turn keeps it as long as durable admission does.
            DeduplicationWindow = storage.AtomicFirstTurn ? storage.PublishedStartDeduplicationWindow : TimeSpan.FromHours(1)
        };

        bool MatchesInlineMaterial(StartSpec spec, object material) =>
            WorkflowActor.DescribeStart(spec.Type, spec.TypeData) is { } selected &&
            model.MatchesInlineMaterial(material, selected.Workflow, selected.Definition, selected.ExecutableSelection);
        var actor = new WorkflowActor([model, new DetachedRegisteredWork(RunDetachedRegisteredWorkAsync)]);
        var auxiliary = schedules is null ? null : new ScheduleActor(schedules.Value.Calendar, schedules.Value.Worker.CreateAcceptor());
        if (Foundation.AssignmentBackedJobAdmission != (storage.Pickup is not null))
            throw new InvalidOperationException("The selected worker and opened store disagree.");
        var preflights = storage.Pickup is { } settings
            ? new ShellWorkerPolicy(this, model, auxiliary, settings)
            : null;
        _owner = storage.CreateOwner(new(actor, auxiliary, protection.ProtectAsync, inline, retention.Window,
            Environment.FailFast, logs) { LocalWorker = preflights });
        await _owner.StartAsync(token);
        Volatile.Write(ref _publishedStarts, storage.AtomicAdmission
            ? storage.BindAtomicPublishedStarts(tenant, protection) : storage.BindPublishedStarts(tenant));
        Volatile.Write(ref _testStarts, storage.BindPublishedStarts(testTenant));
        if (preparedStandaloneStarts) Volatile.Write(ref _standaloneStarts, storage.BindPreparedStartQualification(tenant));
        Volatile.Write(ref _publishedInlineStarts, new(inline, model));
        var pass = new RetentionPass(Foundation.Reads, WorkflowActor.ActorType, retention.Window, Foundation.AdmitRetentionDelete);
        var worker = new KernelRetentionWorker(pass, tenant,
            token => retention.InitializeAsync(Foundation.RetentionPolicies, token),
            token => retention.RefreshAsync(Foundation.RetentionPolicies, token),
            retention.Unavailable, logs.CreateLogger<KernelRetentionWorker>());
        var maintenanceToken = _maintenanceStop.Token;
        List<Task> maintenance = [Task.Run(() => worker.RunAsync(maintenanceToken))];
        if (Foundation.Reads is IActorCommittedRetirementReads retirements)
            maintenance.Add(Task.Run(() => new RegisteredWaitAcknowledgmentCleanup(scopes, persistenceScope, tenant, retirements,
                logs.CreateLogger<RegisteredWaitAcknowledgmentCleanup>()).RunAsync(maintenanceToken)));
        if (Foundation.Reads is IActorAssignmentCapture assignments)
            maintenance.Add(Task.Run(() => ExpireAssignmentsAsync(assignments, maintenanceToken)));
        if (storage.CanSharePublicationState && schedules is not null)
            maintenance.Add(Task.Run(() => RefreshPeerPublicationsAsync(maintenanceToken)));
        if (schedules is { } managed) maintenance.Add(Task.Run(() => managed.Worker.RunAsync(maintenanceToken)));
        maintenance.Add(Task.Run(() => protection.RunAsync(maintenanceToken)));
        var expired = new KernelDirectTestRunRetirement(testTenant, Foundation.Reads, storage.OpenOperatorsAsync, clock,
            logs.CreateLogger<KernelDirectTestRunRetirement>());
        maintenance.Add(Task.Run(() => expired.RunAsync(maintenanceToken)));
        if (events is not null) maintenance.Add(Task.Run(() => events.RunAsync(protection, maintenanceToken)));
        if (storage.ServesStandaloneSources)
        {
            var outbox = storage.BindAuthoredStandaloneEvents(tenant);
            var relay = new KernelStandaloneEventRelay(outbox, scopes, new(persistenceScope, tenant.Tenant), clock,
                logs.CreateLogger<KernelStandaloneEventRelay>());
            Volatile.Write(ref _authoredStandaloneEvents, outbox);
            maintenance.Add(Task.Run(() => relay.RunAsync(maintenanceToken)));
        }
        _maintenance = Task.WhenAll(maintenance);
    }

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
            logs.CreateLogger<KernelShellRuntime>().LogWarning("Kernel maintenance did not stop within the shell's shutdown deadline.");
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
            { Disposition: InlineStartDisposition.Volatile, Status: ActorStatus.Finished } => WorkflowTestRunInlineState.CompletedWithoutRecord,
            { Disposition: InlineStartDisposition.Volatile } => throw new InvalidOperationException("An inline Test Run without a record must have completed."),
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
            logs.CreateLogger<KernelShellRuntime>().LogError(error, "Failed to settle inline Test Run {TestRunId}.", test.ScopeId);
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

    // The first turn of a durable published start, run on a local owner and committed with its executable pin.
    internal ValueTask<InlineStartOutcome> StartDurableInlinePublishedAsync(string operationId, StartSpec start, Workflow executable,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Volatile.Read(ref _publishedInlineStarts) is { } inline
            ? inline.Requests.StartCommittedAsync(operationId, start, inline.Model.CaptureInlineMaterial(executable), token)
            : ValueTask.FromResult(new InlineStartOutcome(InlineStartDisposition.Unavailable));
    }

    public ValueTask<IActorReads> ReadAsync(CancellationToken token) => ValueTask.FromResult(Foundation.Reads);

    private async Task ExpireAssignmentsAsync(IActorAssignmentCapture store, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        var logger = logs.CreateLogger<KernelShellRuntime>();
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    while (await store.ExpireAssignmentsAsync(tenant, token) > 0)
                        await Task.Delay(TimeSpan.FromMilliseconds(50), clock, token);
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    logger.LogWarning("Assignment payload expiry could not finish ({ErrorType}).", error.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public ValueTask<KernelRetentionStatus> ReadRetentionStatusAsync(CancellationToken token) =>
        retention.ReadStatusAsync(Foundation.RetentionPolicies, token);

    private EngineStoreAccess Foundation => _foundation ??
        throw new InvalidOperationException("The kernel shell has not opened its Actor Foundation.");

    internal ValueTask<ScheduleControlResult> ApplyRecurringEventControlAsync(string key, long revision, ScheduleControlKind kind,
        string? header, CancellationToken token) => _schedules?.Provider.ApplyRecurringEventAsync is { } apply
        ? apply(key, revision, kind, header, token)
        : ValueTask.FromException<ScheduleControlResult>(new NotSupportedException("This host does not support durable recurring events."));

    private async ValueTask<(KernelScheduleReconciliationWorker Worker, ICronCalendar Calendar, KernelScheduleProvider Provider)?>
        CreateScheduleWorkerAsync(CancellationToken token)
    {
        if (!serving.Capabilities.Schedules) return null;
        await using var runtime = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var services = runtime.ServiceProvider;
        _ = services.GetRequiredService<IRuntimeKernelScheduleControlScanStore>();
        _ = services.GetRequiredService<IRuntimeKernelScheduleOccurrenceStore>();
        _ = services.GetRequiredService<IRuntimeKernelScheduleOccurrenceDeliveryStore>();
        _ = services.GetRequiredService<IRuntimeKernelScheduleOccurrenceRetirementStore>();
        var scope = RuntimeKernelScheduleControl.CanonicalScope(new(persistenceScope, tenant.Tenant));
        var provider = await storage.OpenSchedulesAsync(tenant, token);
        var calendar = new CronosCalendar();
        return (new(scopes, scope, tenant, serving.Capabilities, serving.SchedulesOf, provider, storage.ReadClockAsync,
            clock, logs.CreateLogger<KernelScheduleReconciliationWorker>()), calendar, provider);
    }

    private async Task ServePublicationsAsync(CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        if (scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>() is not KernelActivationCoordinator coordinator)
            throw new InvalidOperationException("The kernel shell requires the kernel publication coordinator.");
        var results = await coordinator.ServeActiveSlotsAsync(token);
        var failures = results.Where(result => !result.Succeeded).ToArray();
        var logger = logs.CreateLogger<KernelShellRuntime>();
        foreach (var result in failures)
            logger.LogError("Definition {DefinitionId} slot {SlotName} did not resume serving on the kernel: {Diagnostic}",
                result.Slot.WorkflowDefinitionId, result.Slot.SlotName, result.Diagnostic);
        if (failures.Any(result => result.FailedStep != WorkflowActivationStep.ActivityRegistration))
            throw new InvalidOperationException("The kernel shell could not serve all active publications. See the host log for the affected slots.");
    }

    private async Task RefreshPeerPublicationsAsync(CancellationToken token)
    {
        var logger = logs.CreateLogger<KernelShellRuntime>();
        using var timer = new PeriodicTimer(PeerPublicationRefreshInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
                    if (scope.ServiceProvider.GetRequiredService<IWorkflowActivationCoordinator>() is not KernelActivationCoordinator
                        { CanRefreshPeerPublications: true } coordinator)
                        return;
                    await coordinator.RefreshPeerPublicationsAsync(token);
                }
                catch (Exception error) when (error is DbException { IsTransient: true } or TimeoutException or ArgumentException or InvalidOperationException)
                {
                    logger.LogWarning(error, "Kernel publication refresh failed for tenant {Tenant}. The next pass will retry.", tenant.Tenant);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogError(error, "Kernel publication refresh stopped for tenant {Tenant}. Restart the shell after correcting the fault.", tenant.Tenant);
        }
    }

    private async ValueTask<Workflow?> ResolveWorkflowAsync(string artifactId, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var executable = await scope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().FindAsync(artifactId, token);
        // A stored actor already passed admission. The runtime only rebuilds its execution model here. Published
        // routes still use their strict mapping and separate serving authority.
        var reconstruction = KernelHostCapabilities.All with
        {
            Decisions = serving.Capabilities.Decisions
        };
        return executable is null ? null : NativeExecutableMapper.Map(executable, reconstruction, definition: null,
            activityRegistry: LegacyActivitySource.ForCapabilities(scope.ServiceProvider, reconstruction));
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

    private ValueTask<(JsonObject? Inputs, ActivityFault? Refusal)> ValidateTestRunChildInputsAsync(
        TestRunChildSelection selection, JsonObject? supplied, CancellationToken token) =>
        ValidateChildInputsAsync(selection, supplied, "dispatch.test.material-unavailable", "dispatch.test.invalid-input", token);

    private ValueTask<(JsonObject? Inputs, ActivityFault? Refusal)> ValidatePublishedChildInputsAsync(
        TestRunChildSelection selection, JsonObject? supplied, CancellationToken token) =>
        ValidateChildInputsAsync(selection, supplied, "dispatch.material-unavailable", "dispatch.input.invalid", token);

    private async ValueTask<(JsonObject? Inputs, ActivityFault? Refusal)> ValidateChildInputsAsync(
        TestRunChildSelection selection, JsonObject? supplied, string unavailable, string invalid, CancellationToken token)
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var services = scope.ServiceProvider;
        var executable = await services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(selection.ArtifactId, token);
        if (executable is null || executable.Identity != NativeExecutableMapper.ReadMaterialSelection(selection.ExecutableSelection, selection.ArtifactId) ||
            executable.InputContract is not { Version: WorkflowExecutableInputContract.CurrentVersion } contract)
            return (null, new(unavailable, "The selected child executable does not carry an available input contract."));

        var inputs = supplied?.Select(input => KeyValuePair.Create(input.Key, JsonSerializer.SerializeToElement(input.Value))) ?? [];
        var result = services.GetRequiredService<IWorkflowExecutableInputValidator>().Validate(contract, inputs, executable.ValuePolicies);
        if (!result.IsValid)
            return (null, new(invalid, string.Join(" ", result.Findings.Select(finding => finding.Message))));
        var normalized = new JsonObject();
        foreach (var input in result.NormalizedInputs)
            normalized.Add(input.Key, JsonNode.Parse(input.Value.GetRawText()));
        return (normalized, null);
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
            logs.CreateLogger<KernelShellRuntime>().LogWarning("Inline Test Run settlements did not finish within the shell's disposal deadline.");
        }
    }

    internal string? ReadLegacyTestWaitKey(string key) =>
        activityKeys?.CanDeliverHistoricalTestWait(key) == true ? key : null;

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

    private ValueTask<JsonElement?> RunRegisteredWorkAsync(IJob job, RegisteredWorkRequest request, CancellationToken cancellationToken) =>
        RunRegisteredWorkAsync(job, job.Actor.Id, request.PublicWaitId ?? request.WaitId, request, cancellationToken);

    private ValueTask<JsonElement?> RunDetachedRegisteredWorkAsync(IJob job, DetachedRegisteredWorkRequest request,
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

    private async ValueTask<JsonElement?> RunRegisteredWorkAsync(IJob job, string runId, string? waitId, RegisteredWorkRequest request,
        CancellationToken cancellationToken)
    {
        if (ConnectionTenantFor(job.Tenant) is null)
            throw new InvalidOperationException("Registered activity work belongs to another shell.");
        await using var scope = await scopes.CreateAsyncScopeAsync(persistenceScope);
        var work = scope.ServiceProvider.GetServices<Elsa.Activities.IActivityWork>()
            .SingleOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Name, request.Name))
            ?? throw new InvalidOperationException("No activity work handler is registered for the committed operation.");
        var arguments = request.Arguments is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(request.Arguments);
        return await work.RunAsync(new(arguments, runId, request.Node, waitId, request.EffectKey,
            job.AttemptNumber), cancellationToken);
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

    /// <summary>The shell's script engine: one service scope per evaluation, with the step's workflow state (spec 1264).</summary>
    internal sealed class ScopedScripts(IServiceScopeFactory scopes) : INativeScripts
    {
        public ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull,
            CancellationToken cancellationToken) =>
            EvaluateAsync(script, arguments, undefinedAsNull, null, cancellationToken);

        // The step's workflow state goes through to the evaluator (spec 1264); without it a script has no variables.
        public async ValueTask<NativeScriptResult> EvaluateAsync(string script, JsonObject arguments, bool undefinedAsNull,
            INativeStepState? state, CancellationToken cancellationToken)
        {
            await using var scope = scopes.CreateAsyncScope();
            var evaluator = scope.ServiceProvider.GetRequiredService<IJavaScriptScriptEvaluator>();
            return await new JintNativeScripts(evaluator).EvaluateAsync(script, arguments, undefinedAsNull, state, cancellationToken);
        }
    }
}

internal sealed class PrepareKernelShell(IShell shell, IShellRegistry registry, ILogger<PrepareKernelShell> logger) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        const string defaultShell = "default";
        if (!StringComparer.Ordinal.Equals(shell.Descriptor.Name, defaultShell))
            throw new InvalidOperationException("Kernel hosting is available on the default shell only.");
        if (registry.GetActive(defaultShell) is { } active && active.Descriptor.Generation != shell.Descriptor.Generation)
        {
            logger.LogWarning("Kernel hosting requires a host restart to replace the active shell {ShellName}.", defaultShell);
            throw new InvalidOperationException("Kernel hosting requires a host restart to replace the active shell.");
        }
        return Task.CompletedTask;
    }
}

internal sealed class PrepareKernelStore(KernelShellRuntime runtime) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => runtime.PrepareStoreAsync(cancellationToken);
}

internal sealed class PrepareKernelPublications(KernelShellRuntime runtime) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => runtime.PreparePublicationsAsync(cancellationToken);
}

internal sealed class StartKernelShell(KernelShellRuntime runtime) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => runtime.StartAsync(cancellationToken);
}

internal sealed class StopKernelShell(KernelShellRuntime runtime) : IShellTerminator
{
    public Task TerminateAsync(CancellationToken cancellationToken) => runtime.StopAsync(cancellationToken);
}
