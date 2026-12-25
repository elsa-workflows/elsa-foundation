using System.Text.Json;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Mapping.Resolution;
using Elsa3.Mapping.Services;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// A loop that stores its current value in a variable (#6932). Elsa 3 wrote the variable at the start of each pass, so
/// the body read it and the last pass's value stayed in it after the loop. An Elsa 4 loop writes no variable of the
/// workflow, so the body gets a first step that does.
/// </summary>
internal static class Elsa3LoopCaptures
{
    private const string SequenceType = "Elsa.Sequence";
    private const string ActivitiesSlot = "Sequence.Activities";

    /// <summary>Adds the step to each loop in <see cref="Elsa3ConversionPlan.LoopCaptures"/> whose variable is declared; nothing reads another.</summary>
    public static async ValueTask WriteVariablesAsync(Elsa3ConversionPlan plan, Elsa3ActivityResolver resolver, CancellationToken cancellationToken)
    {
        foreach (var (loop, variableId) in plan.LoopCaptures)
        {
            if (plan.Find(loop) is not { Resolved: { ActivityTypeKey: { } typeKey, Structure.Payload.Slots: { Count: 1 } bodySlots } } loopPlan ||
                FindVariable(plan, loopPlan, variableId) is not { } variable)
                continue;

            if (await FindOrAddBodySequenceAsync(plan, loopPlan, bodySlots.Single().Name, resolver, cancellationToken) is not { } body)
                continue;

            var write = Add(plan, loopPlan, "set-value", "Elsa.SetVariable", Elsa3IntrinsicContracts.Resolve(Elsa3IntrinsicContracts.Set, null)!, body.Node);
            write.Intrinsic = new AuthoredWorkflowIntrinsic(AuthoredWorkflowIntrinsicKind.Set, variable.Type, new VariableReference(variableId, variable.ScopeId));
            write.Node.AdditionalProperties[Elsa3IntrinsicContracts.ValueKey] =
                CurrentValue(Elsa3ConversionDiagnostics.NodeId(loop), Elsa3LoopVariableReferencesRewrite.CurrentValueVariables[typeKey], variable);
            body.Slots.Insert(0, new Elsa3SlotChild(ActivitiesSlot, null, write.Node));
            (body.Node.Activities ??= []).Insert(0, write.Node);
        }
    }

    /// <summary>The Sequence that is the loop's body, put around the body when that is another activity or missing.</summary>
    private static async ValueTask<Elsa3NodePlan?> FindOrAddBodySequenceAsync(
        Elsa3ConversionPlan plan, Elsa3NodePlan loop, string bodySlot, Elsa3ActivityResolver resolver, CancellationToken cancellationToken)
    {
        var body = loop.Slots.Select(slot => slot.Child).OfType<Elsa3Activity>().Select(plan.Find).FirstOrDefault();
        if (body?.Resolved?.ActivityTypeKey == SequenceType)
            return body;

        var resolution = await resolver.ResolveCatalogTypeKeyAsync(SequenceType, cancellationToken);
        if (resolution.Activity is not { } sequenceType)
        {
            if (resolution.Failure is { } failure)
                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.Error(plan, loop, failure.Code, failure.Message, failure.Guidance));
            return null;
        }

        var sequence = Add(plan, loop, "pass", SequenceType, sequenceType, loop.Node);
        loop.Slots.Clear();
        loop.Slots.Add(new Elsa3SlotChild(bodySlot, null, sequence.Node));
        loop.Node.Activities = [sequence.Node];
        if (body is not null)
        {
            sequence.Slots.Add(new Elsa3SlotChild(ActivitiesSlot, null, body.Node));
            sequence.Node.Activities!.Add(body.Node);
            body.Parent = sequence.Node;
        }

        return sequence;
    }

    /// <summary>The declaration nearest to the loop: on a container around it, else on the workflow.</summary>
    private static LoopVariable? FindVariable(Elsa3ConversionPlan plan, Elsa3NodePlan loop, string id)
    {
        for (var container = loop.Parent; container is not null; container = plan.Find(container)?.Parent)
            if (plan.Find(container)?.Variables.Select(variable => variable.Definition).FirstOrDefault(variable => StringComparer.Ordinal.Equals(variable.ReferenceKey, id)) is { } declared)
                return new(declared.Name, declared.Type, Elsa3ConversionDiagnostics.NodeId(container));

        return plan.WorkflowVariableTypes.FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Key.Id, id)) is { Key: { } workflowVariable, Value: var type }
            ? new(workflowVariable.Name, type, VariableReference.WorkflowScopeId)
            : null;
    }

    /// <summary>The loop's own value, converted to the variable's type as Elsa 3 did where the types can differ.</summary>
    private static JsonElement CurrentValue(string loopId, string loopVariable, LoopVariable variable)
    {
        var read = $"variables.{loopVariable}";
        var converted = loopVariable == "index" && variable.Type is { Alias: "Int32", CollectionKind: CollectionKind.Single }
            ? null
            : Elsa3ValueConversion.Apply(read, read, variable.Type, $"variable '{variable.Name}'");
        object expression = converted is null
            ? new { type = "Variable", value = new { declaringScopeId = loopId, referenceKey = loopVariable } }
            : new
            {
                type = "JavaScript",
                value = new ExpressionDefinition("JavaScript", converted, variable.Type,
                    new Dictionary<string, ExpressionParameterBinding>(StringComparer.Ordinal)
                    {
                        [loopVariable] = new VariableExpressionParameterBinding(loopId, loopVariable)
                    },
                    JsonSerializer.SerializeToElement(new { }, JsonBaseline.Options),
                    ExpressionCapabilityProfiles.BindingReadonlyV1)
            };
        return JsonSerializer.SerializeToElement(new { typeName = variable.Type.Alias, expression }, JsonBaseline.Options);
    }

    private static Elsa3NodePlan Add(Elsa3ConversionPlan plan, Elsa3NodePlan loop, string suffix, string type, Elsa3ResolvedActivity resolved, Elsa3Activity parent)
    {
        var nodeId = plan.UnusedNodeId($"{Elsa3ConversionDiagnostics.NodeId(loop.Node)}.{suffix}");
        var node = new Elsa3Activity { Id = nodeId, NodeId = nodeId, Name = nodeId, Type = type, Activities = [] };
        return plan.Nodes[node] = new Elsa3NodePlan(node, loop.JsonPath, parent) { Resolved = resolved, SynthesizedFrom = (loop.Node, "CurrentValue") };
    }

    private sealed record LoopVariable(string Name, TypeReference Type, string ScopeId);
}
