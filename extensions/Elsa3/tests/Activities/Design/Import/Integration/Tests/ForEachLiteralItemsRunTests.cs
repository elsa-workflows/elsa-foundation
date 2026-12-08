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

    // On the kernel host the body's Set Variable faults in every row, the JavaScript control included, so no pass can
    // be read. Once it runs, 'seen' still needs a kernel read: the kernel host serves no workflow variable values.
    [Theory(Skip = "#6664: the run faults at the ForEach body's step 'remember' on the kernel host (workflow Faulted, Workflow1:root:loop:remember=Faulted), in the JavaScript control row as well.")]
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
        Assert.Equal(expected, ReadSeen(await ImportAndRunAsync(Collection(syntax, value))));
    }

    /// <summary>
    /// A loop without a body ran no pass on Elsa 3.6.3 and went on from Done: with each of these, the activity after the
    /// loop recorded <c>after-ran</c>. Items Elsa 4 cannot hold, or that depended on the host's culture, convert to an
    /// empty list, and the converted workflow runs on the same way. The kernel host serves no workflow variable values,
    /// so the test reads the run's timeline: the activity after the loop completed.
    /// </summary>
    [Theory]
    [InlineData("Literal", "\"ab\"")]
    [InlineData("Literal", "\"a\\ud83d\\ude00\"")]
    [InlineData("Object", "2.5")]
    [InlineData("Literal", "\"{\\\"$id\\\":\\\"1\\\",\\\"$values\\\":[{\\\"$ref\\\":\\\"1\\\"}]}\"")]
    public async Task A_loop_without_a_body_runs_on_from_Done(string syntax, string value)
    {
        AssertRanOnFromDone(await ImportAndRunAsync(WithoutBody(Collection(syntax, value))));
    }

    /// <summary>
    /// The empty Flowchart Elsa 3's designer wrote for a Body port left untouched ran no activity either: Elsa 3.6.3 went
    /// on from Done with these items, and the converted workflow does the same.
    /// </summary>
    [Theory]
    [InlineData("Literal", "\"a\\ud83d\\ude00\"")]
    [InlineData("Object", "2.5")]
    public async Task A_loop_with_an_empty_body_runs_on_from_Done(string syntax, string value)
    {
        AssertRanOnFromDone(await ImportAndRunAsync(WithoutBody(Collection(syntax, value), emptyBody: true)));
    }

    // Imports, publishes and runs the collection's workflow to completion.
    private async Task<RunState> ImportAndRunAsync(string collection)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var handle = await host.UploadCollectionJsonAsync(collection);
        var (planId, items) = await host.AnalyzeAsync(handle);
        await host.SelectAsync(handle, planId, SourceVersionId);
        var apply = await host.ApplyAsync(handle, planId, "import-foreach-literal-items", SourceVersionId);
        Assert.True(apply.StatusCode == HttpStatusCode.Created, apply.Body.ToJsonString());
        var item = items.Single(candidate => Elsa3ImportHost.Required(candidate, "sourceVersionId") == SourceVersionId);
        var workflow = await host.PublishWorkflowAsync(Elsa3ImportHost.Required(item, "workflowVersionId"));

        var run = await host.RunAsync(workflow);
        output.WriteLine(run.Describe());

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        return run;
    }

    // The value the workflow left in 'seen'.
    private static string? ReadSeen(RunState run)
    {
        var frame = run.Workflow!.RootVariableFrame ?? throw new Xunit.Sdk.XunitException(run.Describe());
        Assert.True(frame.Values.TryGetValue("seen", out var seen), string.Join(", ", frame.Values.Keys));
        return seen.InlineValue?.GetString();
    }

    // The loop ran no pass and the activity connected to its Done ran: the timeline holds the root, the loop and that activity.
    private static void AssertRanOnFromDone(RunState run)
    {
        Assert.Equal(["Workflow1:root", "Workflow1:root:after", "Workflow1:root:loop"], run.Activities.Select(activity => activity.ExecutableNodeId).Order(StringComparer.Ordinal));
        Assert.All(run.Activities, activity => Assert.True(activity.Status == ActivityExecutionStatus.Completed, run.Describe()));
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

    // The collection with the loop's body removed, or replaced by the empty Flowchart Elsa 3 exported when emptyBody is
    // set, and an activity that records 'after-ran' connected to its Done, as the Elsa 3.6.3 replay ran it.
    private static string WithoutBody(string json, bool emptyBody = false)
    {
        var collection = JsonNode.Parse(json)!.AsArray();
        var root = collection[0]!["root"]!;
        var activities = root["activities"]!.AsArray();
        activities[0]!.AsObject().Remove("body");
        if (emptyBody)
            activities[0]!["body"] = JsonNode.Parse(
                """{"id":"bodyflow","nodeId":"Workflow1:root:loop:bodyflow","type":"Elsa.Flowchart","version":1,"activities":[],"variables":[],"connections":[]}""");
        activities.Add(JsonNode.Parse(
            """{"id":"after","nodeId":"Workflow1:root:after","type":"Elsa.SetVariable","version":1,"variable":{"id":"seen","name":"Seen","typeName":"Object"},"value":{"typeName":"Object","expression":{"type":"JavaScript","value":"return 'after-ran';"}}}"""));
        root["connections"] = JsonNode.Parse("""[{"source":{"activity":"loop","port":"Done"},"target":{"activity":"after","port":"In"}}]""");
        return collection.ToJsonString();
    }
}
