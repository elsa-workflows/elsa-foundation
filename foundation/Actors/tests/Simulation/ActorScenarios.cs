namespace Elsa.Actors.Simulation;

/// <summary>Actor checks the composed simulation runner can invoke without access to the worker.</summary>
public static class ActorScenarios
{
    public static int DefaultPartitions => VirtualPartitions.Provisional;
    public static string Describe(object? value) => Wire.Describe(value);

    public static Task BacklogStore(Action<bool, string> check) => BacklogStoreChecks.Run(check);
    public static Task BacklogWorker(Action<bool, string> check) => BacklogWorkerChecks.Run(check);
    public static Task CommitClock(Action<bool, string> check) => CommitClockChecks.Run(check);
    public static Task DelayedDelete(Action<bool, string> check) => DelayedDeleteChecks.Run(check);
    public static Task EventByteBudget(Action<bool, string> check) => EventByteBudgetChecks.Run(check);
    public static Task PagedPublication(Action<bool, string> check) => FoundationEventSendChecks.CheckPagedPublication(check);
    public static Task FoundationMigrationDispatch(Action<bool, string> check) => FoundationMigrationDispatchChecks.Run(check);
    public static Task FoundationTenant(Action<bool, string> check) => FoundationTenantChecks.Run(check);
    public static Task HeldJobResult(Action<bool, string> check, SimulationFlaw flaws) => HeldJobResultChecks.Run(check, (Flaw)flaws);
    public static Task<int> HostDrain() => HostDrainChecks.RunAsync();
    public static Task<int> HostJobDrain() => HostJobDrainChecks.RunAsync();
    public static Task<int> HostT12(SimulationFlaw flaws) => HostT12Checks.RunAsync((Flaw)flaws);
    public static Task InlineEphemeral(Action<bool, string> check, SimulationFlaw flaws) => InlineEphemeralChecks.Run(check, (Flaw)flaws);
    public static Task JobResultSize(Action<bool, string> check, SimulationFlaw flaws, Func<string, object> nativeResult) => JobResultSizeChecks.Run(check, (Flaw)flaws, nativeResult);
    public static Task<int> Lease(SimulationFlaw flaws, Func<Action<bool, string>, Task> nativeChecks,
        Func<Action<bool, string>, Task> recoveryTimers, Func<Action<bool, string>, Task> cascadePages,
        Func<Action<bool, string>, Task> contributions) => LeaseChecks.Run((Flaw)flaws, nativeChecks, recoveryTimers, cascadePages, contributions);
    public static Task MetadataEnvelope(Action<bool, string> check) => MetadataEnvelopeChecks.Run(check);
    public static Task ParkCachedRelease(Action<bool, string> check) => ParkCachedReleaseChecks.Run(check);
    public static Task ParkCohortTuple(Action<bool, string> check) => ParkCohortTupleChecks.Run(check);
    public static Task ParkCoverageBudget(Action<bool, string> check) => ParkCoverageBudgetChecks.Run(check);
    public static Task ParkDelete(Action<bool, string> check) => ParkDeleteChecks.Run(check);
    public static Task ParkDrainCascade(Action<bool, string> check) => ParkDrainCascadeChecks.Run(check);
    public static Task ControlIdentities(Action<bool, string> check) => ParkHandoffCreditChecks.CheckControlIdentities(check);
    public static Task ParkHandoffCredit(Action<bool, string> check) => ParkHandoffCreditChecks.Run(check);
    public static Task InvalidTimerRecoveryPlan(Action<bool, string> check) => ParkKeptChecks.CheckInvalidTimerRecoveryPlan(check);
    public static Task RecoverArrivals(Action<bool, string> check) => ParkKeptChecks.CheckRecoverArrivals(check);
    public static Task RecoverJobResult(Action<bool, string> check) => ParkKeptChecks.CheckRecoverJobResult(check);
    public static Task RecoverKeptEvents(Action<bool, string> check) => ParkKeptChecks.CheckRecoverKeptEvents(check);
    public static Task ParkKept(Action<bool, string> check) => ParkKeptChecks.Run(check);
    public static Task ParkLargeDrain(Action<bool, string> check) => ParkLargeDrainChecks.Run(check);
    public static Task<int> RunParkOperatorDemo() => ParkOperatorDemo.RunAsync();
    public static Task ParkPageBounds(Action<bool, string> check) => ParkPageBoundsChecks.Run(check);
    public static Task ParkRetry(Action<bool, string> check) => ParkRetryChecks.Run(check);
    public static Task ParkRotatingWait() => ParkRotatingWaitChecks.Run();
    public static Task PassTurnBudget(Action<bool, string> check) => PassTurnBudgetChecks.Run(check);
    public static int Placement(SimulationFlaw flaws) => PlacementChecks.Run((Flaw)flaws);
    public static Task PrivateKinds(Action<bool, string> check) => PrivateKindsChecks.Run(check);
    public static Task PublicOwner(Action<bool, string> check, SimulationFlaw flaws) => PublicOwnerChecks.Run(check, (Flaw)flaws);
    public static Task RetirementCascade(Action<bool, string> check) => RetirementCascadeChecks.Run(check);
    public static Task SameTurnWithdrawal(Action<bool, string> check) => SameTurnWithdrawalChecks.Run(check);
    public static Task ScopeAge(Action<bool, string> check) => ScopeAgeChecks.Run(check);
    public static Task SequentialCascade(Action<bool, string> check) => SequentialCascadeChecks.Run(check);
    public static Task ShortWait(Action<bool, string> check) => ShortWaitChecks.Run(check);
    public static Task StartBrake(Action<bool, string> check) => StartBrakeChecks.Run(check);
    public static Task TenantPass(Action<bool, string> check) => TenantPassChecks.Run(check);

    // What it costs to recover the messages a dead owner held: commits until idle, for trial groups of different sizes.
    public static int Backlog(int messages)
    {
        foreach (var group in new[] { 1, 8, 64 })
        {
            var time = 1_000_000L;
            var store = new InMemoryStore(1, () => time);
            var commits = 0;
            var counting = new CountingStore(store, () => commits++);
            var options = new WorkerOptions { TrialGroup = group, MaxAttempts = 10, Monotonic = () => time };
            var first = new Worker("first", 0, counting, new WorkflowInstance([new Counter()]), options);
            new DurableHost([first]).ActivateAsync(0).AsTask().Wait();
            for (var i = 0; i < messages; i++) store.AddAsync(new Message("x" + i, InstanceRef.In(0, "c" + i), "add", Json.Write(new Add("t" + i)), Start: Counter.Spec)).AsTask().Wait();
            first.PollAsync().Wait();
            first.FlushAsync().Wait();      // marked, and then the owner dies with all of them in memory
            time += 60_000;
            commits = 0;
            var second = new Worker("second", 0, counting, new WorkflowInstance([new Counter()]), options);
            new DurableHost([second]).ActivateAsync(0).AsTask().Wait();
            while (store.Messages.Count > 0)
            {
                second.PollAsync().Wait();
                second.LoadAsync().Wait();
                foreach (var id in second.Ready.ToList()) second.RunTurn(id);
                second.FlushAsync().Wait();
            }
            Console.WriteLine($"{messages} messages held by a dead owner, trial group {group}: {commits} commits to recover them");
        }
        return 0;
    }

    // The node lease's mutations (NL-2, NL-3, NL-5, NL-8, NL-10), each caught by a node-lease witness of --lease-check.
    public static async Task<int> NodeLeaseMutations()
    {
        Flaw[] mutations = [Flaw.TakeIgnoresNodeLease, Flaw.HeartbeatIgnoresAnswer, Flaw.PlainReadEmptyFence, Flaw.KeepUnheldRows, Flaw.ReleaseDuringTake,
            Flaw.RenewRegardlessOfPasses, Flaw.TakeRenewsWedgedHost];
        var missed = 0;
        foreach (var mutation in mutations)
        {
            List<string> failed = [];
            NodeLeaseChecks.Flaws = mutation;
            try { await NodeLeaseChecks.Run((ok, name) => { if (!ok) failed.Add(name); }); }
            catch (Exception e) { failed.Clear(); Console.WriteLine($"  {mutation}: the witnesses threw {e.GetType().Name}: no catch"); }
            finally { NodeLeaseChecks.Flaws = Flaw.None; }
            if (failed.Count == 0) missed++;
            Console.WriteLine(failed.Count > 0 ? $"{mutation}: CAUGHT by {failed.Count} node-lease witness(es): {failed[0]}" : $"{mutation}: NOT CAUGHT by the node-lease witnesses");
        }
        return missed;
    }
}
