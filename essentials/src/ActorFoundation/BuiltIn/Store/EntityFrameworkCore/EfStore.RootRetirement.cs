using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal async Task<bool> HasCommittedRootRetirementAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootRetirement) return false;
        await using var transaction = await BeginPinnedRootOperationAsync(db, token);
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM "FoundationRootBirths" b JOIN "Instances" i
                    ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."FoundationReference" = b."Reference" AND i."FoundationTenant" = b."Tenant"
                WHERE b."Tenant" = {tenant} AND b."Reference" = {reference}
                    AND i."Retired" AND i."FoundationTerminalRevision" IS NOT NULL AND i."FoundationTerminalAt" IS NOT NULL
            ) AS "Value"
            """).SingleAsync(token);
    }

    // Keep the marker lock and the pinned PostgreSQL namespace for the whole operation.
    internal static async ValueTask<IDbContextTransaction?> BeginPinnedRootOperationAsync(KernelDb db, CancellationToken token,
        bool genericPlans = false)
    {
        if (db.Database.IsSqlite())
        {
            await RequireSqliteOperationalFormatAsync(db, token);
            return null;
        }
        if (!db.RequiresPinnedRootNamespace) return null;
        var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await RootAdmissionStatements.For(db).PinNamespaceAsync(db, token, genericPlans: genericPlans);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private sealed record LiveCompoundRoot(long Revision, bool Suspended, string Jobs, long? NextJobGeneration, string Header, string? Fault);

    // A job registered after admission prevents compound retirement. Settle only its refused command while the
    // exact running checkpoint and its job pair remain at the same revision.
    private sealed record LiveCompoundRefusal(WorkerRoot Root, LiveCompoundRoot Current, Message Command, FoundationSelfIssuer? Issue, bool Withheld)
        : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token) =>
            db.UsesRootTerminateThenDelete && await ReadLiveCompoundRootAsync(db, Root, lockRow: true, token) == Current &&
            await SettleRootInputsAsync(db, Root.Reference, new(Root.Actor, 1), [Command.InboxKey], [Command],
                Issue, Current.Suspended || Withheld, token);
    }

    private static Task<LiveCompoundRoot?> ReadLiveCompoundRootAsync(KernelDb db, WorkerRoot root, bool lockRow, CancellationToken token)
    {
        FormattableString query = $"""
            SELECT i."Revision", i."Suspended", i."Jobs", i."NextJobGeneration", i."FoundationHeader" AS "Header", i."Fault"
            FROM "Instances" i JOIN "FoundationRootBirths" b
                ON b."Actor" = i."Id" AND b."Partition" = i."Partition" AND b."Creation" = 1
                AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference"
            WHERE i."Id" = {root.Actor} AND i."Partition" = {root.Partition}
                AND i."FoundationTenant" = {root.Tenant} AND i."FoundationReference" = {root.Reference}
                AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."Jobs" IS NOT NULL
                AND i."FoundationTerminalRevision" IS NULL AND i."FoundationTerminalAt" IS NULL
            """;
        var parked = db.UsesRootParkOpening ? """ AND i."FoundationParkAt" IS NULL""" : "";
        var writeLock = lockRow ? RootRetirementStatements.For(db).LiveRootLock : "";
        return db.Database.SqlQuery<LiveCompoundRoot>(FormattableStringFactory.Create(
            query.Format + parked + writeLock, query.GetArguments())).SingleOrDefaultAsync(token);
    }

    private async Task<LiveCompoundRefusal?> PrepareLiveCompoundRefusalAsync(WorkerRoot root, InboxKey key,
        Message? held, CancellationToken token)
    {
        if (held is not null && held.Operator?.RootThenDelete != true) return null;
        await using var db = create();
        if (!db.UsesRootTerminateThenDelete) return null;
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        var row = await db.Messages.AsNoTracking().SingleOrDefaultAsync(message => message.Partition == root.Partition &&
            message.Target == root.Actor && message.InboxScope == InboxKey.FoundationOccurrenceScope && message.Id == key.Id && !message.Done &&
            message.Kind == Kinds.Terminate, token);
        if (row is null || DecodeRootInput(db, row, root.Reference, issue: null) is not
            { Operator: { RootThenDelete: true, RootParkMark: null } } command ||
            (held is not null ? command != held : command.ReplyTo is not null)) return null;
        var current = await ReadLiveCompoundRootAsync(db, root, lockRow: false, token);
        if (current is null) return null;
        var header = DurableKeyJson.Read<RootHeader>(current.Header);
        var fault = db.UsesRootParkArrivals && current.Fault is not null ? DurableKeyJson.Read<string>(current.Fault) : null;
        return new(root, current, command, RootSelfIssuer, AuthoredWithholding(new(new(root.Reference), header.Model,
            root.Tenant, Contract.ActorStatus.Running, fault, null, null, header.TypeData,
            header.Labels.ToDictionary(StringComparer.Ordinal))));
    }

    // S5b-3a: a Terminate-then-delete of a parked root clears the Park's last kept rows, ends it Cancelled and retires it in
    // one commit: the Park mark, the open clearing (if any) and the kept set must be the ones the command was decided on.
    // S5b-3b: a Delete that names the Park retires it the same way, still Faulted; both write the terminal mark the
    // retirement marker's residue check reads.
    internal sealed record ParkedRetirement(FoundationParkMark Mark, string KeptDigest, string? Clearing, long Cleared, int Count);

    internal sealed record RootRetirement(WorkerRoot Root, RootImage Current, Message Command, long Position = 0, ParkedRetirement? Park = null,
        bool WithheldInputs = false, FoundationSelfIssuer? SelfIssuer = null)
        : QualifiedRootCheckpoint(-1)
    {
        internal bool? RetentionEligible { get; init; }
        internal long? RetentionMarker { get; init; }
        internal bool IsRetentionDelete => Command.Operator?.RetentionDelete == true;

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token)
        {
            var running = Current.Status == InstanceStatus.Running;
            if (!db.UsesRootRetirement || Position <= 0 && RetentionEligible != false || running && !db.UsesRootTerminateThenDelete ||
                IsRetentionDelete && (!db.UsesRootRetention || db.UsesRootRetentionPolicy &&
                    (RetentionEligible is null || !db.UsesSqliteRootRuntime && RetentionMarker is null)))
                return false;
            return await RootRetirementStatements.For(db).BindRetirementAsync(db, this, token);
        }
    }

    internal static Task<bool> HasRootRetirementInboxResidueAsync(KernelDb db, WorkerRoot root, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Messages" WHERE "Target" = {root.Actor} AND "Partition" = {root.Partition}
                AND NOT "Done" AND ("InboxScope" <> {InboxKey.FoundationOccurrenceScope} OR "KeepUntil" IS NULL OR "EventMatch" IS NOT NULL))
            AS "Value"
            """).SingleAsync(token);

    private async Task<PreparedRoot?> PrepareRootRetirementAsync(WorkerRoot root, TurnCommit turn, CancellationToken token)
    {
        var command = turn.FoundationRootOperator;
        var termination = command is { Kind: Kinds.Terminate, Operator.RootThenDelete: true };
        var stamp = command?.Operator?.QualifiedTerminal;
        // S5b-3b: a Delete names the root's terminal mark, or the Park of a parked root.
        if (turn.Row is not { Retired: true } marker || command is null ||
            (termination ? command.Operator!.DeleteTarget != root.Reference || stamp is not null
                : command.Kind != Kinds.Delete || (stamp is null) == (command.Operator?.RootParkMark is null)) ||
            command.Target.Id != root.Actor || command.TargetCreation != 1 || !root.Owns(command.InboxKey) ||
            !turn.Unsubscribe || turn.Journal != """["delete"]""" || turn.Done is not [var key] || key != command.InboxKey ||
            turn.Consumed.Count != 0 || turn.Sent.Count != 0 || turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 ||
            turn.Held is { Count: > 0 } || turn != new TurnCommit(turn.Instance, marker, turn.Expected, turn.Consumed, turn.Done,
                turn.Sent, turn.Subscribed, turn.Unsubscribed, turn.Journal, true, turn.Held, true)
                { FoundationRootOperator = command, FoundationRetainedResponse = termination ? turn.FoundationRetainedResponse : null })
            throw RootShape();

        await using var db = create();
        if (!db.UsesRootRetirement || termination && !db.UsesRootTerminateThenDelete) throw RootShape();
        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (command.Operator!.RootParkFacts is { } facts)
        {
            // A Terminate-then-delete, or a Delete, that names the parked root's Park, whose kept rows fit this commit.
            if (stamp is not null || !db.UsesRootParkedOperators || command.Operator is not { RootParkMark: { } mark, RootParkWindow: >= 0 } ||
                facts.Mark != mark || facts.Outstanding || facts.Residue && !command.Operator.RootParkClear || !facts.FitsPage || facts.Clearing != (command.Operator.RootParkClear ? command.Id : null) ||
                command.Operator.RootParkClear && command.ReplyTo is not null)
                throw RootShape();
            if (current is not { Status: InstanceStatus.Faulted, TerminalRevision: null, TerminalAt: null } || current.Revision != turn.Expected)
                return null;
            if (marker != CreationProtocol.Retire(WorkerRow(root, current) with { Status = termination ? InstanceStatus.Cancelled : current.Status }))
                throw RootShape();
            return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal), new RootRetirement(root, current,
                WithoutParkFacts(command)!, Park: new(mark, facts.KeptDigest, facts.Clearing, facts.Cleared, facts.Arrived + facts.Consumed)));
        }
        if (current is null || current.Revision != turn.Expected ||
            (current.Status == InstanceStatus.Running ? !termination || current.TerminalRevision is not null || current.TerminalAt is not null :
                current.TerminalRevision is null || current.TerminalAt is null ||
                stamp is not null && (current.TerminalRevision != stamp.Revision || current.TerminalAt != stamp.At)))
            return null;
        var previous = WorkerRow(root, current);
        var ended = previous.Status == InstanceStatus.Running ? previous with { Status = InstanceStatus.Cancelled } : previous;
        if (marker != CreationProtocol.Retire(ended))
            throw RootShape();

        return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal), new RootRetirement(root, current, command,
            WithheldInputs: current.Status == InstanceStatus.Running && AuthoredWithholding(root, current), SelfIssuer: RootSelfIssuer));
    }
}
