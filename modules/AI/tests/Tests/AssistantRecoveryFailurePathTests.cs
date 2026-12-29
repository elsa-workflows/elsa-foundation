using Elsa.AI.Audit;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Storage;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.Proposals;
using Elsa.AI.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

/// <summary>
/// #3441 self-review round 1: store failures around dispatch, settlement and hydration leave no state the record does
/// not hold. A dispatch that was never recorded keeps neither the session busy nor its lease renewed, and an outcome that
/// could not be recorded is settled from the record, never left in memory.
/// </summary>
public sealed class AssistantRecoveryFailurePathTests
{
    private static readonly TimeSpan PastDeadline = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan PastLease = InMemoryAssistantSessionRecordStore.LeaseDuration + TimeSpan.FromSeconds(1);

    [Fact]
    public async Task A_failed_executing_write_leaves_the_claim_undispatched_so_its_deadline_still_ends_the_busy_state()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        store.FailNextWrite(write => write.Proposals.Any(x => x.Proposal.Status == AssistantActionProposalStatus.Executing));

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision));

        Assert.Equal(0, harness.Module.Dispatches);
        Assert.Equal(AssistantActionProposalStatus.Approved, (await host.Proposals.FindAsync(proposal.Id))!.Status);
        Assert.False(host.Owner.RenewalActive);
        // Before its deadline the approved operation keeps the session busy; after it, the claim can never dispatch.
        Assert.Equal(AssistantSessionPolicyOutcome.Busy, (await host.ProbeAsync(session)).Outcome);
        harness.Clock.Advance(PastDeadline);
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await host.ProbeAsync(session)).Outcome);
    }

    [Fact]
    public async Task An_outcome_the_store_could_not_record_is_settled_uncertain_from_the_record_and_never_replayed()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        store.FailNextWrite(write => write.Proposals.Any(x => x.Proposal.Status == AssistantActionProposalStatus.Executed));

        var result = await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision);

        Assert.Equal("uncertain", result.Value?.Status);
        Assert.Equal(1, harness.Module.Effects);
        // The next access hydrates the recorded Executing status and recovery settles it once, attributed to recovery.
        Assert.Equal(AssistantActionProposalStatus.Uncertain, (await host.Proposals.FindAsync(proposal.Id))!.Status);
        Assert.Equal(AssistantActionProposalStatus.Uncertain, (await harness.Store.LoadAsync(session.Id))!.Proposals.Single().Proposal.Status);
        Assert.Single(await host.AuditAsync(session), x => x.Metadata.GetValueOrDefault(AssistantProposalRecovery.SettledBy) == AssistantProposalRecovery.Recovery);
        // A settled server operation no longer holds the session, and a repeated execute returns the retained uncertainty.
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await host.ProbeAsync(session)).Outcome);
        Assert.Equal("uncertain", (await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value?.Status);
        Assert.Equal((1, 1), (harness.Module.Dispatches, harness.Module.Effects));
    }

    [Fact]
    public async Task An_outcome_whose_write_committed_but_failed_returns_the_recorded_outcome_and_audits_it()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        store.CommitThenThrowNextWrite(write => write.Proposals.Any(x => x.Proposal.Status == AssistantActionProposalStatus.Executed));

        var result = await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision);

        Assert.True(result.Value?.Executed, result.Value?.Status);
        Assert.NotNull(result.Value!.ToolResult?.Receipt);
        Assert.Equal(AssistantActionProposalStatus.Executed, (await harness.Store.LoadAsync(session.Id))!.Proposals.Single().Proposal.Status);
        Assert.Single(await host.AuditAsync(session), x => x.Kind == AssistantAuditEventKind.ProposalExecuted);
        Assert.DoesNotContain(await host.AuditAsync(session), x => x.Metadata.GetValueOrDefault(AssistantProposalRecovery.SettledBy) == AssistantProposalRecovery.Recovery);
        Assert.True((await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value?.Executed);
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await host.ProbeAsync(session)).Outcome);
        Assert.Equal(1, harness.Module.Effects);
    }

    [Fact]
    public async Task An_unrecorded_outcome_that_cannot_be_settled_yet_is_settled_on_its_next_access()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        // Both the outcome write and the settlement attempted right after it fail.
        store.FailNextWrites(write => write.Proposals.Any(x => x.Proposal.Status is AssistantActionProposalStatus.Executed or AssistantActionProposalStatus.Uncertain), 2);

        Assert.Equal("uncertain", (await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value?.Status);
        Assert.Equal(AssistantActionProposalStatus.Executing, (await harness.Store.LoadAsync(session.Id))!.Proposals.Single().Proposal.Status);

        Assert.Equal(AssistantActionProposalStatus.Uncertain, (await host.Proposals.FindAsync(proposal.Id))!.Status);
        Assert.Equal(AssistantActionProposalStatus.Uncertain, (await harness.Store.LoadAsync(session.Id))!.Proposals.Single().Proposal.Status);
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await host.ProbeAsync(session)).Outcome);
        Assert.Equal(1, harness.Module.Dispatches);
    }

    [Fact]
    public async Task A_committed_outcome_found_by_a_later_reconcile_is_audited_exactly_once()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        // The outcome write commits and then reports a failure, and the reload right after it fails too.
        store.CommitThenThrowNextWrite(write => write.Proposals.Any(x => x.Proposal.Status == AssistantActionProposalStatus.Executed));
        store.FailNextLoad();
        Assert.Equal("uncertain", (await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value?.Status);

        // The next access finds the real outcome on the record and audits it, attributed to recovery.
        Assert.Equal(AssistantActionProposalStatus.Executed, (await host.Proposals.FindAsync(proposal.Id))!.Status);
        await host.Proposals.FindAsync(proposal.Id);
        var executed = Assert.Single(await host.AuditAsync(session), x => x.Kind == AssistantAuditEventKind.ProposalExecuted);
        Assert.Null(executed.ActorId);
        Assert.Equal(AssistantProposalRecovery.Recovery, executed.Metadata.GetValueOrDefault(AssistantProposalRecovery.SettledBy));
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await host.ProbeAsync(session)).Outcome);
        Assert.Equal(1, harness.Module.Effects);
    }

    [Fact]
    public async Task A_committed_outcome_whose_audit_failed_is_still_returned_and_its_audit_retried()
    {
        var sink = new FailOnceAuditSink();
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)),
            services => services.Replace(ServiceDescriptor.Singleton<IAssistantAuditSink>(sp => sink.Bind(sp.GetRequiredService<InMemoryAssistantAuditStore>()))));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        store.CommitThenThrowNextWrite(write => write.Proposals.Any(x => x.Proposal.Status == AssistantActionProposalStatus.Executed));
        sink.FailNext(AssistantAuditEventKind.ProposalExecuted);

        Assert.True((await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value?.Executed);
        Assert.DoesNotContain(await host.AuditAsync(session), x => x.Kind == AssistantAuditEventKind.ProposalExecuted);

        await host.Proposals.FindAsync(proposal.Id);
        await host.Proposals.FindAsync(proposal.Id);
        Assert.Single(await host.AuditAsync(session), x => x.Kind == AssistantAuditEventKind.ProposalExecuted);
    }

    [Theory]
    [InlineData("foreign-actor", AssistantSessionPolicyOutcome.NotFound)]
    [InlineData("foreign-tenant", AssistantSessionPolicyOutcome.NotFound)]
    [InlineData("undefined-mode", AssistantSessionPolicyOutcome.InvalidMode)]
    public async Task A_refused_autonomy_change_settles_nothing(string caller, AssistantSessionPolicyOutcome refusal)
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        store.FailNextWrites(write => write.Proposals.Any(x => x.Proposal.Status is AssistantActionProposalStatus.Executed or AssistantActionProposalStatus.Uncertain), 2);
        Assert.Equal("uncertain", (await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value?.Status);

        var (actor, tenant, mode) = caller switch
        {
            "foreign-actor" => ("actor-2", session.TenantId, AssistantAutonomyMode.AutoReadOnly),
            "foreign-tenant" => (session.ActorId, "tenant-2", AssistantAutonomyMode.AutoReadOnly),
            _ => (session.ActorId, session.TenantId, (AssistantAutonomyMode)99)
        };
        Assert.Equal(refusal, (await host.Policy.ChangeAutonomyAsync(new(session.Id, actor, tenant, mode, 1))).Outcome);

        Assert.Equal(AssistantActionProposalStatus.Executing, (await harness.Store.LoadAsync(session.Id))!.Proposals.Single().Proposal.Status);
        Assert.True(host.ProposalStore.Unsettled.ContainsKey(proposal.Id));
    }

    [Fact]
    public async Task An_autonomy_change_retries_an_unsettled_outcome_before_it_answers_busy()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var proposal = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        store.FailNextWrites(write => write.Proposals.Any(x => x.Proposal.Status is AssistantActionProposalStatus.Executed or AssistantActionProposalStatus.Uncertain), 2);
        Assert.Equal("uncertain", (await host.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Value?.Status);

        // Nobody reads the operation again; the store has recovered, so the policy change settles it and is not busy.
        Assert.Equal(AssistantSessionPolicyOutcome.Succeeded, (await host.ProbeAsync(session)).Outcome);
        Assert.Equal(AssistantActionProposalStatus.Uncertain, (await harness.Store.LoadAsync(session.Id))!.Proposals.Single().Proposal.Status);
        Assert.Equal(1, harness.Module.Dispatches);
    }

    [Fact]
    public async Task An_unrecorded_outcome_settles_only_its_own_operation_and_leaves_other_live_work_running()
    {
        var client = new ProposalClientTool();
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)),
            services => services.AddSingleton<IAssistantTool>(client));
        var store = (FaultingRecordStore)harness.Store;
        var host = harness.Host;
        var session = await host.CreateAsync();
        var first = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.ClientCall(session, client), session.Policy)).Proposal!;
        var second = (await host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session, "call-2", "turn-2"), session.Policy)).Proposal!;
        Assert.True((await host.Proposals.ApproveAsync(first.Id, session.ActorId, first.BaseRevision)).Succeeded);
        Assert.True((await host.Proposals.ApproveAsync(second.Id, session.ActorId, second.BaseRevision)).Succeeded);
        // A foreground turn runs, and the second operation's executor is in flight, while the first one's outcome cannot be recorded.
        await host.PostAsync(session, "hello");
        var turn = harness.Provider.HoldNext();
        var running = Task.Run(() => host.StreamAsync(session));
        await turn.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var held = harness.Module.HoldNextDispatch();
        var inFlight = Task.Run(() => host.Proposals.ExecuteAsync(second.Id, session.ActorId, second.BaseRevision));
        await held.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        store.FailNextWrite(write => write.Proposals.Any(x => x.Proposal.Id == first.Id && x.Proposal.Status == AssistantActionProposalStatus.AwaitingClient));

        Assert.Equal("uncertain", (await host.Proposals.ExecuteAsync(first.Id, session.ActorId, first.BaseRevision)).Value?.Status);

        // Only the first operation is settled from its record; the second records its real receipt and the turn completes.
        held.Release.SetResult();
        Assert.True((await inFlight.WaitAsync(TimeSpan.FromSeconds(30))).Value?.Executed);
        turn.Release.SetResult();
        Assert.Equal(AssistantStreamEventKind.Completed, (await running.WaitAsync(TimeSpan.FromSeconds(30)))[^1].Kind);
        var recorded = (await harness.Store.LoadAsync(session.Id))!.Proposals.ToDictionary(x => x.Proposal.Id, x => x.Proposal.Status);
        Assert.Equal((AssistantActionProposalStatus.Uncertain, AssistantActionProposalStatus.Executed), (recorded[first.Id], recorded[second.Id]));
        var settled = Assert.Single(await host.AuditAsync(session), x => x.Metadata.GetValueOrDefault(AssistantProposalRecovery.SettledBy) == AssistantProposalRecovery.Recovery);
        Assert.Equal(first.Id, settled.Metadata["proposalId"]);
        Assert.Equal((1, 0), (harness.Module.Effects, client.ExecuteCalls));
    }

    [Fact]
    public async Task A_recovered_uncertain_client_operation_keeps_the_session_busy_but_not_its_lease()
    {
        var client = new ProposalClientTool();
        var authority = new ProposalTestAuthorizer();
        using var harness = new AssistantRestartHarness(configure: services =>
        {
            services.AddSingleton<IAssistantTool>(client);
            services.Replace(ServiceDescriptor.Scoped<IAssistantToolAuthorizer>(_ => authority));
        });
        var (session, proposal, release) = await AssistantRecoveryApiTests.UncertainClientOperationAsync(harness, client, authority);
        var b = harness.Host;
        // Process B recovered the operation Uncertain: it still holds the session busy, but nothing is in flight here.
        Assert.Equal(AssistantSessionPolicyOutcome.Busy, (await b.ProbeAsync(session)).Outcome);
        using var c = harness.StartAnotherHost();

        harness.Clock.Advance(PastLease);
        await b.Owner.RenewLeasesAsync();

        // B is idle, so its lease lapsed: process C takes the session over and the owner resolves the operation there.
        var resolved = await c.Proposals.ResolveClientInvocationAsync(session.Id, proposal.PreparedInvocation!.InvocationId, session.ActorId,
            AssistantOwnerResolutionClaim.NotApplied);
        Assert.True(resolved.Succeeded, resolved.Error?.Code);
        Assert.Equal(AssistantOwnerResolutionClaim.NotApplied, resolved.Value!.OwnerResolution?.Claim);
        Assert.Equal((0, 0), (client.ExecuteCalls, client.CompleteCalls));
        await release();
    }

    [Fact]
    public async Task A_recovery_write_the_store_refuses_gives_back_the_lease_that_hydration_took()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var session = await harness.Host.CreateAsync();
        var proposal = (await harness.Host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        harness.Clock.Advance(PastDeadline);
        var b = harness.Restart();
        store.FailNextWrite(write => write.Proposals.Any(x => x.Proposal.Status == AssistantActionProposalStatus.Expired));

        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Sessions.FindAsync(session.Id));

        // Nothing was settled, and the lease is free at once: another process takes the session over and settles it.
        Assert.Equal(AssistantActionProposalStatus.AwaitingApproval, (await harness.Store.LoadAsync(session.Id))!.Proposals.Single().Proposal.Status);
        using var c = harness.StartAnotherHost();
        Assert.NotNull(await c.Sessions.FindAsync(session.Id));
        Assert.Equal(AssistantActionProposalStatus.Expired, (await c.Proposals.FindAsync(proposal.Id))!.Status);
    }

    [Fact]
    public async Task A_proposal_inserted_after_its_row_was_reloaded_keeps_a_claim_on_the_reloaded_row()
    {
        using var harness = new AssistantRestartHarness(clock => new FaultingRecordStore(new InMemoryAssistantSessionRecordStore(clock)));
        var store = (FaultingRecordStore)harness.Store;
        var session = await harness.Host.CreateAsync();
        var first = (await harness.Host.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await harness.Host.Proposals.DenyAsync(first.Id, session.ActorId, "not this one")).Succeeded);
        var second = first with
        {
            Id = "proposal-2", Status = AssistantActionProposalStatus.AwaitingApproval,
            PreparedInvocation = first.PreparedInvocation! with { InvocationId = "invocation-2", ToolCallId = "call-2" }
        };
        var b = harness.Restart();
        // The provisional claim is acquired on the row its hydration loads; before the insertion's own commit, another
        // operation of the session evicts that row, so the insertion commits on a newly hydrated row.
        var held = store.HoldNextAcquire();
        var insert = Task.Run(() => b.Proposals.AddAsync(second));
        await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        store.RefuseNextWrite(write => write.Context.Count > 0, AssistantSessionRecordOutcome.OwnershipLost);
        var evicting = b.Sessions.AddContextAsync(session.Id,
            [new("attachment-1", "test", null, "Label", "test.kind", AssistantContextSensitivity.Internal, "scope", "Summary", null, new Dictionary<string, string>())]);
        held.Release.SetResult();
        await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => evicting);
        await insert.WaitAsync(TimeSpan.FromSeconds(30));

        // The recorded, undecided proposal holds the session busy until its deadline, exactly as a hydrated one would.
        Assert.Equal(AssistantActionProposalStatus.AwaitingApproval, (await b.Proposals.FindAsync(second.Id))!.Status);
        Assert.Equal(AssistantSessionPolicyOutcome.Busy, (await b.ProbeAsync(session)).Outcome);
    }
}

/// <summary>A forwarding record store whose next matching write or acquisition fails as an unavailable store would.</summary>
internal sealed class FaultingRecordStore(IAssistantSessionRecordStore inner) : IAssistantSessionRecordStore
{
    private Func<AssistantSessionRecordWrite, bool>? _failWrite;
    private int _failAcquire;

    public bool SupportsFencing => inner.SupportsFencing;

    /// <summary>The next write matching <paramref name="condition"/> throws and records nothing.</summary>
    public void FailNextWrite(Func<AssistantSessionRecordWrite, bool> condition) => FailNextWrites(condition, 1);

    private int _failures;
    private Func<AssistantSessionRecordWrite, bool>? _commitThenThrow;

    /// <summary>The next write matching <paramref name="condition"/> is recorded, and then reported as failed (a timeout after commit).</summary>
    public void CommitThenThrowNextWrite(Func<AssistantSessionRecordWrite, bool> condition) => Volatile.Write(ref _commitThenThrow, condition);

    /// <summary>The next <paramref name="count"/> writes matching <paramref name="condition"/> throw and record nothing.</summary>
    public void FailNextWrites(Func<AssistantSessionRecordWrite, bool> condition, int count)
    {
        Volatile.Write(ref _failures, count);
        Volatile.Write(ref _failWrite, condition);
    }

    /// <summary>The next ownership acquisition throws.</summary>
    public void FailNextAcquire() => Volatile.Write(ref _failAcquire, 1);

    private int _failLoad;

    /// <summary>The next load throws, as an unavailable store would.</summary>
    public void FailNextLoad() => Volatile.Write(ref _failLoad, 1);

    private (Func<AssistantSessionRecordWrite, bool> Condition, AssistantSessionRecordOutcome Outcome)? _refuseWrite;
    private (TaskCompletionSource Entered, TaskCompletionSource Release)? _holdAcquire;

    /// <summary>The next write matching <paramref name="condition"/> answers <paramref name="outcome"/> and records nothing.</summary>
    public void RefuseNextWrite(Func<AssistantSessionRecordWrite, bool> condition, AssistantSessionRecordOutcome outcome)
    {
        lock (this) _refuseWrite = (condition, outcome);
    }

    /// <summary>Holds the next ownership acquisition at a barrier until released.</summary>
    public (TaskCompletionSource Entered, TaskCompletionSource Release) HoldNextAcquire()
    {
        var hold = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        lock (this) _holdAcquire = hold;
        return hold;
    }

    public async Task<AssistantSessionRecordResult> WriteAsync(AssistantSessionRecordWrite write, CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _commitThenThrow) is { } committing && committing(write) && Interlocked.CompareExchange(ref _commitThenThrow, null, committing) == committing)
        {
            await inner.WriteAsync(write, cancellationToken);
            throw new TimeoutException("The record store timed out after committing this write.");
        }
        lock (this)
            if (_refuseWrite is { } refuse && refuse.Condition(write))
            {
                _refuseWrite = null;
                return new AssistantSessionRecordResult(refuse.Outcome);
            }
        if (Volatile.Read(ref _failWrite) is { } condition && condition(write) && Interlocked.Decrement(ref _failures) >= 0)
        {
            if (Volatile.Read(ref _failures) <= 0) Interlocked.CompareExchange(ref _failWrite, null, condition);
            throw new InvalidOperationException("The record store is unavailable for this write.");
        }
        return await inner.WriteAsync(write, cancellationToken);
    }

    public async Task<AssistantSessionRecordResult> AcquireOwnershipAsync(string sessionId, string ownerToken, CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _failAcquire, 0) == 1) throw new InvalidOperationException("The record store is unavailable for this read.");
        (TaskCompletionSource Entered, TaskCompletionSource Release)? hold;
        lock (this)
        {
            hold = _holdAcquire;
            _holdAcquire = null;
        }
        if (hold is { } held)
        {
            held.Entered.TrySetResult();
            await held.Release.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
        return await inner.AcquireOwnershipAsync(sessionId, ownerToken, cancellationToken);
    }

    public Task<AssistantSessionRecordResult> CreateAsync(AssistantSessionRecord record, string ownerToken, CancellationToken cancellationToken = default)
        => inner.CreateAsync(record, ownerToken, cancellationToken);
    public Task<AssistantSessionRecord?> LoadAsync(string sessionId, CancellationToken cancellationToken = default)
        => Interlocked.Exchange(ref _failLoad, 0) == 1 ? throw new InvalidOperationException("The record store is unavailable for this read.")
            : inner.LoadAsync(sessionId, cancellationToken);
    public Task ReleaseOwnershipAsync(string sessionId, AssistantSessionFence fence, CancellationToken cancellationToken = default)
        => inner.ReleaseOwnershipAsync(sessionId, fence, cancellationToken);
    public Task<string?> FindProposalSessionAsync(string proposalId, CancellationToken cancellationToken = default)
        => inner.FindProposalSessionAsync(proposalId, cancellationToken);
    public Task<AssistantSessionSummaryPage> ListOwnedAsync(AssistantSessionOwnerQuery query, CancellationToken cancellationToken = default)
        => inner.ListOwnedAsync(query, cancellationToken);
    public Task<AssistantSessionOwner?> FindOwnerAsync(string sessionId, CancellationToken cancellationToken = default) => inner.FindOwnerAsync(sessionId, cancellationToken);
}

/// <summary>Forwards to the host's audit store; the next record of one kind can be made to fail before it is recorded.</summary>
internal sealed class FailOnceAuditSink : IAssistantAuditSink
{
    private IAssistantAuditSink _inner = null!;
    private AssistantAuditEventKind? _fail;

    public FailOnceAuditSink Bind(IAssistantAuditSink inner)
    {
        _inner = inner;
        return this;
    }

    public void FailNext(AssistantAuditEventKind kind)
    {
        lock (this) _fail = kind;
    }

    public Task EmitAsync(AssistantAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        lock (this)
            if (_fail == auditEvent.Kind)
            {
                _fail = null;
                throw new InvalidOperationException("The audit sink is unavailable.");
            }
        return _inner.EmitAsync(auditEvent, cancellationToken);
    }
}
