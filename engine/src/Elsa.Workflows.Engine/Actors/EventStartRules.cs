using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;
using StartSpec = Elsa.Actors.Durable.StartSpec;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// What identifies a start that an event asked for, and what it may create. It remembers its registration from when the event was accepted, so a later
/// change of the registration leaves it as it is.
/// </summary>
internal static class EventStartRules
{
    /// <summary>How long a settled start gives a repeated attempt the same answer, at least.</summary>
    internal static readonly TimeSpan ReplayWindow = TimeSpan.FromHours(1);

    private const string OutsidePrefix = "~protected-public/1:";

    /// <summary>
    /// The id under which a start knows its event. Workflows publish under ids of the engine, but an id from outside can be used again later, so it goes
    /// together with the occurrence.
    /// </summary>
    internal static string EventId(string id, string occurrence, bool isOutside) =>
        isOutside ? OutsidePrefix + DurableKeyJson.Write(new[] { occurrence, id }) : id;

    /// <summary>The id of the start of one node by one event.</summary>
    /// <param name="tenant">The tenant of both.</param>
    /// <param name="publication">What <see cref="EventId"/> returned. The name is part of the digest.</param>
    /// <param name="slot">The slot that holds the workflow.</param>
    /// <param name="node">The node that begins with the event.</param>
    internal static string Id(string tenant, string publication, string slot, string node) =>
        FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { tenant, publication, slot, node }));

    /// <summary>Reads a pending start.</summary>
    internal static EventStartTarget Read(string tenant, StoredEventStart start)
    {
        var registration = ReadRegistration(start);
        if (EventAdmission.Qualify(tenant, registration.Key) != start.Key || start.Id != Id(tenant, start.EventId, start.Slot, registration.Node))
            throw RowsChanged();
        return new(tenant, start.Id, start.Slot, start.Revision, PublicEventId(start.EventId), registration.Key,
            start.Payload is { } payload ? DurableKeyJson.Read<string>(payload) : null, registration);
    }

    /// <summary>
    /// The workflow that the start created already, or null when it may create one now: only as its registration said when the event was accepted.
    /// </summary>
    /// <param name="transaction">The open transaction.</param>
    /// <param name="tenant">The tenant of the event.</param>
    /// <param name="id">The start.</param>
    /// <param name="spec">What the host asks for.</param>
    /// <param name="exclusive">Whether nobody else may settle the start until the transaction ends.</param>
    /// <param name="token">Stops the work.</param>
    internal static async Task<string?> FindStartedAsync(IEventStartTransaction transaction, string tenant, string id, StartSpec spec, bool exclusive,
        CancellationToken token)
    {
        var start = await transaction.FindEventStartAsync(tenant, id, exclusive, token) ?? throw Refused();
        if (start.Settled is { } settled) return RequireBorn(settled).Intent == Intent(spec) ? settled.Reference : throw Refused();
        var template = ReadRegistration(start).Template;
        return template.Type == spec.Model && template.TypeData == spec.Definition && (Elsa.Actors.Durable.History)template.History == spec.History && !spec.Ephemeral
            ? null : throw Refused();
    }

    /// <summary>Records the workflow that the start created.</summary>
    internal static async Task SettleAsync(IEventStartTransaction transaction, string tenant, string id, StartSpec spec, PreparedRootStart created,
        CancellationToken token)
    {
        var until = checked(await transaction.ReadClockAsync(token) + (long)ReplayWindow.TotalMilliseconds);
        if (!await transaction.TrySettleEventStartAsync(tenant, id, created.Reference, created.Fingerprint, Intent(spec), until, token)) throw RowsChanged();
    }

    /// <summary>Refuses a store that lost the workflow which a settled start names.</summary>
    internal static SettledEventStart RequireBorn(SettledEventStart settled) => settled.IsBorn ? settled : throw RowsChanged();

    /// <summary>The refusal of a start that no event asked for, or not like this.</summary>
    internal static RootAdmissionRefused Refused() => new(RefusalReason.TargetMismatch, TimeSpan.Zero);

    private static string Intent(StartSpec spec) => FoundationRootCreator.OperationDigest(DurableKeyJson.Write(spec));

    private static EventStartRegistration ReadRegistration(StoredEventStart start)
    {
        var registration = DurableKeyJson.Read<EventStartRegistration>(start.Authority ?? throw RowsChanged());
        registration.Validate();
        return registration;
    }

    private static string PublicEventId(string eventId)
    {
        if (!eventId.StartsWith(OutsidePrefix, StringComparison.Ordinal)) return eventId;
        string[] identity;
        try { identity = DurableKeyJson.Read<string[]>(eventId[OutsidePrefix.Length..]); }
        catch (JsonException) { throw RowsChanged(); }
        return identity is [{ } occurrence, { Length: > 0 } id] && FoundationRootCreator.IsGeneratedReference(occurrence) &&
            !id.StartsWith('~') && FoundationMetadataLimits.FitsName(id) ? id : throw RowsChanged();
    }

    private static StoreFormatException RowsChanged() => new("The selected event start rows changed or are incomplete.");
}
