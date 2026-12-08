using Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RetentionAdmissionPolicy(ActorRetentionPolicy Policy, string? EncodedType, long AsOf)
    {
        internal bool Allows(string? header, InstanceStatus status, long endedAt) =>
            EncodedType is not null && header is not null &&
            Elapsed(RetentionMillis.From(Policy.Windows), status, endedAt, AsOf) &&
            EncodedType == EncodeRetentionActorType(DurableKeyJson.Read<RootHeader>(header).Model);
    }

    internal sealed record RetentionAdmissionTarget(string? Header, InstanceStatus Status);

    internal static Task<RetentionAdmissionPolicy> ReadRetentionAdmissionPolicyAsync(KernelDb db, string tenant,
        long? marker, long? now, CancellationToken token) =>
        RetentionStatements.For(db).ReadAdmissionPolicyAsync(db, tenant, marker, now, token);

    private static bool Elapsed(RetentionMillis windows, InstanceStatus status, long endedAt, long asOf)
    {
        var window = status switch
        {
            InstanceStatus.Finished => windows.Finished,
            InstanceStatus.Cancelled => windows.Cancelled,
            InstanceStatus.Faulted => windows.Faulted,
            _ => null
        };
        return endedAt > 0 && window is { } finite && endedAt <= asOf - finite;
    }

    private static async ValueTask<(CommitBatch Batch, QualifiedRootCheckpoint? Root, IReadOnlySet<string>? Refusals)> BindRetentionPoliciesAsync(
        KernelDb db, CommitBatch batch, QualifiedRootCheckpoint? root, uint? marker, CancellationToken token)
    {
        if (!db.UsesRootRetentionPolicy || root is not RootCheckpoints checkpoints ||
            !checkpoints.Commands.Any(command => command is RootRetirement { IsRetentionDelete: true }))
            return (batch, root, null);

        // Lock policy before the fence or any projection write. Activation locks in the same order.
        var readPolicy = await RetentionStatements.For(db).OpenBatchAsync(db, marker, token);
        var policies = new Dictionary<(string Tenant, string Model), (RetentionMillis Windows, long AsOf)>();
        var commands = new List<QualifiedRootCheckpoint>(checkpoints.Commands.Count);
        var refused = new HashSet<string>(StringComparer.Ordinal);
        foreach (var command in checkpoints.Commands)
        {
            if (command is not RootRetirement { IsRetentionDelete: true } retirement)
            {
                commands.Add(command);
                continue;
            }

            var current = retirement.Current;
            var tenant = retirement.Root.Tenant;
            var identity = (tenant, current.Model);
            if (!policies.TryGetValue(identity, out var policy))
            {
                policy = await readPolicy(tenant, EncodeRetentionActorType(current.Model));
                policies.Add(identity, policy);
            }
            var eligible = retirement.Park is null && current.TerminalAt is { } endedAt &&
                Elapsed(policy.Windows, current.Status, endedAt, policy.AsOf);
            if (!eligible) refused.Add(retirement.Root.Actor);
            commands.Add(retirement with { RetentionEligible = eligible, RetentionMarker = marker });
        }

        if (refused.Count == 0) return (batch, checkpoints with { Commands = commands }, null);
        batch = batch.WithoutActorJournals(refused);
        var positions = batch.Fenced.ToDictionary(fence => fence.Partition, fence => fence.Position);
        var journalPositions = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var turn in batch.Turns.Where(turn => turn.Journal is not null))
            journalPositions.Add(turn.Instance, ++positions[batch.PartitionOf(turn)]);
        for (var i = 0; i < commands.Count; i++)
            commands[i] = commands[i] switch
            {
                RootRetirement retirement => retirement with { Position = journalPositions.GetValueOrDefault(retirement.Root.Actor) },
                InlineRootCheckpoint promotion => promotion with { Position = journalPositions[promotion.Stage.Actor] },
                var command => command
            };
        return (batch, checkpoints with { Commands = commands }, refused);
    }
}
