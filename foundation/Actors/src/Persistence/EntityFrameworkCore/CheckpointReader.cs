using Elsa.Actors.Durable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System.Text;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using RootHeader = Elsa.Actors.Persistence.EntityFrameworkCore.ActorListReader.RootHeader;
namespace Elsa.Actors.Persistence.EntityFrameworkCore;
internal static class RootState
{
    /// <summary>Every checkpoint state starts with this, and a read refuses a state that does not.</summary>
    internal const string Prefix = StoredState.Family + "13:public-root-composed:timed-jobs+stable-body+replies:";

    internal static bool Ends(InstanceStatus status) =>
        status is InstanceStatus.Finished or InstanceStatus.Cancelled or InstanceStatus.Faulted;
}

internal static class CheckpointReader
{
    private const string StableBodyMarker = "wire";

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
        try { state = row.StateWire is null ? null : RootSelfContent.Decode(row.StateWire); }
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
