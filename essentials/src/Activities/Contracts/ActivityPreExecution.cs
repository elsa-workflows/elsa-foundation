using System.Text.Json;

namespace Elsa.Activities;

public enum ActivityInputSource
{
    Literal,
    Expression,
    WorkflowInput,
    Variable,
    ActivityResult,
    Secret
}

public sealed record ActivityInputSourceFacts(ActivityInputSource Source, bool IsProtected);

/// <summary>Read-only facts from the exact compiled node, with no evaluated inputs or invocation services.</summary>
public sealed record ActivityPreExecutionContext(
    string ActivityId,
    bool IsInClosedScope,
    IReadOnlyDictionary<string, ActivityInputSourceFacts> Bindings,
    IReadOnlyDictionary<string, JsonElement> PlainLiterals,
    IReadOnlyDictionary<string, string> CompiledMetadata);

/// <summary>
/// Restricts what this registration may read. The check must be deterministic and may only refuse. The host
/// projects only the requested keys and withholds protected, credential and secret input values.
/// </summary>
public sealed record ActivityPreExecutionCheck(Func<ActivityPreExecutionContext, ActivityFault?> Check)
{
    public IReadOnlyList<string> LiteralInputKeys { get; init; } = [];
    public IReadOnlyList<string> MetadataKeys { get; init; } = [];
}

/// <summary>Host-derived identity for an exact executable node, independent of workflow inputs.</summary>
public sealed record ActivityInvocationIdentity(string ArtifactId, string ArtifactHash, string NodeId, string TenantId, string SubjectId);

/// <summary>
/// The current authenticated identity, when the activity requested it and the host could verify it.
/// It is available only in the activity's own invocation and does not convey permission to act.
/// </summary>
public interface IActivityInvocationIdentity
{
    ActivityInvocationIdentity? Current { get; }
}
