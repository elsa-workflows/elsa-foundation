using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Resolution;
using Elsa3.Models;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// SetOutput in a reusable workflow (spec 1244 FR-010, decision Q3). Elsa 3 writes a declared output of the
/// workflow-as-activity; Elsa 4's graph Set Output writes the reusable activity's declared output for this invocation, and
/// never the calling workflow's output. Elsa 3 matched the name case-insensitively, the graph compiler compares exactly,
/// so the Set Output's name literal becomes the declared output's exact name. A name the reusable workflow does not
/// declare is refused (<see cref="Elsa3ActivityDiagnosticCodes.ReusableUndeclaredOutput"/>). Outside a reusable workflow
/// SetOutput stays the workflow's <c>set-output</c> intrinsic, untouched.
/// </summary>
internal sealed class Elsa3ReusableOutputWriteRewrite : IElsa3NodeRewrite
{
    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.ReusableOutputWrite;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        if (!context.IsReusable ||
            !context.Activity.AdditionalProperties.TryGetValue(Elsa3IntrinsicContracts.NameKey, out var name) ||
            !Elsa3TypedValues.TryGetLiteral(name, out var outputName) || outputName is null)
            return ValueTask.CompletedTask;

        if (context.Plan.Definition.Outputs?.FirstOrDefault(output => StringComparer.OrdinalIgnoreCase.Equals(output.Name, outputName)) is not { } declared)
        {
            context.Error(
                Elsa3ActivityDiagnosticCodes.ReusableUndeclaredOutput,
                $"Reusable workflow node '{context.Activity.NodeId}' sets output '{outputName}', which this reusable workflow does not declare.",
                Elsa3ReusableGuidance.UndeclaredOutput(outputName));
            return ValueTask.CompletedTask;
        }

        if (!StringComparer.Ordinal.Equals(declared.Name, outputName))
            context.Activity.AdditionalProperties[Elsa3IntrinsicContracts.NameKey] = Elsa3TypedValues.WithLiteral(name, declared.Name);
        return ValueTask.CompletedTask;
    }
}
