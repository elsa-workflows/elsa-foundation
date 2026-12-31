using System.IO.Compression;
using System.Text;
using Elsa3.Migration.Tooling;
using Elsa3.Models;

namespace Elsa3.Migration.Tests;

public sealed class ExportInputTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "elsa3-migration-tests-" + Guid.NewGuid().ToString("N"));

    public ExportInputTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Folder_is_read_recursively_in_ordinal_order_with_input_findings_for_unusable_files()
    {
        Write("b.json", Definition("b", 1));
        Write("a/nested.json", $"[{Definition("n1", 1)},{Definition("n2", 1)}]");
        Write("bad.json", "{ not json SENTINEL-1237");
        Write("other.json", "{\"name\":\"SENTINEL-1237\"}");
        Write("ignored.txt", Definition("x", 1));

        var (input, refusal) = ExportInputReader.Read(_root);

        Assert.Null(refusal);
        Assert.Equal(["a/nested.json", "a/nested.json", "b.json"], input!.Items.Select(item => item.File));
        Assert.Equal(["n1", "n2", "b"], input.Items.Select(item => item.Definition.DefinitionId));
        Assert.Collection(input.InputFindings,
            finding => Assert.Equal(("bad.json", Elsa3MigrationToolingCodes.InputUnreadable), (finding.File, finding.Finding.Code)),
            finding => Assert.Equal(("other.json", Elsa3MigrationDiagnosticCodes.UnsupportedInputKind), (finding.File, finding.Finding.Code)));
        Assert.All(input.InputFindings, finding => Assert.DoesNotContain("SENTINEL-1237", finding.Finding.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Zip_entries_are_read_by_their_entry_path()
    {
        var zip = Path.Combine(_root, "export.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            Add(archive, "z/second.json", Definition("second", 1));
            Add(archive, "first.json", Definition("first", 1));
        }

        var (input, refusal) = ExportInputReader.Read(zip);

        Assert.Null(refusal);
        Assert.Equal(["first.json", "z/second.json"], input!.Items.Select(item => item.File));
    }

    [Fact]
    public void Missing_path_refuses_with_input_missing()
    {
        Assert.Equal(MigrationRefusal.InputMissing, ExportInputReader.Read(Path.Combine(_root, "absent")).Refusal?.Reason);
        Write("plain.json", Definition("a", 1));
        Assert.Equal(MigrationRefusal.InputMissing, ExportInputReader.Read(Path.Combine(_root, "plain.json")).Refusal?.Reason);
    }

    [Fact]
    public void Broken_zip_refuses_with_input_unreadable()
    {
        Write("broken.zip", "not a zip");

        Assert.Equal(MigrationRefusal.InputUnreadable, ExportInputReader.Read(Path.Combine(_root, "broken.zip")).Refusal?.Reason);
    }

    [Fact]
    public void An_export_with_no_definition_refuses_with_input_empty()
    {
        Write("bad.json", "nope");

        var refusal = ExportInputReader.Read(_root).Refusal;

        Assert.Equal(MigrationRefusal.InputEmpty, refusal?.Reason);
        Assert.StartsWith("elsa3-migration: refused: input-empty: ", refusal!.ToLine(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_byte_order_mark_is_accepted()
    {
        File.WriteAllBytes(Path.Combine(_root, "bom.json"), [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Definition("bom", 1))]);

        var (input, refusal) = ExportInputReader.Read(_root);

        Assert.Null(refusal);
        Assert.Equal("bom", Assert.Single(input!.Items).Definition.DefinitionId);
        Assert.Empty(input.InputFindings);
    }

    [Fact]
    public void An_unusable_element_leaves_the_other_definitions_of_its_file()
    {
        Write("mixed.json", $"[{Definition("a", 1)},{{\"definitionId\":\"b\",\"root\":null}},{Definition("c", 1)}]");

        var (input, _) = ExportInputReader.Read(_root);

        Assert.Equal(["a", "c"], input!.Items.Select(item => item.Definition.DefinitionId));
        Assert.Equal(("mixed.json", Elsa3MigrationDiagnosticCodes.UnsupportedInputKind), (Assert.Single(input.InputFindings).File, input.InputFindings[0].Finding.Code));
    }

    [Fact]
    public void The_output_folder_inside_the_export_is_not_read_and_case_does_not_matter()
    {
        Write("a.JSON", Definition("a", 1));
        Write("out/report.json", "{\"schemaVersion\":1}");
        Write("out/migrated/workflows/a.json", "[]");

        var (input, _) = ExportInputReader.Read(_root, Path.Combine(_root, "out"));

        Assert.Equal(["a.JSON"], input!.Items.Select(item => item.File));
        Assert.Empty(input.InputFindings);
    }

    [Fact]
    public void An_output_folder_at_the_export_root_leaves_out_only_the_run_output()
    {
        Write("a.json", Definition("a", 1));
        Write("report.json", "{\"schemaVersion\":1}");
        Write("migrated/workflows/a.json", "[]");
        Write("migrated/activities/activities.json", "[]");

        var (input, refusal) = ExportInputReader.Read(_root, _root);

        Assert.Null(refusal);
        Assert.Equal(["a.json"], input!.Items.Select(item => item.File));
        Assert.Empty(input.InputFindings);
    }

    [Fact]
    public void MacOS_sidecar_files_are_not_read()
    {
        Write("a.json", Definition("a", 1));
        File.WriteAllBytes(Path.Combine(_root, "._a.json"), [0x00, 0x05, 0x16, 0x07]);
        Write("__MACOSX/._a.json", "x");

        var (input, _) = ExportInputReader.Read(_root);

        Assert.Equal(["a.json"], input!.Items.Select(item => item.File));
        Assert.Empty(input.InputFindings);
    }

    // An Elsa 3.0 export writes a connection flat: the activity ids as text with the ports beside them. Elsa 3 still
    // reads that form, so the migration does too.
    [Fact]
    public void A_flat_connection_of_an_older_export_is_read_like_a_current_one()
    {
        const string activities = """{"id":"a","type":"Elsa.WriteLine","version":1},{"id":"b","type":"Elsa.WriteLine","version":1}""";
        var flat = Definition("acme", 1, rootActivities: activities).Replace("\"activities\":[", "\"connections\":[{\"source\":\"a\",\"target\":\"b\",\"sourcePort\":\"Done\",\"targetPort\":\"In\"}],\"activities\":[", StringComparison.Ordinal);
        var current = Definition("acme", 1, rootActivities: activities).Replace("\"activities\":[", "\"connections\":[{\"source\":{\"activity\":\"a\",\"port\":\"Done\"},\"target\":{\"activity\":\"b\",\"port\":\"In\"}}],\"activities\":[", StringComparison.Ordinal);

        foreach (var json in new[] { flat, current })
        {
            var parsed = ExportInputReader.Parse(Encoding.UTF8.GetBytes(json));

            Assert.Null(parsed.FindingCode);
            Assert.Empty(parsed.UnreadableParts);
            var definition = Assert.Single(parsed.Definitions);
            var connection = Assert.Single(definition.Root.Connections!);
            Assert.Equal(("a", "Done", "b", "In"), (connection.Source.Activity, connection.Source.Port, connection.Target.Activity, connection.Target.Port));
        }
    }

    [Fact]
    public void A_definition_with_a_part_that_cannot_be_read_is_reported_with_the_path_of_that_part_and_none_of_its_text()
    {
        Write("good.json", Definition("good", 1));
        Write("acme.json", $"[{Definition("ok", 1)},{Definition("acme", 1).Replace("\"activities\":[", "\"connections\":[{\"source\":7,\"note\":\"SENTINEL-1237\"}],\"activities\":[", StringComparison.Ordinal)}]");

        var (input, refusal) = ExportInputReader.Read(_root);

        Assert.Null(refusal);
        Assert.Equal(["ok", "good"], input!.Items.Select(item => item.Definition.DefinitionId));
        var finding = Assert.Single(input.InputFindings);
        Assert.Equal(("acme.json", Elsa3MigrationToolingCodes.DefinitionUnreadable, "$[1].root.connections[0]"), (finding.File, finding.Finding.Code, finding.Finding.Path));
        Assert.DoesNotContain("SENTINEL-1237", finding.Finding.Message + finding.Finding.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Suspected_secrets_are_searched_in_every_version_and_in_a_definition_the_migration_cannot_read()
    {
        const string call = """{"id":"call","type":"Acme.Call","version":1,"password":{"expression":{"type":"Literal","value":"SENTINEL-1237"}}}""";
        Write("a.json", $"[{Definition("a", 1, rootActivities: call)},{Definition("a", 2)}]");
        Write("b.json", Definition("b", 1, rootActivities: call).Replace("\"activities\":[", "\"connections\":[{\"source\":7}],\"activities\":[", StringComparison.Ordinal));

        var (input, _) = ExportInputReader.Read(_root);

        Assert.DoesNotContain(input!.Items, item => item.Definition.DefinitionId == "b");
        Assert.Equal(
            [("a", 1, "$.root.activities[0].password"), ("b", 1, "$.root.activities[0].password")],
            input.SuspectedSecrets.Select(secret => (secret.DefinitionId, secret.Version ?? 0, secret.Path)));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("definitionId")]
    public void A_definition_whose_identity_is_no_text_is_not_a_definition(string member)
    {
        Write("a.json", Definition("a", 1));
        Write("b.json", Definition("b", 1).Replace($"\"{member}\":\"", $"\"{member}\":\"\\ud800", StringComparison.Ordinal));

        var (input, refusal) = ExportInputReader.Read(_root);

        Assert.Null(refusal);
        Assert.Equal("b.json", Assert.Single(input!.InputFindings).File);
    }

    [Theory]
    // Half of a two-part character cannot be read as text; neither can a version that is no number be read as one.
    [InlineData("\"version\":\"1\"")]
    [InlineData("\"version\":null")]
    [InlineData("\"version\":1,\"description\":\"\\ud800\"")]
    [InlineData("\"version\":1,\"customProperties\":{\"\\ud800\":\"\\ud800\"}")]
    [InlineData("\"version\":1,\"description\":\"{\\\"a\\\":\\\"\\\\ud800\\\"}\"")]
    public void A_malformed_member_does_not_stop_the_search_for_secrets(string version)
    {
        const string call = """{"id":"call","type":"Acme.Call","version":1,"password":{"expression":{"type":"Literal","value":"SENTINEL-1237"}}}""";
        Write("a.json", Definition("a", 1, rootActivities: call).Replace("\"version\":1,\n", version + ",\n", StringComparison.Ordinal));
        Write("b.json", Definition("b", 1));

        var (input, _) = ExportInputReader.Read(_root);

        Assert.Equal("$.root.activities[0].password", Assert.Single(input!.SuspectedSecrets).Path);
    }

    internal static string Definition(string definitionId, int version, bool published = true, string? versionId = null, string rootActivities = "", bool reusable = false)
    {
        var options = reusable ? "{\"usableAsActivity\":true}" : "{}";
        return $$$"""
          {"id":"{{{versionId ?? definitionId + "-v" + version}}}","definitionId":"{{{definitionId}}}","name":"{{{definitionId}}}","version":{{{version}}},
           "isPublished":{{{(published ? "true" : "false")}}},"isLatest":true,"options":{{{options}}},
           "root":{"id":"root","nodeId":"root","type":"Elsa.Flowchart","activities":[{{{rootActivities}}}]}}
          """;
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void Add(ZipArchive archive, string name, string content)
    {
        using var stream = archive.CreateEntry(name).Open();
        stream.Write(Encoding.UTF8.GetBytes(content));
    }
}

public sealed class VersionSelectionTests
{
    [Fact]
    public void Latest_published_version_converts_and_others_are_listed()
    {
        var items = Items(("a", 1, true, null), ("a", 2, true, null), ("a", 3, false, null));

        var result = VersionSelection.Select(items, allVersions: false);

        Assert.Equal(["a-v2"], result.Selected.Select(item => item.Definition.Id));
        Assert.Equal([("a", 1), ("a", 3)], result.NotConverted.Select(item => (item.DefinitionId, item.Version)));
        Assert.Empty(result.NoPublishedVersion);
    }

    [Fact]
    public void Definition_without_published_version_converts_its_latest()
    {
        var result = VersionSelection.Select(Items(("a", 1, false, null), ("a", 2, false, null)), allVersions: false);

        Assert.Equal(["a-v2"], result.Selected.Select(item => item.Definition.Id));
        Assert.Equal(["a-v2"], result.NoPublishedVersion);
    }

    [Fact]
    public void Versions_pinned_by_reusable_references_convert_transitively()
    {
        var items = Items(
            ("lib", 1, true, null), ("lib", 2, true, null), ("lib", 3, true, null),
            ("inner", 1, true, null), ("inner", 2, true, null),
            ("app", 1, true, """{"id":"r","nodeId":"r","type":"lib","version":1}"""));
        // lib v1 pins inner v1 by its version id.
        items = items.Select(item => item.Definition.Id == "lib-v1"
            ? Parse(item.File, ExportInputTests.Definition("lib", 1, reusable: true, rootActivities: """{"id":"q","nodeId":"q","type":"Elsa.Whatever","version":1,"workflowDefinitionVersionId":"inner-v1"}"""))
            : item).ToArray();

        var result = VersionSelection.Select(items, allVersions: false);

        Assert.Equal(["app-v1", "inner-v1", "inner-v2", "lib-v1", "lib-v3"], result.Selected.Select(item => item.Definition.Id).Order(StringComparer.Ordinal));
        Assert.Equal([("lib", 2)], result.NotConverted.Select(item => (item.DefinitionId, item.Version)));
    }

    [Fact]
    public void A_reusable_in_a_container_body_pins_its_version()
    {
        // #6309: a ForEach body is a property of the loop, not one of its listed activities.
        var items = Items(("lib", 1, true, null), ("lib", 2, true, null),
            ("app", 1, true, """{"id":"l","nodeId":"l","type":"Elsa.ForEach","version":1,"body":{"id":"r","nodeId":"r","type":"lib","version":1}}"""));

        var result = VersionSelection.Select(items, allVersions: false);

        Assert.Equal(["app-v1", "lib-v1", "lib-v2"], result.Selected.Select(item => item.Definition.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Dispatch_targets_pin_nothing()
    {
        // 'target' is reusable, so only the dispatch exclusion keeps its older version out.
        var items = Items(("target", 1, true, null), ("target", 2, true, null),
            ("app", 1, true, """{"id":"d","nodeId":"d","type":"Elsa.DispatchWorkflow","version":1,"workflowDefinitionId":"target"}"""));

        var result = VersionSelection.Select(items, allVersions: false);

        Assert.DoesNotContain(result.Selected, item => item.Definition.Id == "target-v1");
    }

    [Fact]
    public void Duplicates_of_a_selected_version_are_kept_for_the_duplicate_refusal()
    {
        // other v1 is not selected on its own (other v2 is newer); it stays only because it reuses the selected id a-v2.
        var items = Items(("a", 1, true, null), ("a", 2, true, null), ("a", 2, true, null), ("other", 2, true, null))
            .Append(Parse("dup.json", ExportInputTests.Definition("other", 1, versionId: "a-v2")))
            .ToArray();

        var result = VersionSelection.Select(items, allVersions: false);

        Assert.Equal(3, result.Selected.Count(item => item.Definition.Id == "a-v2"));
        Assert.Contains(result.Selected, item => item is { Definition.DefinitionId: "other", Definition.Version: 1 });
        Assert.Equal([("a", 1)], result.NotConverted.Select(item => (item.DefinitionId, item.Version)));
    }

    [Fact]
    public void Activities_without_a_type_or_null_children_do_not_break_selection()
    {
        var items = Items(("app", 1, true, """{"id":"x","nodeId":"x","version":1},null"""));

        var result = VersionSelection.Select(items, allVersions: false);

        Assert.Single(result.Selected);
        Assert.Empty(MissingTargetDetector.Detect(result.Selected.Select(item => item.Definition), result.Selected.Select(item => item.Definition)));
    }

    [Fact]
    public void A_definition_without_a_version_id_is_not_read_as_a_definition()
    {
        // A version without an id could not be reported or imported (the import keys everything by it), so the reader
        // reports its file as unsupported input and it never reaches the selection.
        var parsed = ExportInputReader.Parse(Encoding.UTF8.GetBytes(ExportInputTests.Definition("a", 2, versionId: "")));

        Assert.Empty(parsed.Definitions);
        Assert.Equal(Elsa3.Models.Elsa3MigrationDiagnosticCodes.UnsupportedInputKind, parsed.FindingCode);
    }

    [Fact]
    public void All_versions_selects_everything()
    {
        var items = Items(("a", 1, true, null), ("a", 2, false, null));

        var result = VersionSelection.Select(items, allVersions: true);

        Assert.Equal(2, result.Selected.Count);
        Assert.Empty(result.NotConverted);
    }

    [Fact]
    public void References_the_analyzer_would_refuse_pin_nothing()
    {
        var items = Items(("plain", 1, true, null), ("plain", 2, true, null), ("lib", 1, true, null), ("lib", 2, true, null),
            ("app", 1, true, """
                {"id":"a","nodeId":"a","type":"plain","version":1},
                {"id":"b","nodeId":"b","type":"Elsa.Whatever","version":1,"workflowDefinitionId":"other","workflowDefinitionVersionId":"lib-v1"}
                """));

        var result = VersionSelection.Select(items, allVersions: false);

        Assert.Equal(["app-v1", "lib-v2", "plain-v2"], result.Selected.Select(item => item.Definition.Id).Order(StringComparer.Ordinal));
    }

    private static readonly HashSet<string> Reusable = new(StringComparer.Ordinal) { "lib", "inner", "target" };

    private static ExportItem[] Items(params (string Id, int Version, bool Published, string? Activities)[] definitions) =>
        definitions.Select((definition, index) => Parse($"f{index}.json",
            ExportInputTests.Definition(definition.Id, definition.Version, definition.Published, rootActivities: definition.Activities ?? "", reusable: Reusable.Contains(definition.Id)))).ToArray();

    private static ExportItem Parse(string file, string json) =>
        new(file, ExportInputReader.Parse(Encoding.UTF8.GetBytes(json)).Definitions.Single());
}
