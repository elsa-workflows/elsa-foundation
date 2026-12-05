using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Single-implementation replacement contract for committed published graph activity Test Run evidence.</summary>
public interface IPublishedActivityTestRunReader
{
    const string SourceKind = "ActivityDefinitionVersionTestRun";
    const string ExecutableScope = "activity-version-test-run";

    ValueTask<PublishedActivityTestRunEvidence?> ReadAsync(WorkflowTestScopeRecord scope,
        string artifactId, string definitionId, string versionId, CancellationToken cancellationToken = default);
}

/// <summary>The bound run and its optional committed, caller-visible graph completion.</summary>
public sealed record PublishedActivityTestRunEvidence(WorkflowExecutionState Execution, string? OuterActivityExecutionId,
    JsonElement? Outputs, string? Outcome);
