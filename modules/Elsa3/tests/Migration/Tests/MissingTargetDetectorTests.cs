using System.Text;
using Elsa3.Migration.Tooling;
using Elsa3.Models;

namespace Elsa3.Migration.Tests;

public sealed class MissingTargetDetectorTests
{
    [Fact]
    public void Dispatch_and_execute_targets_absent_from_the_export_are_listed()
    {
        var app = Parse(ExportInputTests.Definition("app", 1, rootActivities:
            """
            {"id":"d1","nodeId":"d1","type":"Elsa.DispatchWorkflow","workflowDefinitionId":{"typeName":"String","expression":{"type":"Literal","value":"absent"}}},
            {"id":"d2","nodeId":"d2","type":"Elsa.ExecuteWorkflow","workflowDefinitionId":"present"},
            {"id":"d3","nodeId":"d3","type":"Elsa.DispatchWorkflow","workflowDefinitionId":{"typeName":"String","expression":{"type":"JavaScript","value":"computed SENTINEL-1237"}}}
            """));
        var other = Parse(ExportInputTests.Definition("other", 1, rootActivities:
            """{"id":"d","nodeId":"d","type":"Elsa.BulkDispatchWorkflows","workflowDefinitionId":"absent"}"""));
        var present = Parse(ExportInputTests.Definition("present", 1));

        var missing = MissingTargetDetector.Detect([app, other], [app, other, present]);

        var target = Assert.Single(missing);
        Assert.Equal("absent", target.DefinitionId);
        Assert.Equal(["app", "other"], target.ReferencedBy);
    }

    [Fact]
    public void Steps_whose_target_is_an_expression_are_listed_by_definition_and_node()
    {
        // Spec 1255 FR-020. A literal, a plain string, a blank script and a null are not computed targets.
        var app = Parse(ExportInputTests.Definition("app", 1, rootActivities:
            """
            {"id":"d1","nodeId":"d1","type":"Elsa.DispatchWorkflow","workflowDefinitionId":{"typeName":"String","expression":{"type":"Literal","value":"absent"}}},
            {"id":"d2","nodeId":"d2","type":"Elsa.ExecuteWorkflow","workflowDefinitionId":"present"},
            {"id":"d3","nodeId":"d3","type":"Elsa.DispatchWorkflow","workflowDefinitionId":{"typeName":"String","expression":{"type":"JavaScript","value":"computed SENTINEL-1237"}}},
            {"id":"d4","nodeId":"d4","type":"Elsa.ExecuteWorkflow","workflowDefinitionId":{"typeName":"String","expression":{"type":"JavaScript","value":"  "}}},
            {"id":"d5","nodeId":"d5","type":"Elsa.BulkDispatchWorkflows","workflowDefinitionId":{"typeName":"String","expression":{"type":"JavaScript","value":"return x;"}}},
            {"id":"d6","nodeId":"d6","type":"Elsa.DispatchWorkflow","workflowDefinitionId":null},
            {"id":"w","nodeId":"w","type":"Elsa.WriteLine","workflowDefinitionId":{"typeName":"String","expression":{"type":"JavaScript","value":"return x;"}}}
            """));

        var computed = MissingTargetDetector.ComputedTargets([app]);

        Assert.Equal([("app", "d3"), ("app", "d5")], computed.Select(target => (target.DefinitionId, target.NodeId)));
        Assert.All(computed, target => Assert.Equal("starts a workflow chosen at run time; the export cannot show which", target.Note));
    }

    [Fact]
    public void A_dispatch_in_a_Switch_case_is_listed()
    {
        // #6309: a Switch case's activity is a property of the switch, not one of its listed activities.
        var app = Parse(ExportInputTests.Definition("app", 1, rootActivities:
            """
            {"id":"s","nodeId":"s","type":"Elsa.Switch","version":1,"cases":[{"label":"a","condition":{"typeName":"Boolean","expression":{"type":"JavaScript","value":"true"}},"activity":{"id":"d","nodeId":"d","type":"Elsa.DispatchWorkflow","version":1,"workflowDefinitionId":"absent"}}]}
            """));

        var missing = MissingTargetDetector.Detect([app], [app]);

        Assert.Equal("absent", Assert.Single(missing).DefinitionId);
    }

    private static Elsa3WorkflowDefinition Parse(string json) =>
        ExportInputReader.Parse(Encoding.UTF8.GetBytes(json)).Definitions.Single();
}
