using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Graph.Design.Services;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Models;
using Xunit;

namespace Elsa.Activities.Graph.Tests;

public sealed partial class GraphActivityProviderTests
{
    [Theory]
    [InlineData("body", "local", false, "body")]
    [InlineData("workflow", "local", true, "body")]
    [InlineData("activity-graph", "local", true, "body")]
    [InlineData("workflow", "own", false, "body")]
    [InlineData("activity-graph", "own", false, "body")]
    [InlineData("body", "own", true, "body")]
    [InlineData("foreign", "local", true, "body")]
    [InlineData("sibling", "local", true, "body")]
    [InlineData("assign", "local", true, "body")]
    [InlineData("body", "missing", true, "body")]
    [InlineData("activity-graph", "local", true, "activity-graph")]
    public async Task Local_set_requires_one_declared_graph_variable_or_native_ancestor_below_the_graph_boundary(string scope, string key, bool refused, string bodyId)
    {
        var provider = new GraphActivityProvider(new TestActivityStructureService
        {
            ScopedVariables = new Dictionary<string, IReadOnlyCollection<VariableDefinition>>
            {
                [bodyId] = [new("local", "Local", new("Decimal"), null, ArgumentValue.FromClr(0m, "Literal"))],
                ["sibling"] = [new("local", "Sibling local", new("Decimal"), null, ArgumentValue.FromClr(0m, "Literal"))]
            }
        }, new ActivityContractAuthoringValidator(new TestContractCapabilityCatalog()));
        var payload = JsonNode.Parse("""
            {"rootActivity":{"nodeId":"body","activityVersionId":"sequence-version","inputs":[],"outputs":[],
              "structure":{"kind":"Sequence","schemaVersion":"1","payload":{"activities":[
                {"nodeId":"assign","activityVersionId":"elsa.intrinsic.set@1","inputs":[{"referenceKey":"value","value":{"expressionType":"Literal","value":3}}],"outputs":[],
                 "intrinsic":{"kind":"set","valueType":{"alias":"Elsa.Any","collectionKind":"Single"},"variable":{"referenceKey":"local","declaringScopeId":"body"}}},
                {"nodeId":"sibling","activityVersionId":"sequence-version","inputs":[],"outputs":[]}
              ]}}},"variables":[{"referenceKey":"own","name":"Own","type":{"alias":"Decimal","collectionKind":"Single"},"storageDriverKey":"elsa.json","initialValue":{"syntax":"Literal","value":0}}],"outputMappings":[]}
            """)!;
        payload["rootActivity"]!["nodeId"] = bodyId;
        var target = payload["rootActivity"]!["structure"]!["payload"]!["activities"]![0]!["intrinsic"]!["variable"]!;
        target["referenceKey"] = key; target["declaringScopeId"] = scope;
        var diagnostics = await provider.ValidateAsync(new(GraphActivityProvider.Key, "1", JsonSerializer.SerializeToElement(payload)), OutcomeContract(("done", "Done")));
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Code == "activity.graph.intrinsic-unsupported");
        Assert.Equal(refused, diagnostics.Any(diagnostic => diagnostic.Code == "activity.graph.set-local-target-invalid"));
        // FR-002: the message names the graph's own variables as valid targets.
        if (refused) Assert.Contains("one declared variable of this activity", Assert.Single(diagnostics, diagnostic => diagnostic.Code == "activity.graph.set-local-target-invalid").Message, StringComparison.Ordinal);
        if (!refused) Assert.Empty(diagnostics);
    }
}
