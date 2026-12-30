using Elsa.Actors.Durable;

namespace Elsa.Actors.Turns;

/// <summary>Decides whether a refusal or a cascade ends a turn before the workflow's actor type is asked. It reads what it is given and changes nothing.</summary>
internal static class TurnDispatch
{
    /// <summary>
    /// The outcome of a turn whose messages do not reach the actor type, or null when the actor type gets them.
    /// <paramref name="creationError"/> is why the first message may not reach this creation of the workflow, or null.
    /// </summary>
    public static TurnOutcome? WithoutActor(string actor, InstanceRow? row, IReadOnlyList<Delivery> taken, string? creationError)
    {
        var request = taken[0].Message;
        // The control message of the row's own cascade sends the cascade's next page. A retired row still discharges
        // its cascade, so this comes before the refusal that a retired row gives.
        if (request.Kind == Kinds.Cascade && creationError is null or "RetiredCreation" &&
            row is not null && taken is [var control] && CascadeProtocol.Matches(row, request))
            return CascadeProtocol.Continue(row, control);
        if (creationError is not null)
            // The terminate of a parent's cascade can find a retired row that still holds a cascade of its own. It is
            // refused as retired, and the same commit opens the held cascade.
            return creationError == "RetiredCreation" && row is not null && taken is [var terminate] &&
                CascadeProtocol.MatchesRetiredTerminate(row, request)
                    ? CascadeProtocol.OpenRetired(row, terminate)
                    : TurnOutcome.Refuse(actor, row, taken, creationError);
        // A cascade's control message that its row does not expect never reaches the actor type.
        return request.Kind == Kinds.Cascade ? TurnOutcome.Refuse(actor, row, taken, "InvalidControl") : null;
    }
}
