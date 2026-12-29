namespace Elsa.Expressions.Core.Models;

/// <summary>Value-free effects found by a language parser; opaque access remains conservative.</summary>
public sealed record ScriptWorkflowStateEffects
{
    public bool AccessesState { get; init; }
    public IReadOnlyList<string> OutputNames { get; init; } = [];
    public bool WritesCorrelationId { get; init; }
    public bool WritesInstanceName { get; init; }
    public bool Conservative { get; init; }
    /// <summary>A direct unshadowed call has provably invalid literal name, identity kind, arity or guaranteed-undefined payload.</summary>
    public bool HasInvalidLiteralCall { get; init; }

    /// <summary>
    /// The script references the unshadowed <c>workflowState</c> capability by name. Only a script body is given the
    /// capability; an input expression evaluates without it, so a runtime key, <c>eval</c> or <c>this</c> there cannot
    /// reach it. Input-expression checks refuse on this fact rather than on conservative <see cref="AccessesState"/> (#5686).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ReferencesCapability { get; init; }

    /// <summary>
    /// Every access the analysis found is indirect: a member read or written by a key only known at run time, the
    /// <c>constructor</c> member, or <c>Object</c> used as a value. The script names neither the <c>workflowState</c>
    /// capability nor <c>eval</c>, <c>Function</c>, <c>globalThis</c>, <c>this</c>, <c>Reflect</c> or a property
    /// descriptor reader (as a member or a property key), and has no <c>with</c> block. Such a body is placed in a closed reusable graph, where the
    /// capability refuses every read and write of outputs and identity (spec 1234 FR-011 as amended, #6468). Written only when true, so a body that is not indirect-only keeps its pinned metadata.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndirectOnly { get; init; }

    public static ScriptWorkflowStateEffects None { get; } = new();
}
