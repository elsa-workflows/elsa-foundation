using System.Text.Json.Serialization;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>
/// One read a step made through its variable session (spec 1231 FR-007, ADR 0092 decision 3): the variable, the version
/// read, the stored digest only when the node's lost-update mode is <see cref="LostUpdateMode.Fault"/>, and the
/// variable's protection policy (spec 1222 FR-035). Session reads belong to one attempt: they give that attempt's session
/// writes their base and are never carried to a new attempt or across a suspension; they are kept on the invocation for
/// inspection only.
/// </summary>
public sealed record VariableSessionRead
{
    [JsonConstructor]
    public VariableSessionRead(string attemptId, VariableReadSetEntry entry, ValueProtectionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(attemptId);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(policy);
        AttemptId = attemptId;
        Entry = entry;
        Policy = policy;
    }

    public string AttemptId { get; }
    public VariableReadSetEntry Entry { get; }
    public ValueProtectionPolicy Policy { get; }
}
