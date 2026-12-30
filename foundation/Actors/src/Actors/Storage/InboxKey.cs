using Elsa.Actors.Addressing;

namespace Elsa.Actors.Storage;

/// <summary>
/// A provider identifies an inbox row by its wire ID, scope and event match. The scope of a job ticket
/// records the split between the actor and job key, even when either contains <c>!</c>.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public readonly record struct InboxKey(string Id, long Scope = 0, string? Match = null)
{
    /// <summary>A start message that creates a child actor.</summary>
    public const long ChildCreatorScope = long.MaxValue;

    /// <summary>An event delivered to a matching subscription.</summary>
    public const long EventDeliveryScope = -2;

    /// <summary>The start message for an actor created by an event, separate from the event delivery.</summary>
    public const long EventCreatorScope = -3;

    /// <summary>An input stored under its occurrence ID, including operator commands and child notices.</summary>
    public const long OccurrenceScope = -4;

    public bool HasIssuedOrigin => Scope == -1 || Scope > 0;
    public static InboxKey Issued(string id) => new(id, -1);
    public static InboxKey Custom(string actor, string id) => new(id, (long)int.MaxValue + 2 + actor.Length);

    /// <summary>A restarted job has its own generation within the same actor creation.</summary>
    public static InboxKey Ticket(string actor, string key, long creation = 0, long generation = 0)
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
