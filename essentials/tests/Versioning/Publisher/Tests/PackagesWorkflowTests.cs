using YamlDotNet.Serialization;

namespace Elsa.Versioning.Publisher.Tests;

/// <summary>
/// <c>.github/workflows/packages.yml</c> stays a thin shell over the publisher, and keeps its workflow-level
/// requirements for version computation, exact-commit CI before automatic packing, and serialized manual publication
/// from main. The publisher settles duplicate versions and supplies package versions through the plan.
/// </summary>
public sealed class PackagesWorkflowTests
{
    private static readonly Dictionary<object, object> Workflow = new DeserializerBuilder().Build()
        .Deserialize<Dictionary<object, object>>(File.ReadAllText(Path.Join(RepositoryRoot(), ".github", "workflows", "packages.yml")));

    private static IReadOnlyDictionary<string, Dictionary<object, object>> Jobs =>
        Map(Workflow, "jobs").ToDictionary(job => (string)job.Key, job => (Dictionary<object, object>)job.Value);

    /// <summary>Every step's script, by job.</summary>
    private static IEnumerable<(string Job, string Script)> Scripts =>
        Jobs.SelectMany(job => ((List<object>)job.Value["steps"]).Cast<Dictionary<object, object>>()
            .Where(step => step.ContainsKey("run"))
            .Select(step => (job.Key, (string)step["run"])));

    /// <summary>Versions come from the computation, and a duplicate is settled, never skipped.</summary>
    [Theory]
    [InlineData("p:Version")]
    [InlineData("p:PackageVersion")]
    [InlineData("--skip-duplicate")]
    public void No_step_injects_a_version_or_skips_a_duplicate(string forbidden) =>
        Assert.DoesNotContain(Scripts, script => script.Script.Contains(forbidden, StringComparison.OrdinalIgnoreCase));

    /// <summary>The publisher pushes, over the NuGet protocol; no step pushes on its own, and nothing reaches nuget.org before #2085.</summary>
    [Fact]
    public void Only_the_publisher_pushes_and_nothing_reaches_nuget_org()
    {
        Assert.DoesNotContain(Scripts, script => script.Script.Contains("nuget push", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("nuget.org", new SerializerBuilder().Build().Serialize(Workflow), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(Scripts, script => script.Job == "publish" && script.Script.Contains("Elsa.Versioning.Publisher", StringComparison.Ordinal) &&
                                           script.Script.Contains(" publish ", StringComparison.Ordinal));
    }

    /// <summary>Manual publishers share the repair workflow's queue. Validation runs have their own groups.</summary>
    [Fact]
    public void Manual_main_writers_are_serialized_and_never_cancelled_in_progress()
    {
        var concurrency = Map(Workflow, "concurrency");

        Assert.Equal("${{ github.repository == 'elsa-workflows/elsa-foundation' && github.ref == 'refs/heads/main' " +
                     "&& github.event_name == 'workflow_dispatch' && (inputs.publish == true || inputs.bootstrap == true) " +
                     "&& 'publish-state' || format('packages-{0}', github.run_id) }}", concurrency["group"]);
        Assert.Equal("false", concurrency["cancel-in-progress"]);
        Assert.All(Jobs.Values, job => Assert.False(job.ContainsKey("concurrency")));
    }

    /// <summary>
    /// Only the publish job holds the feed's key or may write to the repository. An explicit manual input
    /// must match the plan from main before either attestation or publication can run.
    /// </summary>
    [Fact]
    public void Only_an_explicit_manual_main_publish_can_attest_or_write()
    {
        var serializer = new SerializerBuilder().Build();
        Assert.Equal(["publish"], Jobs.Where(job => serializer.Serialize(job.Value).Contains("secrets.", StringComparison.Ordinal)).Select(job => job.Key));
        Assert.Equal(["publish"], Jobs.Where(job => job.Value.TryGetValue("permissions", out var permissions) &&
                                                   ((Dictionary<object, object>)permissions)["contents"] is "write").Select(job => job.Key));
        Assert.Equal("read", Map(Workflow, "permissions")["contents"]);

        var condition = (string)Jobs["publish"]["if"];
        Assert.Equal("${{ github.repository == 'elsa-workflows/elsa-foundation' && github.ref == 'refs/heads/main' " +
                     "&& github.event_name == 'workflow_dispatch' " +
                     "&& ((inputs.publish == true && needs.pack.outputs.mode == 'publish') " +
                     "|| (inputs.bootstrap == true && needs.pack.outputs.mode == 'bootstrap')) " +
                     "&& needs.pack.outputs.affected != '0' }}", condition);
        Assert.Equal(condition, Jobs["attest"]["if"]);
    }

    /// <summary>The pack job builds exactly what the plan names, through the plan's own files.</summary>
    [Fact]
    public void The_pack_job_packs_through_the_plans_files()
    {
        var pack = string.Join("\n", Scripts.Where(script => script.Job == "pack").Select(script => script.Script));

        Assert.Contains(" plan ", pack, StringComparison.Ordinal);
        Assert.Contains($"/{PlanFiles.PackFilter}", pack, StringComparison.Ordinal);
        Assert.Contains($"-p:CustomBeforeDirectoryBuildProps=\"$RUNNER_TEMP/versions/{PlanFiles.PackProperties}\"", pack, StringComparison.Ordinal);
        Assert.Contains($"-p:PackageOutputPath=\"$RUNNER_TEMP/versions/{PlanFiles.Packages}\"", pack, StringComparison.Ordinal);
    }

    /// <summary>
    /// The automatic pack job waits for the exact commit's CI push run before planning (#4002).
    /// Manual runs do not wait.
    /// </summary>
    [Fact]
    public void A_push_from_main_waits_for_the_commits_CI_run_before_planning()
    {
        var push = Map(Map(Workflow, "on"), "push");
        Assert.Equal(["main"], (List<object>)push["branches"]);

        var steps = ((List<object>)Jobs["pack"]["steps"]).Cast<Dictionary<object, object>>().ToList();
        var gate = steps.Single(step => step.TryGetValue("run", out var run) && ((string)run).Contains("tools/ci/await_ci_result.py", StringComparison.Ordinal));
        var plan = steps.Single(step => step.TryGetValue("id", out var id) && (string)id == "plan");
        var artifact = steps.Single(step => step.TryGetValue("uses", out var uses) &&
            ((string)uses).StartsWith("actions/upload-artifact", StringComparison.Ordinal));

        Assert.Equal("${{ github.event_name == 'push' }}", (string)gate["if"]);
        Assert.Contains("--sha \"$GITHUB_SHA\"", (string)gate["run"], StringComparison.Ordinal);
        Assert.True(steps.IndexOf(gate) < steps.IndexOf(plan), "The CI gate must run before the publisher plans.");
        Assert.True(int.Parse((string)Jobs["pack"]["timeout-minutes"]) >= 90, "The pack job must allow for a full CI run before packing.");
        Assert.Equal("read", Map(Workflow, "permissions")["actions"]);
        Assert.Equal("elsa-foundation-nuget-packages", Map(artifact, "with")["name"]);
    }

    /// <summary>The publication and bootstrap inputs are off unless explicitly set.</summary>
    [Fact]
    public void Publish_and_bootstrap_are_manual_boolean_inputs_that_default_to_off()
    {
        var inputs = Map(Map(Map(Workflow, "on"), "workflow_dispatch"), "inputs");
        foreach (var name in new[] { "publish", "bootstrap" })
        {
            var input = Map(inputs, name);
            Assert.Equal(("boolean", "false"), (input["type"], input["default"]));
        }
    }

    /// <summary>Release events run the checkpoint guard; other releases fail there, while package build and publish remain excluded.</summary>
    [Fact]
    public void Release_events_are_guarded_without_entering_package_build_or_publish()
    {
        Assert.Equal("${{ github.event_name == 'release' }}", Jobs["release"]["if"]);
        Assert.Equal("${{ github.event_name != 'release' }}", Jobs["pack"]["if"]);
        Assert.Equal("pack", Jobs["attest"]["needs"]);
        Assert.Equal(["pack", "attest"], ((List<object>)Jobs["publish"]["needs"]).Cast<string>());
        Assert.Equal(Jobs["publish"]["if"], Jobs["attest"]["if"]);
        Assert.Contains("&& github.event_name == 'workflow_dispatch' &&",
            (string)Jobs["publish"]["if"], StringComparison.Ordinal);

        var steps = ((List<object>)Jobs["release"]["steps"]).Cast<Dictionary<object, object>>().ToList();
        var guardStep = steps.Single(step => step.TryGetValue("name", out var name) &&
            (string)name == "Allow only metadata-only contributor checkpoints");
        Assert.Equal("python3 tools/contributor-checkpoints/workflow_guards.py release", (string)guardStep["run"]);
        var environment = Map(guardStep, "env");
        Assert.Equal("${{ github.event.action }}", (string)environment["RELEASE_ACTION"]);
        Assert.Equal("${{ github.event.release.prerelease }}", (string)environment["RELEASE_PRERELEASE"]);
        Assert.Equal("${{ github.event.release.tag_name }}", (string)environment["RELEASE_TAG_NAME"]);
    }

    private static Dictionary<object, object> Map(Dictionary<object, object> parent, string key) => (Dictionary<object, object>)parent[key];

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Join(directory.FullName, "Elsa.Server.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Could not locate the repository root.");
    }
}
