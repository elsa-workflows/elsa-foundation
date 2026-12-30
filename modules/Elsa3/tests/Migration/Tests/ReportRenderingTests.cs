using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Elsa.Workflows.Design.Validations.Core.SuspectedSecrets;
using Elsa3.Mapping.Services;
using Elsa3.Migration.Tooling.Report;
using Elsa3.Models;
using Json.Schema;
using static Elsa3.Migration.Tests.ReportBuilderTests;

namespace Elsa3.Migration.Tests;

public sealed class ReportRenderingTests
{
    [Fact]
    public void Built_reports_validate_against_the_schema()
    {
        foreach (var report in SampleReports())
            AssertValid(ReportJson.Serialize(report));
    }

    [Fact]
    public void Computed_targets_are_written_once_each_in_order_and_left_out_when_there_are_none()
    {
        // Spec 1255 FR-020.
        var without = JsonNode.Parse(ReportJson.Serialize(ReportBuilder.Build(ReportBuilderTests.Input([]))))!;
        var input = ReportBuilderTests.Input([]) with
        {
            ComputedTargets = [new ReportComputedTarget("b", "n1"), new ReportComputedTarget("a", "n2"), new ReportComputedTarget("a", "n1"), new ReportComputedTarget("a", "n1")]
        };
        var json = ReportJson.Serialize(ReportBuilder.Build(input));
        var with = JsonNode.Parse(json)!;

        Assert.False(without.AsObject().ContainsKey("computedTargets"));
        Assert.Equal(
            ["a/n1", "a/n2", "b/n1"],
            with["computedTargets"]!.AsArray().Select(target => $"{(string?)target!["definitionId"]}/{(string?)target["nodeId"]}"));
        Assert.Equal("starts a workflow chosen at run time; the export cannot show which", (string?)with["computedTargets"]![0]!["note"]);
        AssertValid(json);
    }

    [Fact]
    public void Suspected_secrets_are_written_in_order_beside_the_findings_and_change_neither_the_bucket_nor_the_exit_code()
    {
        static ReportSuspectedSecret Secret(string definitionId, string path) =>
            new(definitionId, definitionId, 1, definitionId + "-v1", "Acme.Call", "n1", "password", path, SuspectedSecretKinds.NamedValue);
        var report = ReportBuilder.Build(Input([Definition("a")]) with { SuspectedSecrets = [Secret("b", "$.x"), Secret("a", "$.y"), Secret("a", "$.x"), Secret("a", "$.x")] });

        Assert.Equal([("a", "$.x"), ("a", "$.y"), ("b", "$.x")], report.SuspectedSecrets.Findings.Select(secret => (secret.DefinitionId, secret.Path)));
        Assert.Equal((0, ReportBuilder.ConvertAsIs), (report.ExitCode, Assert.Single(report.Definitions).Bucket));
        Assert.Contains("no findings does not prove", report.SuspectedSecrets.Note, StringComparison.Ordinal);
        AssertValid(ReportJson.Serialize(report));
    }

    [Fact]
    public void Elsa_4s_own_message_is_withheld_only_on_a_definition_with_a_suspected_secret()
    {
        const string message = "Unknown tag 'madeUpSentinel'.";
        var finding = Finding("ELSA4-PUBLISH", FindingSeverity.Error, FindingStage.Publish) with { Message = message, Elsa4Message = true };
        var report = ReportBuilder.Build(Input([Definition("clean", findings: [finding]), Definition("suspect", findings: [finding])]) with
        {
            SuspectedSecrets = [new("suspect", "suspect", 1, "suspect-v1", "Acme.Call", "n1", "text", "$.root.text", SuspectedSecretKinds.NamedValue)]
        });

        Assert.Equal([message, ReportBuilder.WithheldText], report.Definitions.Select(definition => Assert.Single(definition.Findings).Message));
    }

    [Fact]
    public void An_undeclared_name_is_withheld_only_in_the_field_with_the_suspected_credential()
    {
        const string message = "Function 'madeUpSentinel' is not declared.";
        CollectedFinding At(string path) => Finding(Elsa3ImportDiagnosticCodes.HostFunctionMissing, FindingSeverity.Error, FindingStage.Conversion, path) with { Message = message };
        var report = ReportBuilder.Build(Input([Definition("a", findings: [At("/root/password/expression/value"), At("/root/passwordHint/expression/value")])]) with
        {
            SuspectedSecrets = [new("a", "a", 1, "a-v1", "Acme.Call", "n1", "password", "$.root.password", SuspectedSecretKinds.NamedValue)]
        });

        Assert.Equal([ReportBuilder.WithheldText, message], Assert.Single(report.Definitions).Findings.OrderBy(finding => finding.Path, StringComparer.Ordinal).Select(finding => finding.Message));
    }

    [Fact]
    public void The_source_servers_settings_are_recorded_in_the_options_only_when_given()
    {
        var without = JsonNode.Parse(ReportJson.Serialize(ReportBuilder.Build(ReportBuilderTests.Input([]))))!;
        var input = ReportBuilderTests.Input([]) with { SourceTimeZone = "Europe/Amsterdam", SourceHttpTimeout = TimeSpan.FromSeconds(100), AlsoAsWorkflow = ["acme-enrich"] };
        var with = JsonNode.Parse(ReportJson.Serialize(ReportBuilder.Build(input)))!;

        Assert.False(without["options"]!.AsObject().ContainsKey("sourceTimeZone"));
        Assert.False(without["options"]!.AsObject().ContainsKey("sourceHttpTimeout"));
        Assert.False(without["options"]!.AsObject().ContainsKey("alsoAsWorkflow"));
        Assert.Equal("Europe/Amsterdam", (string?)with["options"]!["sourceTimeZone"]);
        Assert.Equal("00:01:40", (string?)with["options"]!["sourceHttpTimeout"]);
        Assert.Equal("acme-enrich", (string?)with["options"]!["alsoAsWorkflow"]![0]);
        AssertValid(ReportJson.Serialize(ReportBuilder.Build(input)));
    }

    [Fact]
    public void Optional_members_are_left_out_not_written_as_null()
    {
        var json = JsonNode.Parse(ReportJson.Serialize(SampleReports().First()))!;
        var finding = json["definitions"]![0]!["findings"]![0]!.AsObject();

        Assert.False(finding.ContainsKey("remedy"));
        Assert.False(finding.ContainsKey("componentKind"));
        Assert.False(finding.ContainsKey("nodeId"));
        Assert.False(finding.ContainsKey("publishStoppedHere"));
        Assert.True(finding.ContainsKey("path"));
        // A required member is written even when null; a reusable has no wrapper, so none is reported.
        Assert.True(json["definitions"]![0]!.AsObject().ContainsKey("exportedTo"));
        Assert.False(json["definitions"]![0]!.AsObject().ContainsKey("wrapperExportedTo"));
    }

    [Fact]
    public void Serialization_is_deterministic()
    {
        var first = ReportJson.Serialize(SampleReports().Last());
        var second = ReportJson.Serialize(SampleReports().Last());

        Assert.Equal(first, second);
        Assert.DoesNotContain((byte)13, first);
    }

    [Fact]
    public void Html_inlines_exactly_the_report_json()
    {
        var json = ReportJson.Serialize(SampleReports().Last());
        var html = Encoding.UTF8.GetString(ReportHtml.Render(json));

        var inlined = ExtractData(html);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(inlined)));
    }

    [Fact]
    public void Html_contains_no_external_url()
    {
        var html = Encoding.UTF8.GetString(ReportHtml.Render(ReportJson.Serialize(SampleReports().Last())));

        Assert.DoesNotMatch(new Regex("(https?:|//[a-z0-9.-]+\\.[a-z]{2,}|src\\s*=|href\\s*=|@import|url\\()", RegexOptions.IgnoreCase), html);
    }

    [Fact]
    public void A_script_closing_tag_in_a_name_cannot_break_the_page()
    {
        const string hostile = "</script><script>alert(1)</script>&amp;";
        var report = ReportBuilder.Build(Input([Definition("x") with { Name = hostile }]));
        var json = ReportJson.Serialize(report);
        var html = Encoding.UTF8.GetString(ReportHtml.Render(json));

        Assert.Equal(2, Regex.Matches(html, "</script>", RegexOptions.IgnoreCase).Count);
        Assert.DoesNotContain("&amp;amp;", html, StringComparison.Ordinal);
        var parsed = JsonNode.Parse(ExtractData(html))!;
        Assert.Equal(hostile, parsed["definitions"]![0]!["name"]!.GetValue<string>());
    }

    private static readonly Lazy<JsonSchema> Schema = new(() => JsonSchema.FromText(ReportJson.ReadSchema()));

    internal static void AssertValid(byte[] reportJson)
    {
        var schema = Schema.Value;
        using var document = JsonDocument.Parse(reportJson);
        var result = schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });

        Assert.True(result.IsValid, string.Join(Environment.NewLine, (result.Details ?? []).Where(detail => detail.Errors is not null)
            .SelectMany(detail => detail.Errors!.Select(error => $"{detail.InstanceLocation}: {error.Value}"))));
    }

    private static string ExtractData(string html)
    {
        var match = Regex.Match(html, "<script type=\"application/json\" id=\"report-data\">(.*?)</script>", RegexOptions.Singleline);
        Assert.True(match.Success);
        return match.Groups[1].Value;
    }


    private static IEnumerable<MigrationReport> SampleReports()
    {
        yield return ReportBuilder.Build(Input([Definition("plain", findings: [Finding(Elsa3ActivityDiagnosticCodes.LiteralKeyRewritten, FindingSeverity.Warning)])]));

        yield return ReportBuilder.Build(Input([
            Definition("root", findings:
            [
                Finding(Elsa3ActivityDiagnosticCodes.UnmappedType, FindingSeverity.Error, componentName: "Acme.SendInvoice") with { NodeId = "n1" },
                Finding("ELSA4-PUBLISH", FindingSeverity.Error, FindingStage.Publish, path: null) with { PublishStoppedHere = true },
            ]),
            Definition("leaf", blockedBy: ["root-v1"], published: false, exportedTo: null) with { IsReusable = true },
        ]) with
        {
            NotConverted = [new ReportVersionReference("root", 0, "root-v0")],
            MissingTargets = [new ReportMissingTarget("absent", ["root"])],
            ComputedTargets = [new ReportComputedTarget("root", "n2"), new ReportComputedTarget("root", "n1"), new ReportComputedTarget("root", "n1")],
            RunFindings = [Finding(Elsa3.Migration.Tooling.Elsa3MigrationToolingCodes.ImportRefused, FindingSeverity.Error, FindingStage.Import, path: null)],
            InputFindings = [new CollectedInputFinding("sub/bad.json", Finding(Elsa3.Migration.Tooling.Elsa3MigrationToolingCodes.InputUnreadable, FindingSeverity.Error, FindingStage.Input, path: null))],
            AllVersions = true,
            Command = "assess"
        });
    }
}
