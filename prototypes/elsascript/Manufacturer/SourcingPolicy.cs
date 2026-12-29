using System.Text.Json;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using ElsaScript;
using ElsaScript.Hosting;

namespace Manufacturer;

// A C#-authored Elsa executable with no script source, interpreter or script activity.
// The public contract describes the ordinary result output that script callers may read.
internal static class SourcingPolicy
{
    internal static PublishedScript Build(int edition)
    {
        const string id = "plant.sourcing";
        var version = edition == 1 ? "1.0.0" : "1.1.0";
        var supplier = edition == 1 ? "Foundry North" : "Foundry West";
        var api = new WorkflowApi("SourcingPolicy", [], new(Shape.Record(new()
        {
            ["supplier"] = new("String")
        })));
        var bindings = new[] { Literal(WorkflowIntrinsicInputKeys.Name, "result", "String"),
            Literal(WorkflowIntrinsicInputKeys.Value, new { supplier }, "Object") };
        var root = new ExecutableNode("policy", "policy", "elsa.intrinsic.setoutput", "1.0.0", WellKnownRuntimeActivityConsumers.Intrinsic,
            JsonSerializer.SerializeToElement(new { kind = "SetOutput", schemaVersion = "1.0.0" }),
            bindings.ToDictionary(i => i.InputKey), new Dictionary<string, string>(), intrinsicKind: WorkflowIntrinsicKind.SetOutput);
        var hash = WorkflowBundle.ContentId(id, version, root, api);
        var identity = new WorkflowExecutableIdentity(hash, id, id + "-" + hash, version, "sha256:" + hash);
        var executable = new WorkflowExecutable(identity, root, new Dictionary<string, WorkflowExecutableResumeTarget>(),
            DateTimeOffset.UnixEpoch, api.Metadata(),
            new WorkflowExecutableInputContract(1, [new WorkflowDeclaredInput("arguments", new TypeReference("Object"), true)]),
            null, new IncidentStrategyReference("Fault", "1"));
        return new(executable, new Dictionary<string, Shape>());
    }

    private static RuntimeInputBinding Literal(string name, object value, string type) =>
        new(name, new ValueTypeDescriptor(type), ValueProtectionPolicy.InstanceInline, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(new ValueTypeDescriptor(type), JsonSerializer.SerializeToElement(value), ValueProtectionPolicy.InstanceInline));
}
