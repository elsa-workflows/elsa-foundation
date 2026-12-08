using System.Text.Json;
using Elsa3.Migration.Tests.Support;
using Elsa3.Migration.Tooling;

namespace Elsa3.Migration.Tests;

/// <summary>
/// #6242: a definition that uses a refused reusable workflow stays blocked, but one inventory run still lists its own
/// findings, directly and through a chain of reusables, each once.
/// </summary>
[Collection(nameof(CompositionCollection))]
public sealed class BlockedDependentFindingsTests
{
    private const string Unmapped = "ELS3-ACTIVITY-UNMAPPED-TYPE";
    private const string FunctionMissing = "ELS3-JS-HOST-FUNCTION-MISSING";
    private const string Blocked = "ELS3-RECONCILE-BLOCKED-BY-DEPENDENCY";
    private const string FinishUnsupported = "ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED";
    private const string OutcomeUnmapped = "ELS3-ACTIVITY-GRAPH-OUTCOME-UNMAPPED";

    [Fact]
    public async Task A_workflow_using_a_refused_reusable_reports_its_own_findings()
    {
        using var host = new TestHostFolder();
        var export = Export(host,
            ("refused.json", RefusedReusable("acme-refused")),
            ("consumer.json", Definition("acme-consumer", reusable: false,
                [ReusableNode("UseRefused", "acme-refused"), UnknownNode("Unknown", "Acme.Unknown"), ScriptNode("Script", "return someFunction();")])));

        using var report = await InventoryAsync(host, export);

        var definitions = Definitions(report.RootElement);
        var consumer = definitions["acme-consumer"];
        Assert.Equal(["acme-refused-v1"], BlockedBy(consumer));
        var findings = Findings(consumer);
        Assert.Single(findings, finding => finding.Code == Blocked);
        Assert.Contains((Unmapped, "Acme.Unknown"), findings);
        Assert.Contains((FunctionMissing, "someFunction"), findings);
        Assert.Contains(FinishUnsupported, Findings(definitions["acme-refused"]).Select(finding => finding.Code));
        AssertEachFindingOnce(report.RootElement, ("Acme.Unknown", "acme-consumer"), ("someFunction", "acme-consumer"));
    }

    [Fact]
    public async Task A_chain_through_a_reusable_with_findings_of_its_own_reports_every_link()
    {
        using var host = new TestHostFolder();
        var export = Export(host,
            ("refused.json", RefusedReusable("acme-refused")),
            ("middle.json", Definition("acme-middle", reusable: true,
                [ReusableNode("UseRefused", "acme-refused"), ScriptNode("Script", "return someFunction();")])),
            ("outer.json", Definition("acme-outer", reusable: false,
                [ReusableNode("UseMiddle", "acme-middle"), UnknownNode("Unknown", "Acme.Unknown")])));

        using var report = await InventoryAsync(host, export);

        var definitions = Definitions(report.RootElement);
        var middle = Findings(definitions["acme-middle"]);
        var outer = Findings(definitions["acme-outer"]);
        Assert.Contains((FunctionMissing, "someFunction"), middle);
        Assert.Contains((Unmapped, "Acme.Unknown"), outer);
        Assert.Equal(["acme-refused-v1"], BlockedBy(definitions["acme-middle"]));
        // The middle reusable now has a finding of its own, so it is a root behind the outer workflow too.
        Assert.Equal(["acme-middle-v1", "acme-refused-v1"], BlockedBy(definitions["acme-outer"]));
        AssertEachFindingOnce(report.RootElement, ("Acme.Unknown", "acme-outer"), ("someFunction", "acme-middle"));
    }

    [Fact]
    public async Task A_chain_through_a_clean_reusable_names_only_the_refused_root()
    {
        using var host = new TestHostFolder();
        var export = Export(host,
            ("refused.json", RefusedReusable("acme-refused")),
            ("middle.json", Definition("acme-middle", reusable: true, [ReusableNode("UseRefused", "acme-refused")])),
            ("outer.json", Definition("acme-outer", reusable: false,
                [ReusableNode("UseMiddle", "acme-middle"), ScriptNode("Script", "return someFunction();")])));

        using var report = await InventoryAsync(host, export);

        var definitions = Definitions(report.RootElement);
        Assert.Equal([Blocked], Findings(definitions["acme-middle"]).Where(NotRoutine).Select(finding => finding.Code));
        Assert.Equal(["acme-refused-v1"], BlockedBy(definitions["acme-outer"]));
        Assert.Contains((FunctionMissing, "someFunction"), Findings(definitions["acme-outer"]));
        AssertEachFindingOnce(report.RootElement, ("someFunction", "acme-outer"));
    }

    [Fact]
    public async Task Routing_on_an_outcome_only_the_refused_reusables_contract_could_settle_is_not_reported()
    {
        using var host = new TestHostFolder();
        var export = Export(host,
            ("refused.json", RefusedReusable("acme-refused")),
            ("consumer.json", Definition("acme-consumer", reusable: false,
                [ReusableNode("UseRefused", "acme-refused"), UnknownNode("Unknown", "Acme.Unknown")],
                [Connection("UseRefused", "Escalated", "Unknown")])));

        using var report = await InventoryAsync(host, export);

        var findings = Findings(Definitions(report.RootElement)["acme-consumer"]);
        Assert.Contains((Unmapped, "Acme.Unknown"), findings);
        Assert.DoesNotContain(findings, finding => finding.Code == OutcomeUnmapped);
    }

    [Fact]
    public async Task A_refused_reusable_with_an_untyped_input_does_not_stop_the_analysis()
    {
        using var host = new TestHostFolder();
        var export = Export(host,
            ("refused.json", RefusedReusable("acme-refused", inputs: """[{ "name": "Rate", "displayName": "Rate", "type": "" }]""")),
            ("consumer.json", Definition("acme-consumer", reusable: false,
                [ReusableNode("UseRefused", "acme-refused"), ScriptNode("Script", "return someFunction();")])));

        using var report = await InventoryAsync(host, export);

        var consumer = Definitions(report.RootElement)["acme-consumer"];
        Assert.Equal(["acme-refused-v1"], BlockedBy(consumer));
        Assert.Contains((FunctionMissing, "someFunction"), Findings(consumer));
    }

    [Fact]
    public async Task A_reusable_in_a_ForEach_body_is_a_dependency_not_a_component_to_build()
    {
        // #6309: the loop's body is a property of the ForEach, not one of its listed activities.
        using var host = new TestHostFolder();
        var loop = $$"""
            {
              "id": "Loop", "nodeId": "Workflow1:Loop", "name": "Loop", "type": "Elsa.ForEach", "version": 1,
              "items": { "typeName": "Object", "expression": { "type": "Literal", "value": "[1]" } },
              "body": {{ReusableNode("UseRefused", "acme-refused")}}
            }
            """;
        var export = Export(host,
            ("refused.json", RefusedReusable("acme-refused")),
            ("consumer.json", Definition("acme-consumer", reusable: false, [loop])));

        using var report = await InventoryAsync(host, export);

        var consumer = Definitions(report.RootElement)["acme-consumer"];
        Assert.Equal(["acme-refused-v1"], BlockedBy(consumer));
        Assert.DoesNotContain(Findings(consumer), finding => finding.Code == "ELS3-ACTIVITY-UNMAPPED-TYPE");
        Assert.DoesNotContain(report.RootElement.GetProperty("components").EnumerateArray(),
            component => component.GetProperty("name").GetString() == Name("acme-refused"));
    }

    [Fact]
    public async Task A_built_in_Delay_converts_and_publishes()
    {
        // #6308: the CLI composes the module that provides Delay, so it never fails on catalog availability.
        using var host = new TestHostFolder();
        var delay = """
            {
              "id": "Wait", "nodeId": "Workflow1:Wait", "name": "Wait", "type": "Elsa.Delay", "version": 1,
              "timeSpan": { "typeName": "TimeSpan", "expression": { "type": "Literal", "value": "00:00:01" } }
            }
            """;
        var export = Export(host, ("waiter.json", Definition("acme-waiter", reusable: false, [delay])));

        using var report = await InventoryAsync(host, export);

        var waiter = Definitions(report.RootElement)["acme-waiter"];
        Assert.DoesNotContain(Findings(waiter), finding => finding.Code == "ELS3-ACTIVITY-VERSION-UNAVAILABLE");
        Assert.True(waiter.GetProperty("published").GetBoolean(), waiter.GetRawText());
    }

    private static void AssertEachFindingOnce(JsonElement root, params (string Component, string DefinitionId)[] expected)
    {
        var components = root.GetProperty("components").EnumerateArray()
            .ToDictionary(component => component.GetProperty("name").GetString()!, component => component);
        Assert.Equal(expected.Length, components.Count);
        foreach (var (component, definitionId) in expected)
        {
            Assert.Equal(1, components[component].GetProperty("usages").GetInt32());
            Assert.Equal([definitionId], components[component].GetProperty("definitions").EnumerateArray().Select(item => item.GetString()));
        }

        foreach (var definition in root.GetProperty("definitions").EnumerateArray())
        {
            var codes = definition.GetProperty("findings").EnumerateArray().Select(finding => finding.GetRawText()).ToArray();
            Assert.Equal(codes.Distinct().Count(), codes.Length);
        }
    }

    // Elsa 4 refuses a workflow that dispatches an unpublished workflow, and publishes a reusable that does. The report
    // says so on the reusable, so the two cases read as one rule: the target has to publish.
    [Fact(Skip = "#6664: the kernel host refuses the converted Dispatch Workflow's 'CancelChildOnParentCancellation' value ('this host always cancels a waited child with its parent'), so a workflow that dispatches does not publish.")]
    public async Task A_published_reusable_that_starts_a_workflow_the_run_did_not_publish_is_warned()
    {
        using var host = new TestHostFolder();
        var export = Export(host,
            ("broken.json", Definition("acme-broken", reusable: false, [UnknownNode("Unknown", "Acme.Unknown")])),
            ("sound.json", Definition("acme-sound", reusable: false, [ScriptNode("Script", "return 1;")])),
            ("notify.json", Definition("acme-notify", reusable: true, [DispatchNode("Start", "acme-broken"), DispatchNode("StartSound", "acme-sound")])),
            ("orders.json", Definition("acme-orders", reusable: false, [ReusableNode("Use", "acme-notify")])));

        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export);

        Assert.Null(result.Refusal);
        using var report = FixtureRun.ReadReport(output);
        var notify = Definitions(report.RootElement)["acme-notify"];
        Assert.True(notify.GetProperty("published").GetBoolean());
        var warning = Assert.Single(notify.GetProperty("findings").EnumerateArray(),
            finding => finding.GetProperty("code").GetString() == "ELS3-MIGRATION-REUSABLE-DISPATCH-TARGET-NOT-PUBLISHED");
        Assert.Equal("warning", warning.GetProperty("severity").GetString());
        Assert.Equal("$.root.activities[0]", warning.GetProperty("path").GetString());
        Assert.Contains("definition id 'acme-broken', source version 'acme-broken-v1'", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.StartsWith("Fix the findings of the definition with source version id 'acme-broken-v1'", warning.GetProperty("guidance").GetString(), StringComparison.Ordinal);
        // Nothing stops a workflow that uses the reusable either: it publishes, which is why the warning is needed.
        Assert.True(Definitions(report.RootElement)["acme-orders"].GetProperty("published").GetBoolean());
    }

    // Publication stops at the first target that is not published. The report names every target the workflow starts
    // itself that was not published, apart from the root causes, which can lie further down; and it counts the findings
    // that need an edit apart from those that only say "a dependency was not published".
    [Fact]
    public async Task Every_direct_unpublished_target_is_named_apart_from_the_root_cause()
    {
        using var host = new TestHostFolder();
        var export = Export(host,
            ("one.json", Definition("acme-broken-one", reusable: false, [UnknownNode("Unknown", "Acme.Unknown")])),
            ("two.json", Definition("acme-broken-two", reusable: false, [UnknownNode("Unknown", "Acme.Unknown")])),
            ("orchestrator.json", Definition("acme-orchestrator", reusable: false, [DispatchNode("StartOne", "acme-broken-one"), DispatchNode("StartTwo", "acme-broken-two")])),
            ("start.json", Definition("acme-start", reusable: false, [DispatchNode("Start", "acme-orchestrator")])));

        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Assess, export);

        Assert.Null(result.Refusal);
        using var report = FixtureRun.ReadReport(output);
        var definitions = Definitions(report.RootElement);
        Assert.Equal(["acme-broken-one-v1", "acme-broken-two-v1"], Direct(definitions["acme-orchestrator"]));
        Assert.Equal(["acme-broken-one-v1", "acme-broken-two-v1"], BlockedBy(definitions["acme-orchestrator"]));
        // The start workflow waits for the orchestrator; what has to be fixed lies two levels down.
        Assert.Equal(["acme-orchestrator-v1"], Direct(definitions["acme-start"]));
        Assert.Equal(["acme-broken-one-v1", "acme-broken-two-v1"], BlockedBy(definitions["acme-start"]));
        Assert.Empty(Direct(definitions["acme-broken-one"]));

        var byCategory = report.RootElement.GetProperty("summary").GetProperty("byCategory");
        var mustFix = byCategory.GetProperty("mustFix").GetInt32();
        var needEdit = byCategory.GetProperty("mustFixNotBlocked").GetInt32();
        // Two findings need an edit (the unknown activity in each broken workflow); the other two only wait.
        Assert.Equal(2, needEdit);
        Assert.Equal(4, mustFix);

        static string[] Direct(JsonElement definition) =>
            definition.GetProperty("directlyBlockedBy").EnumerateArray().Select(item => item.GetString()!).ToArray();
    }

    // Import findings give a JSON pointer into the Elsa 3 definition; the report writes every such path in the conversion's notation.
    [Theory]
    [InlineData("/root/activities/3", "$.root.activities[3]")]
    [InlineData("/root/activities/3/body/activities/0/workflowDefinitionId", "$.root.activities[3].body.activities[0].workflowDefinitionId")]
    [InlineData("/inputs/2", "$.inputs[2]")]
    [InlineData("/root/a~1b/c d", "$.root['a/b']['c d']")]
    [InlineData("$.root.activities[3]", "$.root.activities[3]")]
    [InlineData(null, null)]
    public void A_report_path_has_one_notation(string? path, string? expected) =>
        Assert.Equal(expected, Elsa3.Migration.Tooling.Report.ReportBuilder.SourcePath(path));

    // A publish finding of Elsa 4's own may point into the Elsa 4 draft: that pointer is no path in the source and stays.
    [Theory]
    [InlineData(false, "$.root.activities[3]")]
    [InlineData(true, "/root/activities/3")]
    public void Only_a_path_in_the_source_is_rewritten(bool elsa4Message, string expected)
    {
        var finding = Elsa3.Migration.Tooling.Report.ReportBuilder.Classify(new Elsa3.Migration.Tooling.Report.CollectedFinding(
            Unmapped, Elsa3.Migration.Tooling.Report.FindingSeverity.Error, Elsa3.Migration.Tooling.Report.FindingStage.Publish,
            "/root/activities/3", null, "message", null, Elsa4Message: elsa4Message));

        Assert.Equal(expected, finding.Path);
    }

    [Fact(Skip = "#6664: the kernel host refuses the converted Dispatch Workflow's 'CancelChildOnParentCancellation' value ('this host always cancels a waited child with its parent'), so a workflow that dispatches does not publish.")]
    public async Task A_dispatch_workflow_with_a_computed_target_converts_with_a_warning_and_is_listed_in_the_report()
    {
        // Spec 1255 FR-018 to FR-020: the expression is carried as the target; the report names the step, not the script.
        using var host = new TestHostFolder();
        var export = Export(host, ("computed.json", Definition("acme-computed", reusable: false, [DispatchNode("Start", null)],
            variables: $"[{AcmeAssessment.Variable("v1", "Settings", "Object")}]")));

        using var report = await InventoryAsync(host, export);

        // The converted definition goes through publication: a JavaScript binding on the target is accepted there.
        Assert.True(Definitions(report.RootElement)["acme-computed"].GetProperty("published").GetBoolean());
        var findings = Definitions(report.RootElement)["acme-computed"].GetProperty("findings").EnumerateArray().ToArray();
        Assert.DoesNotContain(findings, finding => finding.GetProperty("severity").GetString() == "error");
        var warning = Assert.Single(findings, finding => finding.GetProperty("code").GetString() == "ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED");
        Assert.Equal("warning", warning.GetProperty("severity").GetString());
        Assert.Equal("$.root.activities[0].workflowDefinitionId", warning.GetProperty("path").GetString());

        var computed = Assert.Single(report.RootElement.GetProperty("computedTargets").EnumerateArray());
        Assert.Equal("acme-computed", computed.GetProperty("definitionId").GetString());
        Assert.Equal("Workflow1:Start", computed.GetProperty("nodeId").GetString());
        Assert.Equal("starts a workflow chosen at run time; the export cannot show which", computed.GetProperty("note").GetString());
        Assert.Empty(report.RootElement.GetProperty("missingTargets").EnumerateArray());
        // The report carries no input text (spec 1237 FR-019).
        Assert.DoesNotContain("acmeTarget", report.RootElement.GetRawText(), StringComparison.Ordinal);
    }

    private static string DispatchNode(string id, string? target) => $$"""
        {
          "id": "{{id}}", "nodeId": "Workflow1:{{id}}", "name": "{{id}}", "type": "Elsa.DispatchWorkflow", "version": 1,
          "workflowDefinitionId": { "typeName": "String", "expression": {{(target is null ? "{ \"type\": \"JavaScript\", \"value\": \"return getSettings().acmeTarget\" }" : $"{{ \"type\": \"Literal\", \"value\": \"{target}\" }}")}} },
          "waitForCompletion": { "typeName": "Boolean", "expression": { "type": "Literal", "value": "false" } }
        }
        """;

    private static async Task<JsonDocument> InventoryAsync(TestHostFolder host, string export)
    {
        var (result, output) = await FixtureRun.RunAsync(host, MigrationCommand.Inventory, export);
        Assert.Null(result.Refusal);
        return FixtureRun.ReadReport(output);
    }

    private static string Export(TestHostFolder host, params (string File, string Json)[] files)
    {
        var export = Path.Combine(host.Root, "export");
        Directory.CreateDirectory(export);
        foreach (var (file, json) in files)
            File.WriteAllText(Path.Combine(export, file), json);
        return export;
    }

    private static Dictionary<string, JsonElement> Definitions(JsonElement root) =>
        root.GetProperty("definitions").EnumerateArray()
            .ToDictionary(definition => definition.GetProperty("definitionId").GetString()!, definition => definition);

    private static string[] BlockedBy(JsonElement definition) =>
        definition.GetProperty("blockedBy").EnumerateArray().Select(item => item.GetString()!).ToArray();

    private static List<(string Code, string? ComponentName)> Findings(JsonElement definition) =>
        definition.GetProperty("findings").EnumerateArray()
            .Select(finding => (finding.GetProperty("code").GetString()!,
                finding.TryGetProperty("componentName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null))
            .ToList();

    private static bool NotRoutine((string Code, string? ComponentName) finding) => finding.Code != "ELS3-NULL-POLICIES";

    // Ends the calling workflow with Finish, which a reusable workflow cannot (ELS3-ACTIVITY-REUSABLE-FINISH-UNSUPPORTED).
    private static string RefusedReusable(string definitionId, string inputs = "[]") => Definition(definitionId, reusable: true,
        [
            """
            {
              "id": "Stop", "nodeId": "Workflow1:Stop", "name": "Stop", "type": "Elsa.Finish", "version": 1
            }
            """
        ],
        inputs: inputs);

    private static string Definition(string definitionId, bool reusable, string[] activities, string[]? connections = null, string variables = "[]", string inputs = "[]") => $$"""
        {
          "id": "{{definitionId}}-v1",
          "definitionId": "{{definitionId}}",
          "name": "{{Name(definitionId)}}",
          "version": 1,
          "toolVersion": "3.6.3.0",
          "variables": {{variables}},
          "inputs": {{inputs}},
          "outputs": [],
          "outcomes": [],
          "customProperties": {},
          "isLatest": true,
          "isPublished": true,
          "options": { "usableAsActivity": {{(reusable ? "true" : "false")}}, "autoUpdateConsumingWorkflows": false },
          "root": {
            "id": "Flowchart1", "nodeId": "Workflow1:Flowchart1", "name": "Flowchart1", "type": "Elsa.Flowchart", "version": 1,
            "activities": [{{string.Join(",", activities)}}],
            "connections": [{{string.Join(",", connections ?? [])}}],
            "variables": []
          }
        }
        """;

    private static string ReusableNode(string id, string targetDefinitionId) => $$"""
        {
          "id": "{{id}}", "nodeId": "Workflow1:{{id}}", "name": "{{id}}", "type": "{{Name(targetDefinitionId)}}", "version": 1,
          "workflowDefinitionId": "{{targetDefinitionId}}",
          "workflowDefinitionVersionId": "{{targetDefinitionId}}-v1",
          "latestAvailablePublishedVersion": 1,
          "latestAvailablePublishedVersionId": "{{targetDefinitionId}}-v1"
        }
        """;

    private static string UnknownNode(string id, string type) => $$"""
        { "id": "{{id}}", "nodeId": "Workflow1:{{id}}", "name": "{{id}}", "type": "{{type}}", "version": 1 }
        """;

    private static string ScriptNode(string id, string script) => $$"""
        {
          "id": "{{id}}", "nodeId": "Workflow1:{{id}}", "name": "{{id}}", "type": "Elsa.RunJavaScript", "version": 1,
          "script": { "typeName": "String", "expression": { "type": "Literal", "value": "{{script}}" } }
        }
        """;

    private static string Connection(string source, string port, string target) => $$"""
        { "source": { "activity": "{{source}}", "port": "{{port}}" }, "target": { "activity": "{{target}}", "port": "In" }, "vertices": [] }
        """;

    // Elsa 3 names a reusable's activity type after the definition's name.
    private static string Name(string definitionId) =>
        string.Concat(definitionId.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
