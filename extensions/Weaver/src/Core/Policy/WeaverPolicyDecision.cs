using System.Text.Json.Serialization;

namespace Elsa.Weaver.Core.Policy;

public sealed record WeaverPolicyDecision(
    bool Allowed,
    IReadOnlyCollection<WeaverViolation> Violations);

public sealed record WeaverViolation(string Code, string Message, string? Target = null)
{
    /// <summary>
    /// Preview: the owning module could not reach a decision, as opposed to refusing. Still a refusal (fail closed), but the
    /// tool invoker reports it as unavailable (503) with this violation's <see cref="Code"/> and a fixed, cause-free message
    /// of its own, instead of the generic forbidden outcome. The violation's <see cref="Message"/> is never forwarded.
    /// </summary>
    /// <remarks>
    /// Honoured only on a violation from the installed tool's own <c>IWeaverToolAuthorization</c> decision; a host
    /// <c>IWeaverToolAuthorizer</c> violation that sets it stays an ordinary denial. The code must be the owner's own dotted
    /// identifier (ASCII letters, digits, <c>.</c>, <c>_</c> or <c>-</c>, at most 128 characters), outside the engine's
    /// reserved <c>weaver.</c> namespace; any other code stays an ordinary denial. Omitted from the wire when unset.
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OwnerUnavailable { get; init; }
}
