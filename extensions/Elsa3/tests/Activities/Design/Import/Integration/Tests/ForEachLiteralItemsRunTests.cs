using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// #6010: an Elsa 3 ForEach whose <c>Items</c> is a literal imports, publishes and runs the passes Elsa 3 ran, where it
/// used to fault with "ForEach collection input JSON value kind 'String' is not an array". Each expected value is what
/// Elsa 3.6.3 (elsa-core <c>7eac7de6</c>) recorded for the fixture with the same literal: every pass's index, value and
/// JavaScript type, in order.
/// </summary>
public sealed class ForEachLiteralItemsRunTests(ITestOutputHelper output)
{
    private const string SourceVersionId = "foreach-literal-items-v1";

    [Theory]
    [InlineData("[\"acme-a\",\"acme-b\"]", "0:acme-a (string);1:acme-b (string);")]
    [InlineData("acme", "0:a (string);1:c (string);2:m (string);3:e (string);")]
    [InlineData("[1,2.5,true,null]", "0:1 (number);1:2.5 (number);2:true (boolean);3:null (object);")]
    [InlineData("{\"$id\":\"1\",\"$values\":[\"acme-a\",\"acme-b\"]}", "0:acme-a (string);1:acme-b (string);")]
    public async Task A_literal_collection_runs_the_passes_Elsa_3_ran(string literal, string expected)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("foreach-literal-items"))!.AsArray();
        collection[0]!["root"]!["activities"]![0]!["items"]!["expression"]!["value"] = literal;
        var handle = await host.UploadCollectionJsonAsync(collection.ToJsonString());
        var (planId, items) = await host.AnalyzeAsync(handle);
        await host.SelectAsync(handle, planId, SourceVersionId);
        var apply = await host.ApplyAsync(handle, planId, "import-foreach-literal-items", SourceVersionId);
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var item = items.Single(candidate => Elsa3ImportHost.Required(candidate, "sourceVersionId") == SourceVersionId);
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(item, "workflowVersionId"));

        var run = await host.RunAsync(workflow);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Empty(run.Incidents);
        var frame = run.Workflow!.RootVariableFrame ?? throw new Xunit.Sdk.XunitException(run.Describe());
        Assert.True(frame.Values.TryGetValue("seen", out var seen), string.Join(", ", frame.Values.Keys));
        Assert.Equal(expected, seen.InlineValue?.GetString());
    }
}
