using System.Collections.Concurrent;
using System.Diagnostics;
using Elsa.Workflows.Engine.Simulation;

if (args is ["--park-operator-demo"]) return await ParkOperatorDemo.RunAsync();

// Usage:
//   dotnet run -c Release --project engine/tests/Simulation -- --seeds 10000 [--from 1] [--actions 300] [--flaw Name[,Name]] [--count 1024|4096] [--digests file]
//   dotnet run -c Release --project engine/tests/Simulation -- --seed 42 [--actions 300] [--flaw Name] [--trace file]      replay one seed; prints a shrunk trace if it fails
//   dotnet run -c Release --project engine/tests/Simulation -- --mutations [--seeds 2000]                   break the engine on purpose and see who notices
//   dotnet run -c Release --project engine/tests/Simulation -- --node-lease-mutations                       the node lease's mutations, each against its witnesses

// A named mutation must select exactly its own bit. Aliases make unrelated controls run together.
var namedFlaws = Enum.GetNames<Flaw>().Where(name => name != nameof(Flaw.None)).ToArray();
foreach (var name in namedFlaws)
{
    var bit = unchecked((ulong)(long)Enum.Parse<Flaw>(name));
    if (bit == 0 || (bit & (bit - 1)) != 0)
        throw new InvalidOperationException($"Mutation {name} must have one nonzero bit");
}
var aliases = namedFlaws.GroupBy(name => Enum.Parse<Flaw>(name)).FirstOrDefault(group => group.Count() > 1);
if (aliases is not null) throw new InvalidOperationException($"Mutations share a bit: {string.Join(", ", aliases)}");
if (args.Contains("--check-flaws"))
{
    Console.WriteLine($"{namedFlaws.Length} named engine mutations have distinct individual bits");
    return 0;
}

string? Arg(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
var actions = int.Parse(Arg("--actions") ?? "300");
// The store's virtual partitions, a fence row and a journal each. A world places the first few of them.
var count = int.Parse(Arg("--count") ?? VirtualPartitions.Provisional.ToString(System.Globalization.CultureInfo.InvariantCulture));
Generator.Faults = double.Parse(Arg("--faults") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
var flaws = (Arg("--flaw") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Aggregate(Flaw.None, (all, name) => all | Enum.Parse<Flaw>(name, true));

NativeSwitch.On = args.Contains("--native");
NativeSwitch.Flaws = (Arg("--native-flaw") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Aggregate(Elsa.Workflows.Engine.Model.NativeFlaw.None, (all, name) => all | Enum.Parse<Elsa.Workflows.Engine.Model.NativeFlaw>(name, true));
if (args.Contains("--contract-http"))
    return await ContractHttpWorkload.Run(int.Parse(Arg("--seed") ?? Arg("--from") ?? "1"),
        Arg("--seed") is not null ? 1 : int.Parse(Arg("--seeds") ?? "100"), count, flaws);
if (args.Contains("--contract-evolution"))
    return await ContractActorWorkload.RunEvolution(int.Parse(Arg("--seed") ?? Arg("--from") ?? "1"),
        Arg("--seed") is not null ? 1 : int.Parse(Arg("--seeds") ?? "100"), count, flaws);
if (args.Contains("--contract-actors"))
    return await ContractActorWorkload.Run(int.Parse(Arg("--seed") ?? Arg("--from") ?? "1"),
        Arg("--seed") is not null ? 1 : int.Parse(Arg("--seeds") ?? "100"), actions, count, flaws);
if (args.Contains("--contract-native"))
    return await ContractNativeWorkload.Run(int.Parse(Arg("--seed") ?? Arg("--from") ?? "1"),
        Arg("--seed") is not null ? 1 : int.Parse(Arg("--seeds") ?? "100"), count, flaws, NativeSwitch.Flaws);
if (args.Contains("--schedule-check"))
{
    var failed = false;
    await ScheduleChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--label-check"))
{
    var failed = false;
    await LabelChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--native-tenant-effects-check"))
{
    var failed = false;
    await NativeTenantEffectChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--contract-events"))
    return await ContractEventWorkload.Run(int.Parse(Arg("--seed") ?? Arg("--from") ?? "1"),
        Arg("--seed") is not null ? 1 : int.Parse(Arg("--seeds") ?? "100"), count, flaws);
if (args.Contains("--contract"))
    return await ContractWorkload.Run(int.Parse(Arg("--seed") ?? Arg("--from") ?? "1"),
        Arg("--seed") is not null ? 1 : int.Parse(Arg("--seeds") ?? "100"), actions, count, flaws);
if (args.Contains("--commit-clock-check"))
{
    var failed = false;
    await CommitClockChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--short-wait-check"))
{
    var failed = false;
    await ShortWaitChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--inline-ephemeral-check"))
{
    var failed = false;
    await InlineEphemeralChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; }, flaws);
    return failed ? 1 : 0;
}
if (args.Contains("--job-result-size-check"))
{
    var failed = false;
    await JobResultSizeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; }, flaws);
    return failed ? 1 : 0;
}
if (args.Contains("--held-job-result-check"))
{
    var failed = false;
    await HeldJobResultChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; }, flaws);
    return failed ? 1 : 0;
}
if (args.Contains("--park-control-identity-check"))
{
    var failed = false;
    await ParkHandoffCreditChecks.CheckControlIdentities((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-rotating-waits-check"))
{
    await ParkRotatingWaitChecks.Run();
    return 0;
}
if (args.Contains("--park-coverage-budget-check"))
{
    var failed = false;
    await ParkCoverageBudgetChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-page-bounds-check"))
{
    var failed = false;
    await ParkPageBoundsChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-large-drain-check"))
{
    var failed = false;
    await ParkLargeDrainChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-cached-release-check"))
{
    var failed = false;
    await ParkCachedReleaseChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-kept-check"))
{
    var failed = false;
    await ParkKeptChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-recovery-check"))
{
    var failed = false;
    await ParkKeptChecks.CheckRecoverArrivals((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-retry-check"))
{
    var failed = false;
    await ParkRetryChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-recovery-native-check"))
{
    var failed = false;
    await ContractNativeChecks.CheckRecoveryTimers((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    await ParkKeptChecks.CheckInvalidTimerRecoveryPlan((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-recovery-kept-event-check"))
{
    var failed = false;
    await ParkKeptChecks.CheckRecoverKeptEvents((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-recovery-subscription-check"))
{
    var failed = false;
    await ContractNativeChecks.CheckRecoveredSubscription((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-recovery-job-check"))
{
    var failed = false;
    await ParkKeptChecks.CheckRecoverJobResult((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--private-kinds-check"))
{
    var failed = false;
    await PrivateKindsChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--sequential-cascade-check"))
{
    var failed = false;
    await SequentialCascadeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--public-http-edge-check"))
{
    try { return await NativeHttpEdgeChecks.RunAsync(flaws); }
    catch (InvalidOperationException error)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
}
if (args.Contains("--public-http-remote-check"))
{
    try { return await NativeHttpEdgeChecks.RunRemoteAsync(flaws); }
    catch (InvalidOperationException error)
    {
        Console.Error.WriteLine(error.Message);
        return 1;
    }
}
if (args is ["--native-version-terminate-check"])
{
    var failed = false;
    await NativeVersionTerminateChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args is ["--native-terminal-envelope-check"])
{
    var failed = false;
    await NativeTerminalEnvelopeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--native-detached-handles-check"))
{
    var failed = false;
    await NativeDetachedHandleChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--cascade-pages-check"))
{
    var failed = false;
    await CascadePageChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-cohort-tuple-check"))
{
    var failed = false;
    await ParkCohortTupleChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--tenant-pass-check"))
{
    var failed = false;
    await TenantPassChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--scope-age-check"))
{
    var failed = false;
    await ScopeAgeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--backlog-worker-check"))
{
    var failed = false;
    await BacklogWorkerChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--start-brake-check"))
{
    var failed = false;
    await StartBrakeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--backlog-store-check"))
{
    var failed = false;
    await BacklogStoreChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--pass-turn-budget-check"))
{
    var failed = false;
    await PassTurnBudgetChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-handoff-credit-check"))
{
    var failed = false;
    await ParkHandoffCreditChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-drain-cascade-check"))
{
    var failed = false;
    await ParkDrainCascadeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--foundation-value-check"))
{
    var failed = false;
    await FoundationValueChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--delayed-delete-check"))
{
    var failed = false;
    await DelayedDeleteChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--park-delete-check"))
{
    var failed = false;
    await ParkDeleteChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--retirement-cascade-check"))
{
    var failed = false;
    await RetirementCascadeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--same-turn-withdrawal-check"))
{
    var failed = false;
    await SameTurnWithdrawalChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--metadata-envelope-check"))
{
    var failed = false;
    await MetadataEnvelopeChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--event-byte-budget-check"))
{
    var failed = false;
    await EventByteBudgetChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--broadcast-cardinality-check"))
{
    var failed = false;
    await EventIdentityChecks.CheckLargeBroadcast((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--event-identity-check"))
{
    var failed = false;
    await EventIdentityChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--paged-publication-check"))
{
    var failed = false;
    await FoundationEventSendChecks.CheckPagedPublication((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}

if (args.Contains("--contract-jobs"))
    return await ContractActorWorkload.RunJobTree(int.Parse(Arg("--seed") ?? Arg("--from") ?? "1"),
        Arg("--seed") is not null ? 1 : int.Parse(Arg("--seeds") ?? "100"), count, flaws, args.Contains("--tree-stall"));
if (args.Contains("--foundation-tenant-check"))
{
    var failed = false;
    await FoundationTenantChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--host-job-drain-check"))
    return await HostJobDrainChecks.RunAsync();
if (args.Contains("--host-drain-check"))
    return await HostDrainChecks.RunAsync();
if (args.Contains("--host-t12-check"))
    return await HostT12Checks.RunAsync(flaws);
if (args.Contains("--foundation-migration-dispatch-check"))
{
    var failed = false;
    await FoundationMigrationDispatchChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Any(argument => argument is "--migration-plan-dispatch" or "--native-migration-validation" or
    "--native-migration-apply" or "--migration-plan-actor" or "--migration-plan-runner" or "--migration-plan-reads"))
{
    Console.Error.WriteLine("Run this check with engine/tests/Model/Migration/Checks.");
    return 2;
}

if (args.Contains("--native-direct-preview-check"))
{
    var failed = false;
    await DirectApprovalPreviewChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; });
    return failed ? 1 : 0;
}
if (args.Contains("--public-owner-check"))
{
    var failed = false;
    await PublicOwnerChecks.Run((ok, name) => { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; }, flaws);
    return failed ? 1 : 0;
}

if (args.Contains("--digest-check")) return DigestCheck();
if (args.Contains("--lease-check")) return await LeaseChecks.Run(flaws);
if (args.Contains("--job-trial-check")) return await ContractActorWorkload.RunJobTrialChecks(count, flaws);
if (args.Contains("--landed-check")) return LandedChecks.Run();
if (args.Contains("--placement-check")) return PlacementChecks.Run(flaws);
if (args.Contains("--native-mutations")) return NativeMutations(int.Parse(Arg("--seeds") ?? "2000"));
if (args.Contains("--mutations")) return Mutations(int.Parse(Arg("--seeds") ?? "2000"));
if (args.Contains("--node-lease-mutations")) return await NodeLeaseMutations();
if (Arg("--backlog") is { } backlog) return Backlog(int.Parse(backlog));
if (Arg("--seed") is { } one) return Replay(int.Parse(one), flaws) ? 0 : 1;
return Sweep(int.Parse(Arg("--from") ?? "1"), int.Parse(Arg("--seeds") ?? "10000"), flaws) ? 0 : 1;

// Every fifth seed tries suspects in groups of four that halve, with a threshold to match; the others one at a time.
// Every third seed is a rolling upgrade: counters start at state version 1 and each node moves to 2 when it restarts.
// The store has `count` virtual partitions, and the world places four of them on its two or three nodes. Each
// node runs one worker for its owned set, through DurableHost.ForNode; every seventh seed runs a worker per partition
// instead, the host of a store without owned sets, so both shapes stay under the mutations.
Config ConfigOf(int seed, Flaw flaws) => (flaws.HasFlag(Flaw.StableNodeName) ? new(1, Placed, flaws) : seed % 5 == 0 ? new(2 + seed % 2, Placed, flaws, Attempts: 5, Group: 4) : new Config(2 + seed % 2, Placed, flaws))
    with
    {
        Upgrade = seed % 3 == 0, Count = count, Set = seed % 7 != 0,
        CreateWorkload = NativeSwitch.On ? NativeWorkload.Create(NativeSwitch.Flaws) : null
    };

// A run that is given a digest adds to it what it did. A mutation run gives none: it only asks whether a check fails.
(string? Violation, List<Act> Acts) Run(int seed, Flaw flaws, int? length = null, RunDigest? digest = null)
{
    var world = new World(ConfigOf(seed, flaws)) { Log = digest is null ? null : digest.Add };
    var generator = new Generator(seed, world);
    var acts = new List<Act>();
    string? violation = null;
    while (violation is null && acts.Count < (length ?? actions))
    {
        var act = generator.Next();
        if (world.Apply(act) is not { } outcome) continue;     // not enabled now: choose again
        acts.Add(act);
        digest?.Add($"{act} => {outcome}");
        generator.Applied(act);
        violation = world.Check();
    }
    violation ??= world.Settle();
    digest?.AddEnd(world, violation);
    return (violation, acts);
}

// The digest's rules. A run repeated gives the same digest. An engine that behaves differently gives another one where
// no invariant breaks and the totals are the same, also on a seed whose acts stay the same. And each part counts by
// itself: a store call that changes no row, and a row that no call wrote.
int DigestCheck()
{
    var failed = false;
    void Check(bool ok, string name) { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); failed |= !ok; }
    (string? Violation, List<Act> Acts, string Digest) Digested(int seed, Flaw flaws)
    {
        var digest = new RunDigest();
        var (violation, acts) = Run(seed, flaws, digest: digest);
        return (violation, acts, digest.Close());
    }
    var seeds = Enumerable.Range(1, 20).ToList();
    var first = seeds.Select(seed => Digested(seed, Flaw.None)).ToList();
    var again = seeds.Select(seed => Digested(seed, Flaw.None)).ToList();
    Check(first.All(run => run.Violation is null), "no invariant breaks in these runs");
    Check(first.Zip(again).All(pair => pair.First.Digest == pair.Second.Digest), "a seed run twice gives the same digest");
    Check(first.Select(run => run.Digest).Distinct().Count() == seeds.Count, "every seed has its own digest");

    // Only the seeds on which the mutation breaks no invariant count: there the totals of both engines are the same.
    var silent = first.Zip(seeds.Select(seed => Digested(seed, DigestWitness))).Where(pair => pair.Second.Violation is null).ToList();
    var differ = silent.Count(pair => pair.First.Digest != pair.Second.Digest);
    Check(differ > 0, $"an engine with {DigestWitness} gives another digest on {differ} of the {silent.Count} seeds where no check fails");
    var sameActs = silent.Where(pair => pair.First.Acts.Select(act => act.ToString()).SequenceEqual(pair.Second.Acts.Select(act => act.ToString()))).ToList();
    var seen = sameActs.Count(pair => pair.First.Digest != pair.Second.Digest);
    Check(seen > 0, $"and on {seen} of the {sameActs.Count} seeds whose acts are the same");

    string After(Action<World> change)
    {
        var digest = new RunDigest();
        var world = new World(ConfigOf(1, Flaw.None)) { Log = digest.Add };
        change(world);
        digest.AddEnd(world, null);
        return digest.Close();
    }

    // Two retakes at the same store time can return different fences.
    static OwnedLease Retake(params PartitionFence[] fences) => new(fences, 8);
    static string RetakeDigest(OwnedLease result)
    {
        var digest = new RunDigest();
        digest.Add(Wire.Describe(result));
        return digest.Close();
    }
    var firstFence = new PartitionFence(2, 3, 4);
    var lastFence = new PartitionFence(5, 6, 7);
    var retaken = Retake(firstFence, lastFence);
    Check(Wire.Describe(retaken) == "taken [p2 e3 @4, p5 e6 @7] at 8", "a retake reports each returned fence and the store time");
    Check(Wire.Describe(Retake()) == "taken [] at 8", "a retake can return no partitions");
    var original = RetakeDigest(retaken);
    Check(original == RetakeDigest(retaken with { Taken = retaken.Taken.ToList() }), "the collection type does not affect a retake digest");
    Check(original != RetakeDigest(retaken with { Now = 9 }), "the retake time affects the digest");
    Check(original != RetakeDigest(Retake(lastFence, firstFence)), "retake order affects the digest");
    Check(original != RetakeDigest(Retake(firstFence)), "a missing fence affects the digest");
    Check(original != RetakeDigest(Retake(firstFence, lastFence with { Partition = 9 })), "a returned partition affects the digest");
    Check(original != RetakeDigest(Retake(firstFence, lastFence with { Epoch = 9 })), "a returned epoch affects the digest");
    Check(original != RetakeDigest(Retake(firstFence, lastFence with { Position = 9 })), "a returned position affects the digest");

    var untouched = After(_ => { });
    Check(untouched != After(world => world.Actors[0].Wire.ReleaseAsync(0, epoch: 99).AsTask().Wait()), "a store call that changes no row changes the digest");
    Check(untouched != After(world => world.Store.AddAsync(new Message("m", InstanceRef.In(0, "c"), "add")).AsTask().Wait()), "a row that no call wrote changes the digest");
    return failed ? 1 : 0;
}

// The same acts again, without the generator. Acts that are not enabled any more (because others were removed) are skipped.
static string? Again(Config config, List<Act> acts, Action<string>? log = null)
{
    var world = new World(config) { Log = log };
    var n = 0;
    foreach (var act in acts)
    {
        if (world.Apply(act) is not { } outcome) continue;
        log?.Invoke($"{++n,4}  {act}{(outcome == "" ? "" : "  =>  " + outcome)}");
        if (world.Check() is { } violation) return violation;
    }
    log?.Invoke("      (faults stop; the system runs until idle)");
    return world.Settle();
}

// Remove acts while the same invariant still breaks: chunks first, then one by one.
static List<Act> Shrink(Config config, List<Act> acts, string code)
{
    for (var size = Math.Max(1, acts.Count / 2); ; size /= 2)
    {
        for (var removed = true; removed;)
        {
            removed = false;
            for (var i = 0; i + size <= acts.Count;)
            {
                var fewer = acts.Take(i).Concat(acts.Skip(i + size)).ToList();
                if (Again(config, fewer)?.Split(' ')[0] == code) (acts, removed) = (fewer, true);
                else i += size;
            }
        }
        if (size == 1) return acts;
    }
}

bool Replay(int seed, Flaw flaws)
{
    // The lines behind the digest, to compare two versions of the engine on a seed whose digests differ.
    using var trace = Arg("--trace") is { } file ? new StreamWriter(file) : null;
    var digest = new RunDigest(trace);
    var (violation, acts) = Run(seed, flaws, digest: digest);
    if (violation is null)
    {
        Console.WriteLine($"seed {seed}: {acts.Count} actions, then idle: all invariants held; digest {digest.Close()}");
        return true;
    }
    Console.WriteLine($"seed {seed} (flaws: {flaws}) fails after {acts.Count} actions:\n  {violation}\n");
    var config = ConfigOf(seed, flaws);
    var small = Shrink(config, acts, violation.Split(' ')[0]);
    Console.WriteLine(config.Set
        ? $"shrunk to {small.Count} acts ({config.Nodes} nodes, {config.Partitions} of {config.Rows} virtual partitions; actor = node, one worker for its set, until a restart adds one):"
        : $"shrunk to {small.Count} acts ({config.Nodes} nodes, {config.Partitions} of {config.Rows} virtual partitions; actor = node * {config.Partitions} + partition until a restart adds one):");
    var again = Again(config, small, Console.WriteLine);
    Console.WriteLine($"\n  {again}");
    return false;
}

bool Sweep(int from, int seeds, Flaw flaws)
{
    var clock = Stopwatch.StartNew();
    var failures = new ConcurrentBag<(int Seed, string Violation)>();
    long acts = 0;
    var digests = new string[seeds];
    Parallel.For(from, from + seeds, seed =>
    {
        var digest = new RunDigest();
        var (violation, done) = Run(seed, flaws, digest: digest);
        Interlocked.Add(ref acts, done.Count);
        digests[seed - from] = digest.Close();
        if (violation is not null) failures.Add((seed, violation));
    });
    // One line per seed, so that diff names the seeds on which two versions of the engine differ.
    if (Arg("--digests") is { } file) File.WriteAllLines(file, digests.Select((digest, i) => $"{from + i} {digest}"));
    var all = new RunDigest();
    foreach (var digest in digests) all.Add(digest);
    Console.WriteLine($"{seeds} seeds from {from} at {count} virtual partitions, {acts} actions, {clock.Elapsed.TotalSeconds:F1} s, flaws: {flaws}: {failures.Count} failed; digest {all.Close()}; {World.Bystanders} innocent instances parked at the threshold"
        + (NativeSwitch.On ? $"; native: {NativeWorkload.NativeInstances} finished instances matched a run without faults, {NativeWorkload.NativeReruns} External effects ran again under the same committed attempt ({NativeWorkload.NativeRerunsFlagged} of them told that their turn may have run before), {NativeWorkload.NativeSameKeyReruns} outbound effects were sent again with the key of their first sending, {NativeWorkload.NativeReusedFrames} under a frame number another activation had sent under, {NativeWorkload.NativeRevisits} from a node that had sent before under another iteration path" : ""));
    if (args.Contains("--coverage")) Console.WriteLine("  coverage (seeds that reached the end): " + string.Join("; ", World.Seen.OrderBy(s => s.Key).Select(s => $"{s.Key}: {s.Value}")));
    foreach (var group in failures.GroupBy(f => f.Violation.Split(' ')[0]).OrderByDescending(g => g.Count()))
    {
        var first = group.MinBy(f => f.Seed);
        Console.WriteLine($"  {group.Key}: {group.Count()} seeds, first {first.Seed}: {first.Violation}");
    }
    return failures.IsEmpty;
}

// What it costs to recover the messages a dead owner held: commits until idle, for trial groups of different sizes.
int Backlog(int messages)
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

// The native model broken on purpose, one flaw at a time, with native instances in the mix.
int NativeMutations(int seeds)
{
    NativeSwitch.On = true;
    var missed = 0;
    foreach (var mutation in Enum.GetValues<Elsa.Workflows.Engine.Model.NativeFlaw>().Where(f => f != Elsa.Workflows.Engine.Model.NativeFlaw.None))
    {
        NativeSwitch.Flaws = mutation;
        var clock = Stopwatch.StartNew();
        (int Seed, string Violation)? caught = null;
        long acts = 0;
        // The old partition-lease schedule caught this at 3589. The node-lease nightly reaches 14396 unaided.
        const int witness = 14396;
        if (mutation == Elsa.Workflows.Engine.Model.NativeFlaw.FreshTurnSwapsLoopKeys && seeds < witness)
        {
            var (violation, done) = Run(witness, Flaw.None);
            acts += done.Count;
            if (violation is not null) caught = (witness, violation);
        }
        for (var from = 1; caught is null && from <= seeds; from += 64)
        {
            var found = new ConcurrentBag<(int Seed, string Violation)>();
            Parallel.For(from, Math.Min(from + 64, seeds + 1), seed =>
            {
                var (violation, done) = Run(seed, Flaw.None);
                Interlocked.Add(ref acts, done.Count);
                if (violation is not null) found.Add((seed, violation));
            });
            if (!found.IsEmpty) caught = found.MinBy(f => f.Seed);
        }
        // The graph engine's flaws must be caught by the check each is for, not by another first.
        var expected = NativeSwitch.ExpectedCheck.GetValueOrDefault(mutation);
        var wrong = caught is { } w && expected is not null && !w.Violation.StartsWith(expected + " ", StringComparison.Ordinal);
        if (caught is null || wrong) missed++;
        Console.WriteLine(caught is { } c
            ? $"{mutation}: CAUGHT at seed {c.Seed} after {acts} actions, {clock.ElapsedMilliseconds} ms: {c.Violation}{(wrong ? $" -- BY THE WRONG CHECK, expected {expected}" : "")}"
            : $"{mutation}: NOT CAUGHT in {seeds} seeds ({acts} actions, {clock.ElapsedMilliseconds} ms)");
    }
    return missed;
}

int Mutations(int seeds)
{
    Flaw[] mutations =
    [
        Flaw.FenceWithoutEpoch, Flaw.FenceWithoutPosition, Flaw.FenceWithoutPosition | Flaw.NoResetAfterFailedCommit, Flaw.CommitDespiteFence,
        Flaw.NoResetAfterFailedCommit, Flaw.DeliverBeforeCommit, Flaw.PollWithoutSkip, Flaw.KeepConsumedMessages, Flaw.DeleteWithoutCount,
        Flaw.DeleteWithoutCount | Flaw.PollWithoutSkip, Flaw.EveryTakeCounts,
        // behaviours of draft 1, or of a literal reading of draft 2
        Flaw.WallClockTimers, Flaw.DeleteOutsideCommands, Flaw.HandOverWhileBehind, Flaw.BumpAllInherited, Flaw.RunBeforeMark,
        Flaw.VolatileJobTicket, Flaw.PollRace, Flaw.MeetWithoutTicket,
        // The rule of each new piece
        Flaw.GreedyBalancer, Flaw.TrialPerPartition, Flaw.EmitBeforeCommit, Flaw.ReplyTwice, Flaw.NoDeadline, Flaw.DeliverWhileSuspended, Flaw.NoShelf, Flaw.SuspendDuringTrial, Flaw.TerminateRootOnly, Flaw.HoldLoses, Flaw.HoldKeepsTrial, Flaw.SkipUpgrade, Flaw.TurnNewerState, Flaw.RebindForgotten, Flaw.StartWithoutRead, Flaw.CancelKnownChildren, Flaw.EvictBusy, Flaw.DeleteLeavesJournal,
        // later flaws
        Flaw.KeepExpiredCallers, Flaw.ForgetShortWaits, Flaw.NoWriteFirst, Flaw.JobPoisonAsError,
        // The rules of a worker that owns a set, which the set worlds reach
        Flaw.FenceSubset, Flaw.SeenAtNodeEpoch, Flaw.SuspectAcrossPartitions, Flaw.ChildIssuerPerWorker, Flaw.TrialSparesOtherPartitions,
    ];
    var missed = 0;
    // A deploy in progress meets an older owner only now and then: this one runs 1,000 actions a seed.
    Flaw[] Longer = [Flaw.TurnNewerState];
    foreach (var mutation in mutations)
    {
        var clock = Stopwatch.StartNew();
        (int Seed, string Violation)? caught = null;
        long acts = 0;
        for (var from = 1; caught is null && from <= seeds; from += 64)
        {
            var found = new ConcurrentBag<(int Seed, string Violation)>();
            Parallel.For(from, Math.Min(from + 64, seeds + 1), seed =>
            {
                var (violation, done) = Run(seed, mutation, Longer.Contains(mutation) ? 1000 : null);
                Interlocked.Add(ref acts, done.Count);
                if (violation is not null) found.Add((seed, violation));
            });
            if (!found.IsEmpty) caught = found.MinBy(f => f.Seed);
        }
        if (caught is null) missed++;
        Console.WriteLine(caught is { } c
            ? $"{mutation}: CAUGHT at seed {c.Seed} after {acts} actions, {clock.ElapsedMilliseconds} ms: {c.Violation}"
            : $"{mutation}: NOT CAUGHT in {seeds} seeds ({acts} actions, {clock.ElapsedMilliseconds} ms)");
    }
    return missed;
}

// The node lease's mutations (NL-2, NL-3, NL-5, NL-8, NL-10), each caught by a node-lease witness of --lease-check.
async Task<int> NodeLeaseMutations()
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

partial class Program
{
    // The virtual partitions a world places: four, so a node of two or three holds several in its set.
    const int Placed = 4;
    // A rule of the worker that the first seeds do not need: without it they break no invariant, yet they run differently.
    const Flaw DigestWitness = Flaw.HandOverWhileBehind;
}
