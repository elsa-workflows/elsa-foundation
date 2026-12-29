using System.Text.Json;
using System.Text.Json.Nodes;
using Bpmn.Model;
using Bpmn.Semantics;
using Elsa.Activities.Bpmn.Core;
using Elsa.Activities.Bpmn.Models;

namespace Elsa.Activities.Bpmn.Interchange.Tests;

/// <summary>Builds the BPMN library's validated graph from an imported structure, to prove that the import is valid BPMN.</summary>
internal static class BpmnGraphs
{
    private const BpmnHostCapabilities Capabilities = BpmnHostCapabilities.SubtreeCancellation |
        BpmnHostCapabilities.ScopeSignalling | BpmnHostCapabilities.IterationScopes | BpmnHostCapabilities.ScopeVariables;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static BpmnGraph Build(BpmnAuthoredStructure structure)
    {
        var work = structure.Activities.Select(activity => new BpmnBoundWork(activity.NodeId,
            activity.Structure is { Kind: BpmnActivityIdentities.StructureKind } nested ? Definition(activity.NodeId, nested.Payload) : null));
        return BpmnGraph.Build(Definition("node-p", JsonSerializer.SerializeToElement(structure, Web)), [.. work], Capabilities);
    }

    private static BpmnProcessDefinition Definition(string processId, JsonElement structure)
    {
        var root = JsonObject.Create(structure)!;
        root["processId"] = processId;
        foreach (var element in root["elements"]!.AsArray())
        {
            Rename(element!.AsObject(), "childNodeId", "bindingRef");
            Rename(element.AsObject(), "listenerNodeId", "listenerBindingRef");
        }
        return root.Deserialize<BpmnProcessDefinition>(Web)!;
    }

    private static void Rename(JsonObject element, string from, string to)
    {
        if (element.Remove(from, out var value))
            element[to] = value;
    }
}
