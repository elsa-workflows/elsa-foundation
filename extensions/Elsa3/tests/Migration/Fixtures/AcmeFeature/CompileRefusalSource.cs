using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;

namespace Acme.Elsa3MigrationFixture;

/// <summary>
/// Test-only (#6315): refuses to compile the workflow definitions <see cref="AcmeMigrationFixtureFeature.RefuseCompileOf"/>
/// names, the way an Elsa 4 compile refusal reads: with a leading code (<c>coded</c>) or without one (<c>uncoded</c>).
/// </summary>
internal sealed class CompileRefusalSource(IReadOnlyDictionary<string, string> refusals) : IExecutableCompilationSource
{
    public ValueTask<ExecutableCompilationContribution> GetContributionAsync(ExecutableCompilationContext context, CancellationToken cancellationToken = default)
    {
        if (!refusals.TryGetValue(context.Source.DefinitionId, out var mode))
            return ValueTask.FromResult(new ExecutableCompilationContribution());

        throw mode == "coded"
            ? new ArgumentException("VF-ACME-001: Activity node 'Workflow1:Write' input 'Amount' has a default and must be optional.")
            : new ArgumentException("Workflow output 'Result' must target a declared workflow variable.");
    }

    /// <summary>Reads <c>definitionId:mode</c> pairs separated by commas.</summary>
    public static IReadOnlyDictionary<string, string> Parse(string? setting) =>
        (setting ?? string.Empty)
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(pair => pair.Split(':', 2))
        .ToDictionary(pair => pair[0], pair => pair.Length > 1 ? pair[1] : "uncoded", StringComparer.Ordinal);
}
