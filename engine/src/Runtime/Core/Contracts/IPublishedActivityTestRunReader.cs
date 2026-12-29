using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Single-implementation replacement contract for the committed evidence of a graph activity Test Run,
/// started from a published version or from a saved draft revision.</summary>
public interface IPublishedActivityTestRunReader
{
    const string SourceKind = "ActivityDefinitionVersionTestRun";
    const string ExecutableScope = "activity-version-test-run";
    const string DraftSourceKind = "ActivityDraftTestRun";
    const string DraftExecutableScope = "activity-draft-test-run";

    /// <summary>Whether a Test Run of this source kind runs an activity as its root.</summary>
    static bool IsActivitySource(string? sourceKind) => sourceKind is SourceKind or DraftSourceKind;

    /// <summary>Whether an executable compiled for this scope returns the root activity's outputs and outcome.</summary>
    static bool IsActivityScope(string? executableScope) => executableScope is ExecutableScope or DraftExecutableScope;

    ValueTask<PublishedActivityTestRunEvidence?> ReadAsync(WorkflowTestScopeRecord scope,
        ActivityTestRunSource source, CancellationToken cancellationToken = default);
}

/// <summary>The exact activity material a Test Run was started from. <paramref name="SourceId"/> is the published
/// version or the draft; <paramref name="VersionId"/> is the version that was compiled, a candidate for a draft.</summary>
public sealed record ActivityTestRunSource(string Kind, string SourceId, string ArtifactId, string DefinitionId, string VersionId);

/// <summary>The bound run and its optional committed, caller-visible graph completion.</summary>
public sealed record PublishedActivityTestRunEvidence(WorkflowExecutionState Execution, string? OuterActivityExecutionId,
    JsonElement? Outputs, string? Outcome);
