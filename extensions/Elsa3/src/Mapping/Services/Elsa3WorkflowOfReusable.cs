using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.Conversion;

namespace Elsa3.Mapping.Services;

/// <summary>
/// The workflow an import creates for a reusable workflow that callers also start by its id (#6850): one step that runs
/// the imported activity with the workflow's own inputs and keeps each output in a variable, then a Set Output per
/// variable. It has the inputs and outputs of the converted reusable, and the incident and activation strategies
/// Elsa 3 applied to a started run of it.
/// </summary>
internal static class Elsa3WorkflowOfReusable
{
    public static WorkflowDefinitionState Create(Elsa3ConvertedDefinition reusable, string activityVersionId, Func<IEnumerable<ActivityNode>, ActivityNode> sequence)
    {
        var state = reusable.State;
        var runActivity = new ActivityNode(
            "run-activity",
            activityVersionId,
            state.Inputs.Select(input => Argument(input.ReferenceKey, "Input", new { referenceKey = input.ReferenceKey })).ToArray(),
            state.Outputs.Select(output => ReadOrWriteVariable(output.ReferenceKey, output)).ToArray());
        return new(
            state.Outputs.Select(output => new VariableDefinition(VariableKey(output), output.Name, output.Type, output.StorageDriverType, Default: null)).ToArray(),
            sequence(state.Outputs.Select(SetOutput).Prepend(runActivity)),
            state.Inputs,
            state.Outputs,
            new WorkflowStrategyOptions
            {
                NullHandling = state.StrategyOptions?.NullHandling, IncidentStrategy = reusable.StartedIncidentStrategy,
                ActivationStrategyType = reusable.StartedActivationStrategy
            });
    }

    private static ActivityNode SetOutput(OutputDefinition output) => new(
        $"set-output-{output.ReferenceKey}",
        "elsa.intrinsic.set-output@1",
        [new ArgumentState("name", ArgumentValue.FromClr(output.ReferenceKey, "Literal"), null, null, null, null), ReadOrWriteVariable("value", output)],
        [])
    {
        Intrinsic = new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.SetOutput, output.Type)
    };

    private static ArgumentState ReadOrWriteVariable(string key, OutputDefinition output) =>
        Argument(key, "Variable", new { referenceKey = VariableKey(output), declaringScopeId = VariableReference.WorkflowScopeId });

    private static string VariableKey(OutputDefinition output) => $"output-{output.ReferenceKey}";

    private static ArgumentState Argument(string key, string expressionType, object value) =>
        new(key, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(value, JsonBaseline.Options), expressionType), null, null, null, null);
}
