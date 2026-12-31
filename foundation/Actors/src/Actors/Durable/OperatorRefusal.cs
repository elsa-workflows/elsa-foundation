using System.Text.Json;

namespace Elsa.Actors.Durable;

/// <summary>Why an operator's command was refused, mostly on a parked actor. The actor's history keeps the name in kebab case, so a rename changes stored text.</summary>
internal enum OperatorRefusal
{
    /// <summary>The command names no park. A parked actor takes no other.</summary>
    Parked,
    /// <summary>The command was meant for another actor.</summary>
    Target,
    /// <summary>The command names an earlier park.</summary>
    Selection,
    /// <summary>Another command is clearing what the actor keeps.</summary>
    Clearing,
    /// <summary>The actor has work that this command cannot settle, for example running children.</summary>
    Outstanding,
    /// <summary>The actor is protected from deletion.</summary>
    Protected,
    /// <summary>It could not be read whether the actor is protected from deletion.</summary>
    Unavailable,
    /// <summary>What the actor waits for cannot be restored.</summary>
    Plan,
    /// <summary>The actor keeps more messages than one commit can deliver again.</summary>
    Page,
    /// <summary>The message to deliver again is not the one on which the actor failed.</summary>
    FailedDelivery
}

internal static class OperatorRefusalJournal
{
    /// <summary>What the actor's history says about the refused <paramref name="operation"/>.</summary>
    internal static string Entry(this OperatorRefusal reason, string operation) =>
        Json.Write(new { Outcome = "refused", Operation = operation, Reason = JsonNamingPolicy.KebabCaseLower.ConvertName(reason.ToString()) });
}
