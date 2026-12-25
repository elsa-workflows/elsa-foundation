using Elsa.Activities.Bpmn.Core;
using System.Text.Json;
using Elsa.Activities.Bpmn.Activities;
using Elsa.Activities.Bpmn.Internal;
using Elsa.Activities.Bpmn.Models;
using Elsa.Activities.Primitives.Activities;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Testing;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Xunit;

namespace Elsa.Activities.Bpmn.Tests;

public sealed class BpmnDecisionPublicationTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("exclusiveGateway")]
    [InlineData("inclusiveGateway")]
    public void Authored_decision_retains_conditional_and_default_outcomes(string gatewayType)
    {
        var compiled = Compile("High", gatewayType);
        var decision = Assert.Single(Assert.Single(compiled.ChildSlots).Activities,
            node => node.AuthoredActivityId == "decision");
        Assert.Contains("High", decision.ActivityContract!.Outcomes);
        Assert.Contains("Done", decision.ActivityContract.Outcomes);
    }

    [Fact]
    public void Conditional_names_are_scoped_to_the_bound_decision_and_do_not_relax_other_contracts()
    {
        var compiled = Compile("High", "exclusiveGateway", foreignTaskCondition: true);
        var children = compiled.ChildSlots.Single().Activities;
        Assert.DoesNotContain("High", children.Single(node => node.AuthoredActivityId == "high").ActivityContract!.Outcomes);
        Assert.DoesNotContain("Foreign", children.Single(node => node.AuthoredActivityId == "high").ActivityContract!.Outcomes);
        Assert.DoesNotContain("Foreign", children.Single(node => node.AuthoredActivityId == "decision").ActivityContract!.Outcomes);
    }

    private static ExecutableNode Compile(string outcome, string gatewayType, bool foreignTaskCondition = false)
    {
        var registry = SerializationServices.TypeRegistry();
        var versions = new[]
        {
            RegisteredActivityRow.Of<BpmnProcess>(),
            RegisteredActivityRow.Of<BpmnDecision>(),
            RegisteredActivityRow.Of<WriteLine>()
        }.ToDictionary(version => version.Id);
        ActivityNode Leaf(string id, Type type, string inputKey, string value) => new(id, type.FullName!,
            [new ArgumentState(inputKey, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(value), "Literal"), null, null, null, null)], []);
        var decision = Leaf("decision", typeof(BpmnDecision), "Outcome", outcome);
        var high = Leaf("high", typeof(WriteLine), "text", "High order");
        var low = Leaf("low", typeof(WriteLine), "text", "Default order");
        var structure = new BpmnAuthoredStructure([decision, high, low],
            [new("start", "startEvent"), new("gateway", gatewayType, childNodeId: "decision"),
             new("high-task", "task", childNodeId: "high"), new("low-task", "task", childNodeId: "low"),
             new("high-end", "endEvent"), new("low-end", "endEvent")],
            [new("start-flow", "start", "gateway"), new("high-flow", "gateway", "high-task", conditionOutcome: "High"),
             new("default-flow", "gateway", "low-task", isDefault: true),
             new("high-end-flow", "high-task", "high-end", conditionOutcome: foreignTaskCondition ? "Foreign" : null), new("low-end-flow", "low-task", "low-end")]);
        var root = new ActivityNode("node-bpmn", typeof(BpmnProcess).FullName!, [], [],
            new(BpmnActivityIdentities.StructureKind, BpmnActivityIdentities.StructureSchemaVersion, JsonSerializer.SerializeToElement(structure, Web)));
        var structureService = new DefaultActivityStructureService([new BpmnStructureHandler()]);
        var compiler = new ExecutableNodeCompiler(structureService, registry, new RuntimeInputBindingCompiler(registry),
            new RuntimeOutputCaptureCompiler(new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()])));
        return compiler.CompileRoot(root, new ActivityTreeProjector(structureService).Project(root), versions);
    }
}
