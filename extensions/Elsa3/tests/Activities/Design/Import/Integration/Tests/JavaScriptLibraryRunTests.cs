using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Scripting.Activities;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// Spec 1252 on the kernel host: the operator's JavaScript library, configured in the shell's settings as an operator
/// does, and the two places a script runs: a Run JavaScript body and a JavaScript input expression. The real path:
/// import or submit, publish, and a run on the kernel. Each script throws unless the library function ran on the
/// script's own object (FR-010) and gave its value, so a completed run is the proof.
/// </summary>
public sealed class JavaScriptLibraryRunTests(ITestOutputHelper output)
{
    private const string LibraryText =
        "function validateAcmeOrder(order, results) { if (!acmeValueAt(order, \"id\")) results.errors.push({ path: \"id\", message: \"missing\" }); }\n" +
        "function acmeValueAt(order, name) { return order[name]; }\n" +
        "function acmeOrderLabel(id) { return \"Acme order \" + id; }\n";

    private static readonly (string Namespace, string Text)[] Library = [("acme", LibraryText)];

    /// <summary>The statements both places run; <paramref name="prefix"/> is <c>acme.</c> in Elsa 4 and empty in Elsa 3, whose host injected the functions as globals.</summary>
    private static string Statements(string prefix) =>
        "const results = { errors: [] }; " +
        $"{prefix}validateAcmeOrder({{}}, results); " +
        "if (results.errors.length !== 1) throw new Error('validateAcmeOrder left the results of its caller unchanged'); " +
        $"const label = {prefix}acmeOrderLabel(42); " +
        "if (label !== 'Acme order 42') throw new Error('acmeOrderLabel gave another label'); ";

    /// <summary>US1 scenarios 1 and 2, authored in Elsa 4.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Elsa_4_script_calls_a_function_of_the_operator_s_library(bool inputExpression)
    {
        await using var host = await Elsa3ImportHost.StartAsync(javaScriptLibraries: Library);

        var run = await host.RunAsync(await host.PublishWorkflowAsync(await SubmitAsync(host, inputExpression)));
        output.WriteLine($"{run.Describe()}; fault: {await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId)}");

        Assert.True(run.Workflow.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state => state.AuthoredActivityId == "subject" && state.Status == ActivityExecutionStatus.Completed);
    }

    [Fact]
    public async Task A_published_script_can_call_the_operator_s_library_after_a_host_restart()
    {
        await using var host = await Elsa3ImportHost.StartAsync(javaScriptLibraries: Library);
        var published = await host.PublishWorkflowAsync(await SubmitAsync(host, inputExpression: false));

        await using var restarted = await host.RestartAsync();
        var run = await restarted.RunAsync(published);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state => state.AuthoredActivityId == "subject" && state.Status == ActivityExecutionStatus.Completed);
    }

    /// <summary>US3 scenario 1, then the run: the Elsa 3 script calls the bare name, and the library declares it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_imported_Elsa_3_script_that_calls_an_injected_function_converts_and_runs_with_the_operator_s_library(bool inputExpression)
    {
        await using var host = await Elsa3ImportHost.StartAsync(javaScriptLibraries: Library);
        var source = JsonNode.Parse(Elsa3ImportHost.Collection("null-members-script"))!.AsArray()[0]!.DeepClone();
        var id = inputExpression ? "acme-library-expression" : "acme-library-script";
        source["id"] = $"{id}-v1";
        source["definitionId"] = id;
        source["name"] = id;
        var script = Statements("") + "return label;";
        source["root"] = inputExpression
            ? new JsonObject
            {
                ["id"] = "subject", ["nodeId"] = "subject", ["name"] = "subject", ["type"] = "Elsa.WriteLine", ["version"] = 1,
                ["text"] = new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = "JavaScript", ["value"] = script } }
            }
            : new JsonObject
            {
                ["id"] = "subject", ["nodeId"] = "subject", ["name"] = "subject", ["type"] = "Elsa.RunJavaScript", ["version"] = 1,
                ["script"] = new JsonObject { ["typeName"] = "String", ["expression"] = new JsonObject { ["type"] = "Literal", ["value"] = script } }
            };
        var handle = await host.UploadCollectionJsonAsync(new JsonArray(source).ToJsonString());
        var (plan, items) = await host.AnalyzeAsync(handle);
        var selected = Assert.Single(items);
        var applied = await host.ApplyAsync(handle, plan, $"import-{id}", Elsa3ImportHost.Required(selected, "sourceVersionId"));
        Assert.True(applied.StatusCode == HttpStatusCode.Created, applied.Body.ToJsonString());

        var run = await host.RunAsync(await host.PublishWorkflowAsync(Elsa3ImportHost.Required(selected, "workflowVersionId")));
        output.WriteLine($"{run.Describe()}; fault: {await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId)}");

        Assert.True(run.Workflow.Status == WorkflowExecutionStatus.Completed, run.Describe());
        Assert.Contains(run.Activities, state => state.AuthoredActivityId == "subject" && state.Status == ActivityExecutionStatus.Completed);
    }

    /// <summary>The control for the tests above (US1 scenario 6): the same Elsa 4 scripts on a host without a library do not complete.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Without_a_library_the_same_Elsa_4_script_faults(bool inputExpression)
    {
        await using var host = await Elsa3ImportHost.StartAsync();

        var run = await host.RunAsync(await host.PublishWorkflowAsync(await SubmitAsync(host, inputExpression)));
        var fault = await host.ReadFaultAsync(run.Workflow!.WorkflowExecutionId);
        output.WriteLine($"{run.Describe()}; fault: {fault}");

        Assert.True(run.Workflow.Status == WorkflowExecutionStatus.Faulted, run.Describe());
        Assert.Equal(inputExpression ? "expression.failed" : "javascript.failed", fault);
    }

    /// <summary>US4 scenario 1 (FR-015): the step that read a library function shows the library's namespace and hash.</summary>
    [Theory(Skip = "#6763: the run completes and the step's inspection on the kernel host carries no warnings ('\"warnings\":null'), so the VF-LIB-001 record of the library's namespace and hash is not there.")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_step_that_calls_a_library_function_records_the_library_s_namespace_and_hash(bool inputExpression)
    {
        await using var host = await Elsa3ImportHost.StartAsync(javaScriptLibraries: Library);

        var run = await host.RunAsync(await host.PublishWorkflowAsync(await SubmitAsync(host, inputExpression)));
        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var subject = Assert.Single(run.Activities, state => state.AuthoredActivityId == "subject");
        var inspection = await host.GetJsonAsync(
            $"runtime/workflows/instances/{Uri.EscapeDataString(subject.WorkflowExecutionId)}/activity-executions/{Uri.EscapeDataString(subject.ActivityExecutionId)}");
        output.WriteLine(inspection.ToJsonString());

        var record = Assert.Single(inspection["warnings"]?.AsArray() ?? [], warning => (string?)warning?["code"] == "VF-LIB-001");
        Assert.Equal("acme", (string?)record!["details"]?["namespace"]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(LibraryText))), (string?)record["details"]?["hash"]);
    }

    /// <summary>
    /// An Elsa 4 workflow of one step <c>subject</c> that runs the statements: a Run JavaScript body, or a Write Line
    /// whose text is a JavaScript input expression; returns its version id.
    /// </summary>
    private static async Task<string> SubmitAsync(Elsa3ImportHost host, bool inputExpression)
    {
        var typeKey = inputExpression ? "Elsa.Activities.Primitives.Activities.WriteLine" : typeof(RunJavaScript).FullName!;
        var catalog = await host.GetJsonAsync($"design/activities/definitions?search={Uri.EscapeDataString(typeKey)}");
        var activity = Assert.Single(catalog["items"]!.AsArray(), item => (string?)item?["definition"]?["activityTypeKey"] == typeKey);
        JsonObject input;
        if (inputExpression)
        {
            var expression = new ExpressionDefinition("JavaScript", $"(() => {{ {Statements("acme.")}return label; }})()", new TypeReference("String"),
                new Dictionary<string, ExpressionParameterBinding>(), JsonSerializer.SerializeToElement(new { }), ExpressionCapabilityProfiles.BindingReadonlyV1);
            input = new JsonObject
            {
                ["referenceKey"] = "text",
                ["value"] = new JsonObject
                {
                    ["expressionType"] = "JavaScript",
                    ["value"] = JsonSerializer.SerializeToNode(expression, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                }
            };
        }
        else
        {
            input = new JsonObject
            {
                ["referenceKey"] = "script",
                ["value"] = new JsonObject { ["expressionType"] = "Literal", ["value"] = Statements("acme.") + "return label;" }
            };
        }
        var submitted = await host.PostAsync("design/workflows/definitions/submit", new JsonObject
        {
            ["name"] = inputExpression ? "Acme library call in an input expression" : "Acme library call in a Run JavaScript body",
            ["state"] = new JsonObject
            {
                ["variables"] = new JsonArray(),
                ["inputs"] = new JsonArray(),
                ["outputs"] = new JsonArray(),
                ["rootActivity"] = new JsonObject
                {
                    ["nodeId"] = "subject",
                    ["activityVersionId"] = Elsa3ImportHost.Required(activity, "definition", "headVersionId"),
                    ["outputs"] = new JsonArray(),
                    ["inputs"] = new JsonArray(input)
                }
            }
        });
        return Elsa3ImportHost.Required(submitted, "version", "id");
    }
}
