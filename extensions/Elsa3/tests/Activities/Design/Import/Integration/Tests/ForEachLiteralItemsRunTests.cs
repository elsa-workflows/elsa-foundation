using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Models;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// #6010: an Elsa 3 ForEach whose <c>Items</c> Elsa 3 read as a value imports, publishes and runs the passes Elsa 3 ran.
/// Before #6599 the issue's JSON-array literal faulted with "ForEach collection input JSON value kind 'String' is not an
/// array"; before #6010's fix plain text was refused at import, an Object or Json expression faulted the same way, and a
/// bare array ran no passes. Each expected value is what Elsa 3.6.3 (elsa-core <c>7eac7de6</c>) recorded for the fixture
/// with the same <c>Items</c>: every pass's index, value and JavaScript type, in order.
/// </summary>
public sealed class ForEachLiteralItemsRunTests(ITestOutputHelper output)
{
    private const string SourceVersionId = "foreach-literal-items-v1";

    [Theory]
    [InlineData("Literal", "\"[\\\"acme-a\\\",\\\"acme-b\\\"]\"", "0:acme-a (string);1:acme-b (string);")]
    [InlineData("Literal", "\"acme\"", "0:a (string);1:c (string);2:m (string);3:e (string);")]
    [InlineData("Literal", "\"[1,2.5,true,null]\"", "0:1 (number);1:2.5 (number);2:true (boolean);3:null (object);")]
    [InlineData("Literal", "\"{\\\"$id\\\":\\\"1\\\",\\\"$values\\\":[\\\"acme-a\\\",\\\"acme-b\\\"]}\"", "0:acme-a (string);1:acme-b (string);")]
    [InlineData("Object", "\"acme\"", "0:a (string);1:c (string);2:m (string);3:e (string);")]
    [InlineData("Object", "42", "0:4 (string);1:2 (string);")]
    [InlineData("Json", "\"[\\\"acme-a\\\",\\\"acme-b\\\"]\"", "0:acme-a (string);1:acme-b (string);")]
    // A bare value, without the typed wrapper.
    [InlineData(null, "[\"acme-a\",\"acme-b\"]", "0:acme-a (string);1:acme-b (string);")]
    // The control: a script that returns the list, which converted and ran before #6010.
    [InlineData("JavaScript", "\"return ['acme-a', 'acme-b'];\"", "0:acme-a (string);1:acme-b (string);")]
    public async Task A_literal_collection_runs_the_passes_Elsa_3_ran(string? syntax, string value, string expected)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var handle = await host.UploadCollectionJsonAsync(Collection(syntax, value));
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

    /// <summary>A blank literal faulted the loop on every Elsa 3 run; the import refuses it, with guidance, before any write.</summary>
    [Fact]
    public async Task A_literal_Elsa_3_faulted_on_is_refused_at_import()
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var handle = await host.UploadCollectionJsonAsync(Collection("Literal", "\"\""));
        var (planId, _) = await host.AnalyzeAsync(handle);
        await host.SelectAsync(handle, planId, SourceVersionId);
        var before = await host.CountDesignRowsAsync();

        var apply = await host.ApplyAsync(handle, planId, "import-foreach-blank-items", SourceVersionId);

        output.WriteLine(apply.Body.ToJsonString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, apply.StatusCode);
        var diagnostic = apply.Body["diagnostics"]!.AsArray().Single(item => (string?)item!["code"] == Elsa3ActivityDiagnosticCodes.ValueOutsideContract)!;
        Assert.EndsWith(".items", (string?)diagnostic["path"], StringComparison.Ordinal);
        Assert.Contains("is blank", diagnostic.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("JSON array", diagnostic.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(before.OrderBy(pair => pair.Key), (await host.CountDesignRowsAsync()).OrderBy(pair => pair.Key));
    }

    // The fixture with Items bound to the given expression type and JSON value, or, without a type, set to the bare value.
    private static string Collection(string? syntax, string value)
    {
        var collection = JsonNode.Parse(Elsa3ImportHost.Collection("foreach-literal-items"))!.AsArray();
        var loop = collection[0]!["root"]!["activities"]![0]!;
        if (syntax is null)
            loop["items"] = JsonNode.Parse(value);
        else
        {
            var expression = loop["items"]!["expression"]!;
            expression["type"] = syntax;
            expression["value"] = JsonNode.Parse(value);
        }

        return collection.ToJsonString();
    }
}
