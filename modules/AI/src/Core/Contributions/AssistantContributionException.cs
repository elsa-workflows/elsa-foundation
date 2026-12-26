using System.Text.Json.Serialization;

namespace Elsa.AI.Core.Contributions;

/// <summary>Invalid installed contribution composition, a contribution contract violation, or failure to establish retained disclosure provenance.</summary>
/// <remarks>Infrastructure failures preserve the original cause as <see cref="Exception.InnerException"/>; transport callers redact its details.</remarks>
public sealed class AssistantContributionException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Source limitations are data. Required outcomes block collection; unexpected required-source faults retain Sequential failure semantics.</summary>
public sealed record AssistantContributionDiagnostic(string ContributorId, string Code, string Message, bool Required)
{
    /// <summary>
    /// Preview: the owning module could not decide whether this context may be disclosed, as opposed to refusing it. A
    /// required diagnostic is still a refusal (fail closed). When every required diagnostic of a collection says so, the
    /// collection fails as unavailable (503) with the first one's <see cref="Code"/> and a fixed engine message, instead of
    /// <c>assistant.context.incomplete</c>; this diagnostic's <see cref="Message"/> is never forwarded.
    /// </summary>
    /// <remarks>
    /// Honoured only on a diagnostic an installed context source returns under its own descriptor id, which the engine records
    /// as it collects. The engine clears it on any other diagnostic, including one another <c>AssistantContextCollecting</c>
    /// handler adds to the event's collection, and engine (<c>host</c>) diagnostics never carry it. The unavailable outcome
    /// also holds when the owner is asked about a retained lifecycle outcome (denied, refused or uncertain), so a paused
    /// continuation keeps its pause. The code must be the owner's dotted
    /// identifier (ASCII letters, digits, <c>.</c>, <c>_</c> or <c>-</c>, at most 128 characters) outside the reserved
    /// <c>assistant.</c> namespace; any other code keeps the ordinary incomplete-context failure. Omitted from the wire when unset.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OwnerUnavailable { get; init; }
}
