using System.Text;
using System.Text.Json;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    // The generic load treats every root state family as unknown and leaves its bytes intact.
    private const string StableBodyMarker = "wire";

    internal const int RootContentBytes = FoundationMetadataLimits.RootContentBytes;

    internal sealed record RootImage(CreationAddress Actor, string Model, string Definition, string TypeData,
        IReadOnlyDictionary<string, string> Labels, string? State, int StateVersion, long Revision)
    {
        internal string? Parent { get; init; }
        internal string? Children { get; init; }
        internal string? Fault { get; init; }
        internal long? ParkAt { get; init; }
        internal string? Jobs { get; init; }
        internal long? NextJobGeneration { get; init; }
        internal History History { get; init; }
        internal InstanceStatus Status { get; init; }
        internal bool Suspended { get; init; }
        internal long? TerminalRevision { get; init; }
        internal long? TerminalAt { get; init; }
    }

    internal sealed record RootHeader(string Model, string Definition, string TypeData, KeyValuePair<string, string>[] Labels, bool EscapedState);

    // DurableKeyJson writes JSON escapes of up to six bytes per admitted UTF-8 byte.
    // A tagged UTF-16 wire is smaller than that bound. Charge every label wrapper
    // as well as the two bounded label strings in each wrapper.
    private static readonly int RootVariableHeaderBytes = 6 * HeaderLimits.VariableHeaderReserve +
        DurableKeyJson.Write(Enumerable.Repeat(new KeyValuePair<string, string>("", ""), HeaderLimits.MaxLabels).ToArray()).Length - 2;

    internal static int RootTerminalHeaderBytes(string model, string definition) =>
        Encoding.UTF8.GetByteCount(DurableKeyJson.Write(new RootHeader(model, definition, "", [], false))) + RootVariableHeaderBytes;

    internal abstract record QualifiedRootCheckpoint(long JournalRevision)
    {
        internal virtual long RevisionFor(string actor) => JournalRevision;
        internal virtual bool WritesJournal(string actor) => false;
        internal virtual ValueTask CheckBeforeWriteAsync(ActorDb db, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        internal abstract Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken cancellationToken);
    }

    internal sealed record FirstRootCheckpoint(string Tenant, string Reference, Message Creator, InstanceRow Row, string Header,
        byte[]? Wire, long Growth) : QualifiedRootCheckpoint(Row.Revision)
    {
        internal RootChildEffects? ChildEffects { get; init; }
        internal TurnContributions? Contributions { get; init; }

        /// <summary>What the workflow keeps in place of the message that created it, when its first turn failed on that one.</summary>
        internal Message? KeptStart { get; init; }

        /// <summary>Whether the turn failed and the workflow waits for a recovery.</summary>
        internal bool Parks => Row.Fault is not null;

        internal override async ValueTask CheckBeforeWriteAsync(ActorDb db, CancellationToken cancellationToken)
        {
            var (_, state) = StoredState.EncodingParts(Row);
            var terminalHeader = Row.Status == InstanceStatus.Running
                ? RootTerminalHeaderBytes(Creator.Start!.Model, Creator.Start.Definition) : 0;
            var reserve = Math.Max(0, terminalHeader - Encoding.UTF8.GetByteCount(Header));
            var bytes = StableContentBytes(RootState.Prefix, state, Header, Wire, Row.Jobs, reserve, Row.Status == InstanceStatus.Running ? Growth : 0);
            if (bytes > RootContentBytes) throw new StoreException(Failure.Definite, RootContentFailure);
        }

        internal override Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken cancellationToken) =>
            FirstTurnWriter.TrySaveAsync(db, this, cancellationToken);

        internal bool MatchesCreator(Message admitted) =>
            admitted.Id == Creator.Id && admitted.Target == Creator.Target && admitted.InboxKey == Creator.InboxKey &&
            admitted.Start == Creator.Start && admitted.Payload == Creator.Payload && admitted.Due == Creator.Due &&
            admitted.KeepUntil == Creator.KeepUntil && admitted.ReplyTo == Creator.ReplyTo &&
            admitted.Sender == Creator.Sender && admitted.SenderCreation == Creator.SenderCreation;
    }

    /// <param name="row">The actor as its first turn leaves it. A fault in it means that the turn failed and the actor parks.</param>
    private PreparedRoot PrepareFirstRoot(WorkerRoot root, Message creator, PartitionFence fence, InstanceRow row, string journal)
    {
        if (row.FoundationDispatchHeader is not { } dispatch || creator.Start is not { Creation: { Generation: 1, Previous: 0 } } start ||
            creator.TargetCreation != 1 || creator.Kind != Kinds.Start || creator.Target.Partition != fence.Partition ||
            creator.InboxKey != new InboxKey("root:" + creator.Target.Id) || creator.Payload != start.Input ||
            (creator.BindFoundationChild ? creator.Sender is null || creator.SenderCreation != 1
                : start.Parent is not null || creator.Sender is not null || start.Creation.Intent != FoundationRootCreator.OperationDigest(creator.Id)))
            throw new ArgumentException("First root checkpoint requires the admitted exact creator.", nameof(creator));
        var state = row.FoundationNullState ? null : row.State;
        var (storedState, header) = EncodeRootContent(start.Model, start.Definition, state is not null ? StableBodyMarker : null, row.StateVersion,
            dispatch.Header.TypeData, dispatch.Header.Labels, journal);
        var wire = state is not null ? RootSelfContent.Encode(state) : null;
        // Model and definition are in the qualified header, including values that PostgreSQL text cannot carry.
        var stored = new InstanceRow(creator.Target.Id, "", "", row.Status, "null", row.Revision, null,
            Fault: row.Fault is null ? null : DurableKeyJson.Write(row.Fault), History: start.History, StateVersion: row.StateVersion, Jobs: row.Jobs).WithFoundationState(storedState)
            with { NextJobGeneration = row.NextJobGeneration };
        // BindCheckpointAsync settles the exact, due creator before this same transaction lands.
        var turn = new TurnCommit(stored.Id, null, null, [], [], [], [], [], journal);
        return new(turn, new FirstRootCheckpoint(root.Tenant, root.Reference, creator, stored, header, wire, dispatch.TerminalGrowth));
    }

    private static (string? State, string Header) EncodeRootContent(string model, string definition, string? state,
        int stateVersion, string typeData, IReadOnlyDictionary<string, string> labels, string? journal)
    {
        if (stateVersion < 1 || !FoundationMetadataLimits.FitsContent(typeData, FoundationMetadataLimits.TypeDataBytes))
            throw new ArgumentException("Invalid qualified root checkpoint header.");

        var captured = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in labels)
        {
            if (captured.Count == HeaderLimits.MaxLabels || key is null || value is null || Encoding.UTF8.GetByteCount(key) > 1024 ||
                Encoding.UTF8.GetByteCount(value) > 1024 || !captured.TryAdd(key, value))
                throw new ArgumentException($"A root checkpoint accepts {HeaderLimits.MaxLabels} ordinally distinct labels of at most 1,024 UTF-8 bytes per key and value.", nameof(labels));
        }

        if (journal is not null)
        {
            using var entries = JsonDocument.Parse(journal);
            if (entries.RootElement.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Qualified root checkpoint journal entries must form an array.", nameof(journal));
        }

        var escaped = state is not null && (state.Contains('\0') || DurableKeyJson.HasUnpairedSurrogate(state));
        var storedState = escaped ? DurableKeyJson.Write(state) : state;
        var header = DurableKeyJson.Write(new RootHeader(model, definition, typeData, captured.ToArray(), escaped));
        return (storedState, header);
    }

    internal const string RootContentFailure = "The workflow's state exceeds its storage budget.";

    // The exact stable-body row content.
    internal static long StableContentBytes(string family, string stored, string header, byte[]? wire, string? jobs, int reserve, long growth)
    {
        if (growth < 0 || growth > RootContentBytes) return (long)RootContentBytes + 1;
        return (long)family.Length + stored.Length + Encoding.UTF8.GetByteCount(header) +
            (wire?.Length ?? 0) + (jobs is null ? 0 : Encoding.UTF8.GetByteCount(jobs)) + reserve + growth;
    }

    internal async Task<RootImage?> ReadFirstRootAsync(string tenant, string reference,
        CancellationToken cancellationToken = default)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, cancellationToken);
        return await ReadFirstRootAsync(snapshot.Engine, tenant, reference, cancellationToken);
    }

    internal static async Task<RootImage?> ReadFirstRootAsync(DbContext engine, string tenant, string reference,
        CancellationToken cancellationToken)
    {
        var workflow = await (
            from birth in engine.Set<RootBirthEntity>()
            join row in engine.Set<StoredActor>() on birth.Actor equals row.Id
            where birth.Tenant == tenant && birth.Reference == reference && !row.Retired
            select row).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        return workflow is null ? null : DecodeRoot(workflow);
    }

    internal static RootImage DecodeRoot(StoredActor row)
    {
        var family = RootState.Prefix;
        if (!row.State.StartsWith(family, StringComparison.Ordinal))
            throw new StoreException(Failure.Definite, "Unsupported qualified actor checkpoint.");
        var header = DurableKeyJson.Read<RootHeader>(row.Header!);
        var logical = StoredState.Restore(new(row.Id, header.Model, header.Definition, InstanceStatus.Running,
            row.State[family.Length..], row.Revision, null, Creation: 1));
        string? state;
        if (header.EscapedState || logical.FoundationNullState != (row.StateWire is null) ||
            !logical.FoundationNullState && logical.State != StableBodyMarker)
            throw new StoreException(Failure.Definite, "Invalid stable-body checkpoint.");
        try { state = row.StateWire is null ? null : RootSelfContent.Decode(CompressedContent.Decompress(row.StateWire)); }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            throw new StoreException(Failure.Definite, "Invalid stable-body encoding.", error);
        }
        return new(new(row.Id, 1), header.Model, header.Definition, header.TypeData,
            header.Labels.ToDictionary(StringComparer.Ordinal), state, row.StateVersion, row.Revision)
            {
                History = (History)row.History, Status = (InstanceStatus)row.Status, Suspended = row.Suspended,
                TerminalRevision = row.TerminalRevision, TerminalAt = row.TerminalAt,
                Fault = row.Fault is not null ? DurableKeyJson.Read<string>(row.Fault) : null,
                Parent = row.Parent, Children = row.Children, ParkAt = row.ParkAt, Jobs = row.Jobs, NextJobGeneration = row.NextJobGeneration
            };
    }
}
