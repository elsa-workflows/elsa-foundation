using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Conversion;
using Elsa3.Mapping.Services;
using Elsa3.Models;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// SetVariable (R7): the Elsa 3 <c>variable</c> object becomes the <c>set</c> intrinsic's variable target, a
/// <see cref="VariableReference"/> whose declaring scope is the nearest ancestor container that declares the variable,
/// else the workflow. The variable's type pins the intrinsic's value type.
/// </summary>
internal sealed class Elsa3VariableReferenceRewrite : IElsa3NodeRewrite
{
    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.VariableReference;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        if (!context.TryGetProperty("Variable", out var property, out var variable) ||
            variable.ValueKind != JsonValueKind.Object ||
            !variable.TryGetProperty("id", out var idElement) ||
            idElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(idElement.GetString()))
        {
            context.Error(Elsa3ActivityDiagnosticCodes.RequiredInputUnbound,
                "This Set Variable activity has no variable selected, so there is nothing to write its value to.",
                "In Elsa 3, select the variable this activity sets and run the migration again.",
                property);
            return ValueTask.CompletedTask;
        }

        var id = idElement.GetString()!;
        foreach (var ancestor in context.Ancestors())
        {
            if (ancestor.Variables.FirstOrDefault(declared => StringComparer.Ordinal.Equals(declared.Definition.ReferenceKey, id)) is { } scoped)
            {
                Pin(context, new VariableReference(id, Elsa3ConversionDiagnostics.NodeId(ancestor.Node)), scoped.Definition.Type);
                return ValueTask.CompletedTask;
            }
        }

        if (context.Plan.Definition.Variables.FirstOrDefault(declared => StringComparer.Ordinal.Equals(declared.Id, id)) is { } workflowVariable)
        {
            Pin(context, new VariableReference(id, VariableReference.WorkflowScopeId), context.Plan.WorkflowVariableTypes.GetValueOrDefault(workflowVariable) ?? context.ResolveType(workflowVariable.TypeName ?? "Object"));
            return ValueTask.CompletedTask;
        }

        context.Error(Elsa3ImportDiagnosticCodes.DanglingReference,
            $"This Set Variable activity writes to the variable with id '{id}', but no variable with that id is declared on the workflow or on a container around this activity (such as a Sequence or a Flowchart).",
            "In Elsa 3, open this activity and select a variable that exists (declare it first when needed), then run the migration again.",
            property);
        return ValueTask.CompletedTask;
    }

    private static void Pin(Elsa3RewriteContext context, VariableReference reference, TypeReference type) =>
        context.Node.Intrinsic = new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.Set, type, reference);
}
