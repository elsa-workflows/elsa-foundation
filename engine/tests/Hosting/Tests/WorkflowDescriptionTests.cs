using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.Model;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class WorkflowDescriptionTests
{
    /// <summary>
    /// A step that waits for a retry holds only the hash of its workflow's description. If a later build describes the same
    /// workflow in other words, it refuses the retry. After 4.0, a new part may only appear in workflows that use it.
    /// </summary>
    [Fact]
    public void The_description_of_a_workflow_stays_the_same_between_builds()
    {
        using var saved = typeof(WorkflowDescriptionTests).Assembly.GetManifestResourceStream("workflow-description.json")!;

        var description = NativeRecoveryMaterial.Describe(WorkflowWithEveryPart());

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(saved), description), $"The description is now:\n{description}");
    }

    private static Workflow WorkflowWithEveryPart()
    {
        var import = new Node("import", typeof(RegisteredLeaf))
        {
            Slot = "Body",
            JobTimeout = TimeSpan.FromSeconds(30),
            Script = new([new("total", "v-total"), new("hidden", null, "Refused.")], ["currentItem"], WorkflowState: true),
            WorkflowReferencePins = new Dictionary<string, ChildSelection> { ["Workflow"] = new("artifact-2", "definition-2", "selection-2") },
            Hosted = new("Tests.Import")
            {
                PinnedVersion = "1.0.0", ResultRequired = true, ProtectedInputs = ["Literal"], Background = new("Timeout", 1000, "TimedOut"),
                Secrets = new Dictionary<string, NativeSecretReference> { ["Password"] = new("mail", "Text", "production") }
            },
            Inputs =
            {
                ["Literal"] = Binding.Literal(new { Number = 1.5, Text = "é" }),
                ["Variable"] = new VariableBinding("v-total", "sum") { Member = new("vat", AbsentAsNull: true) },
                ["Instance"] = Binding.Instance(InstanceField.CorrelationId),
                ["Result"] = new ResultBinding("import", "id") { Member = new("vat") },
                ["Segments"] = new SegmentedResultBinding("import", ["a.b", "c"]),
                ["Expression"] = Binding.Expr("v-total > 1"),
                ["Host"] = new HostExpressionBinding("JavaScript", "args.total", [new("total", Binding.Var("v-total"))], "Double", new() { ["strict"] = true })
                {
                    VariableReads = [new("total", "v-total")], BoundaryResultType = JsonSerializer.SerializeToElement(new { alias = "Double" })
                },
                ["Converted"] = new ConvertedBinding(Binding.Var("v-total"), new(ConversionKind.Json) { Formatted = true, Shape = JsonShape.Scalar, Scalar = "Double" }) { Part = "parameter 'total'" }
            },
            Captures = { ["v-total"] = "sum" },
            CaptureConversions = { ["v-total"] = new(ConversionKind.NumberToText) }
        };
        var output = new Node("output", typeof(SetOutput)) { OutputAssignment = new("Double", "Single"), Inputs = { ["Name"] = "sum", ["Value"] = 1 } };
        var items = new Node("items", typeof(HostedComposite))
        {
            Hosted = new("Tests.Items") { PinnedVersion = "2.0.0" }, Structure = new JsonObject { ["parallel"] = 4 }, Children = { import, output }
        };
        var root = new Node("root", typeof(GraphActivity))
        {
            Graph = new()
            {
                Inputs = [new("order", Required: true, Binding.Literal(7), NativeValueStorage.In("files"))],
                Variables = [new("v-local", Binding.Var("order"), NativeValueStorage.Memory)],
                Outputs = [new("sum", Required: true)],
                OutcomeMappings = new Dictionary<string, string> { ["Done"] = "Imported" },
                CompleteOutcomes = new Dictionary<string, string> { ["complete-1"] = "Skipped" }
            },
            Children = { items }
        };
        return new("artifact-1", root, new Dictionary<string, JsonNode?> { ["v-total"] = 0, ["v-empty"] = null })
        {
            UndefinedAsNull = true, DefaultOnNull = true, IncidentStrategy = IncidentStrategy.ContinueWithIncidents
        };
    }
}
