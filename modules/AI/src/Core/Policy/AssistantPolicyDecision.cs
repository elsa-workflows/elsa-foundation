using System.Text.Json.Serialization;

namespace Elsa.AI.Core.Policy;

public sealed record AssistantPolicyDecision(
    bool Allowed,
    IReadOnlyCollection<AssistantViolation> Violations);

public sealed record AssistantViolation(string Code, string Message, string? Target = null)
{
    /// <summary>
    /// Preview: the owning module could not reach a decision, as opposed to refusing. Still a refusal (fail closed), but the
    /// tool invoker reports it as unavailable (503) with this violation's <see cref="Code"/> and a fixed, cause-free message
    /// of its own, instead of the generic forbidden outcome. The violation's <see cref="Message"/> is never forwarded.
    /// </summary>
    /// <remarks>
    /// Honoured only on a violation from the installed tool's own <c>IAssistantToolAuthorization</c> decision; a host
    /// <c>IAssistantToolAuthorizer</c> violation that sets it stays an ordinary denial. The code must be the owner's own dotted
    /// identifier (ASCII letters, digits, <c>.</c>, <c>_</c> or <c>-</c>, at most 128 characters), outside the engine's
    /// reserved <c>assistant.</c> namespace; any other code stays an ordinary denial. Omitted from the wire when unset.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OwnerUnavailable { get; init; }
}
