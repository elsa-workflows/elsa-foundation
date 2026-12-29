using Elsa.Actors.Addressing;

namespace Elsa.Actors.Storage;

/// <summary>
/// A provider identifies an inbox row by its wire ID, scope and event match. The scope of a job ticket
/// records the split between the actor and job key, even when either contains <c>!</c>.
/// </summary>
public readonly record struct InboxKey(string Id, long Scope = 0, string? Match = null)
{
    // The provider distinguishes these rows even when their wire IDs coincide.
    public const long ChildCreatorScope = long.MaxValue;
    public const long EventDeliveryScope = -2;
    public const long EventCreatorScope = -3;
    public const long FoundationOccurrenceScope = -4;

    public bool HasIssuedOrigin => Scope == -1 || Scope > 0;
    public static InboxKey Issued(string id) => new(id, -1);
    public static InboxKey Custom(string actor, string id) => new(id, (long)int.MaxValue + 2 + actor.Length);
    public static InboxKey Ticket(string actor, string key, long creation = 0) => Ticket(actor, key, creation, 0);

    /// <summary>A restarted job has its own generation within the same actor creation.</summary>
    public static InboxKey Ticket(string actor, string key, long creation, long generation)
    {
        if (generation < 0 || generation > 0 && creation <= 0) throw new ArgumentOutOfRangeException(nameof(generation));
        var origin = CreationAddress.Origin(actor, creation);
        var id = creation > 0 ? FormattableString.Invariant($"{origin}!{key.Length}_{key}") : $"{actor}!{key}";
        if (generation > 0) id += FormattableString.Invariant($"#g{generation}");
        return new(id, (long)origin.Length + 1);
    }

    public static InboxKey JobResult(string actor, string key, long creation, long generation = 0)
    {
        var ticket = Ticket(actor, key, creation, generation);
        return ticket with { Id = ticket.Id + "/result" };
    }

    public static implicit operator InboxKey(string ordinaryId) => new(ordinaryId);
    public override string ToString() => Id;
}
