using System.Text.Json;
using Elsa.Activities.Bpmn.Interchange.Services;
using Elsa.Activities.Bpmn.Models;
using Xunit;

namespace Elsa.Activities.Bpmn.Interchange.Tests;

public sealed class BpmnEventDefinitionGraphTests
{
    [Fact]
    public void A_retained_condition_follows_its_reconnected_flow_through_export()
    {
        const string source = """
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" id="defs" targetNamespace="urn:test" expressionLanguage="urn:conditions">
              <process id="p" isExecutable="true"><startEvent id="start"/><endEvent id="end"/>
                <sequenceFlow id="flow" sourceRef="start" targetRef="end"><conditionExpression>amount &gt; 1000</conditionExpression></sequenceFlow>
              </process>
            </definitions>
            """;
        var imported = new BpmnDocumentImporter(new BpmnWorkBinder()).Import(source);
        var structure = imported.ProcessNode.Structure!.Payload.Deserialize<BpmnAuthoredStructure>(SerializerOptions)!;
        var retained = structure.Elements.Single(element => element.ElementId == "start").Properties[BpmnRetainedAuthoring.ConditionExpressionPrefix + "flow"];
        Assert.Equal("urn:conditions", JsonDocument.Parse(retained).RootElement.GetProperty("language").GetString());

        var reconnected = new BpmnAuthoredStructure(elements: structure.Elements.Append(new BpmnElement("new-source", BpmnElementTypes.StartEvent)).ToArray(),
            sequenceFlows: [new BpmnSequenceFlow("flow", "new-source", "end")]);
        var exported = new BpmnDocumentExporter().Export(imported.ProcessNode with
        {
            Structure = new(imported.ProcessNode.Structure!.Kind, imported.ProcessNode.Structure.SchemaVersion,
                JsonSerializer.SerializeToElement(reconnected, SerializerOptions))
        });
        var xml = System.Xml.Linq.XDocument.Parse(exported);
        System.Xml.Linq.XNamespace bpmn = Bpmn;
        var edge = xml.Descendants(bpmn + "sequenceFlow").Single(element => (string?)element.Attribute("id") == "flow");
        Assert.Equal("new-source", (string?)edge.Attribute("sourceRef"));
        Assert.Equal("amount > 1000", edge.Element(bpmn + "conditionExpression")!.Value);
    }

    private const string Bpmn = "http://www.omg.org/spec/BPMN/20100524/MODEL";
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private const string Document = $$"""
        <definitions xmlns="{{Bpmn}}" id="defs" targetNamespace="https://example.org">
          <message id="msg-order" name="order-placed" />
          <signal id="sig-cancel" name="cancel-requested" />
          <message id="msg-ship" name="order-shipped" />
          <process id="p" isExecutable="true">
            <startEvent id="start-msg"><messageEventDefinition messageRef="msg-order" /></startEvent>
            <startEvent id="start-sig"><signalEventDefinition signalRef="sig-cancel" /></startEvent>
            <startEvent id="start-timer"><timerEventDefinition><timeCycle>PT5M</timeCycle></timerEventDefinition></startEvent>
            <intermediateCatchEvent id="catch-msg"><messageEventDefinition messageRef="msg-ship" /></intermediateCatchEvent>
            <endEvent id="end" />
            <sequenceFlow id="f1" sourceRef="start-msg" targetRef="catch-msg" />
            <sequenceFlow id="f2" sourceRef="start-sig" targetRef="catch-msg" />
            <sequenceFlow id="f3" sourceRef="start-timer" targetRef="catch-msg" />
            <sequenceFlow id="f4" sourceRef="catch-msg" targetRef="end" />
          </process>
        </definitions>
        """;

    [Fact]
    public void Imported_event_definitions_are_a_valid_graph()
    {
        var structure = new BpmnDocumentImporter(new BpmnWorkBinder()).Import(Document)
            .ProcessNode.Structure!.Payload.Deserialize<BpmnAuthoredStructure>(SerializerOptions)!;

        // The catch event binds its synthesized child, and the event-defined starts stay without one.
        var graph = BpmnGraphs.Build(structure);
        Assert.Equal(["start-msg", "start-sig", "start-timer"], graph.StartEvents.Select(element => element.ElementId).Order());
        Assert.All(graph.StartEvents, element => Assert.Null(element.BindingRef));
        Assert.Equal("node-catch-msg", graph.Elements.Single(element => element.ElementId == "catch-msg").BindingRef);
    }
}
