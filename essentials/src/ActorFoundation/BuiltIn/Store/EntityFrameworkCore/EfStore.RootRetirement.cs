using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Contract = Kernel.Foundation.Contracts;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal async Task<bool> HasCommittedRootRetirementAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginReadAsync(db, token);
        await using var engine = dialect.Open(db);
        // The last rows of a deleted workflow go after a while.
        return await engine.Set<RootBirthEntity>().Where(birth => birth.Reference == reference)
            .Select(birth => (bool?)(birth.Tenant == tenant && engine.Set<StoredActor>().Any(row => row.Id == birth.Actor && row.Retired)))
            .SingleOrDefaultAsync(token) ?? true;
    }

    // Holds the store's format for the whole operation.
    internal static async ValueTask<IDbContextTransaction?> BeginPinnedRootOperationAsync(KernelDb db, CancellationToken token,
        bool genericPlans = false)
    {
        if (db.Database.IsSqlite())
        {
            await RequireSqliteOperationalFormatAsync(db, token);
            return null;
        }
        if (!db.HoldsRoots) return null;
        var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await RootAdmissionStatements.For(db).LockFormatAsync(db, token, genericPlans);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    internal sealed record LiveCompoundRoot(long Revision, bool Suspended, string Jobs, long? NextJobGeneration, string Header, string? Fault);

    /// <summary>Refuses to end and delete a workflow that started a job after it was asked to. The workflow itself does not change.</summary>
    internal sealed record LiveCompoundRefusal(WorkerRoot Root, LiveCompoundRoot Current, Message Command, FoundationSelfIssuer? Issue, bool Withheld)
        : QualifiedRootCheckpoint(0)
    {
        internal override Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token) => CommandRefusalWriter.TrySaveAsync(db, this, token);
    }

    private static Task<LiveCompoundRoot?> ReadLiveCompoundRootAsync(ActorFoundationDbContext engine, WorkerRoot root, CancellationToken token) =>
        engine.Set<StoredActor>().Where(row => row.Id == root.Actor && row.Partition == root.Partition && row.Tenant == root.Tenant &&
                row.Reference == root.Reference && row.Status == (int)InstanceStatus.Running && !row.Retired && row.Jobs != null && row.ParkAt == null)
            .Select(row => new LiveCompoundRoot(row.Revision, row.Suspended, row.Jobs!, row.NextJobGeneration, row.Header!, row.Fault))
            .SingleOrDefaultAsync(token);

    private async Task<LiveCompoundRefusal?> PrepareLiveCompoundRefusalAsync(WorkerRoot root, InboxKey key,
        Message? held, CancellationToken token)
    {
        if (held is not null && held.Operator?.RootThenDelete != true) return null;
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginReadAsync(db, token);
        await using var engine = dialect.Open(db);
        var row = await engine.Set<StoredMessage>().AsNoTracking().SingleOrDefaultAsync(message => message.Partition == root.Partition &&
            message.Target == root.Actor && message.InboxScope == InboxKey.FoundationOccurrenceScope && message.Id == key.Id && !message.Done &&
            message.Kind == Kinds.Terminate, token);
        if (row is null || DecodeRootInput(db, WorkflowInbox.ToKernel(row), root.Reference, issue: null) is not
            { Operator: { RootThenDelete: true, RootParkMark: null } } command ||
            (held is not null ? command != held : command.ReplyTo is not null)) return null;
        var current = await ReadLiveCompoundRootAsync(engine, root, token);
        if (current is null) return null;
        var header = DurableKeyJson.Read<RootHeader>(current.Header);
        var fault = current.Fault is not null ? DurableKeyJson.Read<string>(current.Fault) : null;
        return new(root, current, command, RootSelfIssuer, AuthoredWithholding(new(new(root.Reference), header.Model,
            root.Tenant, Contract.ActorStatus.Running, fault, null, null, header.TypeData,
            header.Labels.ToDictionary(StringComparer.Ordinal))));
    }

    /// <summary>Deletes a workflow. Its deletion takes <paramref name="Position"/> in the journal.</summary>
    internal sealed record RootRetirement(WorkerRoot Root, RootImage Current, Message Command, long Position = 0,
        bool WithheldInputs = false) : QualifiedRootCheckpoint(-1)
    {
        internal override Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken token) => DeletionWriter.TrySaveAsync(db, this, token);
    }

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
        var current = await ReadFirstRootAsync(root.Tenant, root.Reference, token);
        if (command.Operator!.RootParkFacts is { } facts)
        {
            // A Terminate-then-delete, or a Delete, that names the parked root's Park, whose kept rows fit this commit.
            if (stamp is not null || command.Operator is not { RootParkMark: { } mark, RootParkWindow: >= 0 } ||
                facts.Mark != mark || facts.Outstanding || facts.Residue && !command.Operator.RootParkClear || !facts.Page.Fits || facts.Clearing != (command.Operator.RootParkClear ? command.Id : null) ||
                command.Operator.RootParkClear && command.ReplyTo is not null)
                throw RootShape();
            if (current is not { Status: InstanceStatus.Faulted, TerminalRevision: null, TerminalAt: null } || current.Revision != turn.Expected ||
                facts.Revision != turn.Expected) return null;
            if (marker != CreationProtocol.Retire(WorkerRow(root, current) with { Status = termination ? InstanceStatus.Cancelled : current.Status }))
                throw RootShape();
            return new(new TurnCommit(root.Actor, null, null, [], [], [], [], [], turn.Journal),
                new RootRetirement(root, current, WithoutParkFacts(command)));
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
            WithheldInputs: current.Status == InstanceStatus.Running && AuthoredWithholding(root, current)));
    }
}
