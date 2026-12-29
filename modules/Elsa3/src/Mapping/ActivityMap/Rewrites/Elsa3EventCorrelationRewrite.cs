using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa3.Mapping.Conversion;
using Elsa3.Models;

namespace Elsa3.Mapping.ActivityMap.Rewrites;

/// <summary>
/// An event wait's correlation id. Elsa 3 kept the run's own correlation id with the wait, so an event published with a
/// correlation id resumed only the runs that had that id. An Elsa 4 wait matches its <c>CorrelationId</c> input, so that
/// input reads the run's id. An event published without one resumes every wait in both.
/// </summary>
internal sealed class Elsa3EventCorrelationRewrite : IElsa3NodeRewrite
{
    private const string CorrelationIdKey = "CorrelationId";
    private const string Parameter = "workflowCorrelationId";

    // Written as Elsa 4 stores it: an Elsa 3 script would be ambiguous in a workflow with a variable named CorrelationId.
    private static readonly JsonElement RunCorrelationId = Elsa3TypedValues.WithExpression(
        Elsa3TypedValues.CreateNull("String"),
        "JavaScript",
        JsonSerializer.SerializeToElement(
            new ExpressionDefinition(
                "JavaScript",
                $"args.{Parameter}",
                new TypeReference("String"),
                new Dictionary<string, ExpressionParameterBinding>
                {
                    [Parameter] = new WorkflowInstanceExpressionParameterBinding(WorkflowInstanceExpressionParameterBinding.Members.CorrelationId)
                },
                JsonSerializer.SerializeToElement(new { }),
                ExpressionCapabilityProfiles.BindingReadonlyV1),
            JsonBaseline.Options));

    public Elsa3NodeRewriteKind Kind => Elsa3NodeRewriteKind.EventCorrelation;

    public ValueTask ApplyAsync(Elsa3RewriteContext context, CancellationToken cancellationToken)
    {
        context.SetProperty(CorrelationIdKey, RunCorrelationId);
        return ValueTask.CompletedTask;
    }
}
