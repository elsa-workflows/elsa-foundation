using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kernel.Native;

// A conservative exact-declaration/direct-CLR-module fence for this in-memory experiment, not source installation,
// executable dependency-closure identity, a product fingerprint or cross-binary rollout qualification.
internal static class NativeRecoveryMaterial
{
    internal static JsonObject Describe(Workflow workflow)
    {
        var material = new JsonObject
        {
            ["workflow"] = workflow.Id, ["root"] = workflow.Root.Id, ["variables"] = Values.From(workflow.Variables),
            ["parents"] = Values.From(workflow.Parents.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new { p.Key, Parent = p.Value.Id })),
            ["nodes"] = new JsonArray(workflow.Nodes.Values.OrderBy(n => n.Id, StringComparer.Ordinal).Select(DescribeNode).ToArray())
        };
        // The policy changes what an expression or a script yields; a workflow without it describes as before.
        if (workflow.UndefinedAsNull) material["undefinedAsNull"] = true;
        if (workflow.DefaultOnNull) material["defaultOnNull"] = true;
        // The strategy changes what a fault does to the run; a workflow without one describes as before.
        if (workflow.IncidentStrategy is { } strategy) material["incidentStrategy"] = strategy.ToString();
        return material;
    }

    /// <summary>A Switch's cases in order: each label and its condition's binding.</summary>
    internal static JsonArray DescribeCases(Node n) => new(n.Cases.Select(c => (JsonNode?)new JsonObject
    {
        ["Label"] = c.Label,
        ["Condition"] = DescribeBinding(c.Condition),
    }).ToArray());

    /// <summary>A GraphActivity's declaration: its inputs, variables and outputs in order, and its outcome maps by key; null for any other node.</summary>
    internal static JsonObject? DescribeGraph(Node n) => n.Graph is not { } g ? null : new JsonObject
    {
        ["Inputs"] = new JsonArray(g.Inputs.Select(i => (JsonNode?)new JsonObject { ["Name"] = i.Name, ["Storage"] = Values.From(i.Storage), ["Required"] = i.Required, ["Default"] = DescribeBinding(i.Default) }).ToArray()),
        ["Variables"] = new JsonArray(g.Variables.Select(v => (JsonNode?)new JsonObject { ["Name"] = v.Name, ["Storage"] = Values.From(v.Storage), ["Value"] = DescribeBinding(v.Value) }).ToArray()),
        ["Outputs"] = new JsonArray(g.Outputs.Select(o => (JsonNode?)new JsonObject { ["Name"] = o.Name, ["Storage"] = Values.From(o.Storage), ["Value"] = DescribeBinding(o.Value), ["Required"] = o.Required }).ToArray()),
        ["OutcomeMappings"] = new JsonObject(g.OutcomeMappings.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
        ["CompleteOutcomes"] = new JsonObject(g.CompleteOutcomes.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
    };

    /// <summary>A binding as data: its kind and its fields, a host expression's parameters described in turn.</summary>
    internal static JsonObject? DescribeBinding(Binding? b) => b switch
    {
        null => null,
        HostExpressionBinding h => DescribeHost(h),
        ConvertedBinding c => new JsonObject { ["Kind"] = c.GetType().FullName, ["Source"] = DescribeBinding(c.Source), ["Conversion"] = Values.From(c.Conversion), ["Part"] = c.Part },
        _ => new JsonObject { ["Kind"] = b.GetType().FullName, ["Value"] = JsonSerializer.SerializeToNode(b, b.GetType()) },
    };

    private static JsonObject DescribeHost(HostExpressionBinding h)
    {
        var material = new JsonObject
        {
            ["Kind"] = h.GetType().FullName,
            ["Language"] = h.Language, ["Text"] = h.Text, ["ResultType"] = h.ResultType, ["Options"] = h.Options?.DeepClone(),
            ["Parameters"] = new JsonArray(h.Parameters.Select(p => (JsonNode?)new JsonObject { ["Name"] = p.Name, ["Value"] = DescribeBinding(p.Value) }).ToArray()),
        };
        // What the expression may read by a computed name decides what it yields; one without such reads describes as before.
        // A refused read has no variable. Why it is refused is host wording, which may change without changing a run.
        if (h.VariableReads is { } reads)
            material["VariableReads"] = new JsonArray(reads.Select(r => (JsonNode?)new JsonObject { ["Name"] = r.Name, ["Variable"] = r.Variable }).ToArray());
        if (h.BoundaryResultType is { } type)
            material["BoundaryResultType"] = JsonNode.Parse(type.GetRawText());
        return material;
    }

    private static JsonObject DescribeNode(Node n)
    {
        var material = JsonSerializer.SerializeToNode(new
        {
            n.Id, Type = n.Type.AssemblyQualifiedName, Module = n.Type.Module.ModuleVersionId, n.Slot, n.External, n.Background,
            Children = n.Children.Select(c => c.Id).ToArray(), n.Connections,
            Gateways = n.Gateways.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(), Captures = n.Captures.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
            Inputs = n.Inputs.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new
                { p.Key, Kind = p.Value.GetType().FullName, Value = p.Value is HostExpressionBinding or ConvertedBinding ? DescribeBinding(p.Value) : JsonSerializer.SerializeToNode(p.Value, p.Value.GetType()) }).ToArray()
        })!.AsObject();
        if (n.JobTimeout is { } timeout) material["JobTimeoutTicks"] = timeout.Ticks;
        // A capture's conversion is part of what the capture writes; a node without any describes as before.
        if (n.CaptureConversions.Count != 0)
            material["CaptureConversions"] = new JsonObject(n.CaptureConversions.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Values.From(p.Value))));
        // A write's null contract is part of what it writes (#6794); a node without any describes as before.
        if (n.NullContracts.Count != 0)
            material["NullContracts"] = new JsonObject(n.NullContracts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Values.From(p.Value))));
        // A Switch's cases are part of what it is; a node without any describes as before.
        if (n.Cases.Count != 0) material["Cases"] = DescribeCases(n);
        if (n.Graph is not null) material["Graph"] = DescribeGraph(n);
        if (n.OutputAssignment is { } assignment) material["OutputAssignment"] = Values.From(assignment);
        // The workflow state a script may use is part of what it reads and writes (spec 1264); any other node describes as before.
        if (n.Script is { } script) material["Script"] = Values.From(script);
        // An installed activity is part of what a hosted node is; any other node describes as before.
        if (n.Hosted is { } hosted) material["Hosted"] = Values.From(hosted);
        if (n.WorkflowReferencePins.Count != 0)
            material["WorkflowReferencePins"] = Values.From(n.WorkflowReferencePins.OrderBy(pin => pin.Key, StringComparer.Ordinal).ToArray());
        // An installed composite's compiled structure is part of what it is (spec 1265); any other node has none.
        if (n.Structure is { } structure) material["Structure"] = structure.DeepClone();
        if (n.CompositeStartChildren.Count != 0)
            material["CompositeStartChildren"] = Values.From(n.CompositeStartChildren.Select(child => child.Id).ToArray());
        if (n.CompositeDirectStarts.Count != 0)
            material["CompositeDirectStarts"] = Values.From(n.CompositeDirectStarts.Select(child => child.Id).ToArray());
        if (n.CompositeScheduledStartPaths.Count != 0)
            material["CompositeScheduledStartPaths"] = Values.From(n.CompositeScheduledStartPaths.Select(child => child.Id).ToArray());
        return material;
    }
}
