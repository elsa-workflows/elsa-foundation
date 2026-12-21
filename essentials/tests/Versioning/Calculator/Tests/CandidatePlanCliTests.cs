using System.Diagnostics;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;
using Elsa.Versioning.Calculator.Tests.Support;

namespace Elsa.Versioning.Calculator.Tests;

public sealed class CandidatePlanCliTests : SyntheticHistory
{
    private const string SourceRef = "refs/heads/main";
    private const string LedgerRef = "refs/heads/publish-state";
    private const string HttpPackage = "Elsa.Http";
    private const string NewPackage = "Elsa.New";
    private const string HostOnlyPackage = "Elsa.Fixture.HostOnly";
    private const string HostOnlyProject = "Elsa.Fixture.HostOnlyProject";
    private const string FixtureHost = "server/apps/Fixture/Elsa.Fixture.Host.csproj";
    private static readonly string[] ApprovedIds = [HttpPackage, NewPackage, "Elsa.Primitives"];
    private static readonly string[] SelectedIds = [HttpPackage, NewPackage];
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    private readonly string inputsFile;
    private readonly string previewSource;
    private readonly PublishedVersions previewRecord;
    private readonly CandidatePlanPin pin;

    public CandidatePlanCliTests()
    {
        inputsFile = Path.Join(Repo.Root, ".git", "candidate-inputs.json");
        Repo.MoveDirectory("src", "essentials/src");
        Repo.MoveDirectory("tests", "essentials/tests");
        Repo.WriteLockFiles = true;
        Repo.RegenerateMap = false;
        Repo.Delete(DependencyMapDataset.RelativePath);
        Repo.PrereleaseLabel = "preview";
        previewSource = Repo.Commit("Record synthetic previews from the consolidated tree");
        var retired = new PublishedPackage("Elsa.Retired", new PackageVersionNumber(4, 0, 9, "preview"), previewSource);
        previewRecord = new PublishedVersions(previewSource,
            [.. Record.Packages.Select(package => package with { Commit = previewSource }), retired]);
        var ledger = Repo.WriteBack(previewRecord);

        Repo.PrereleaseLabel = string.Empty;
        Repo.AddProject("essentials/src/New/Elsa.New.csproj");
        WriteSolution();
        var source = Repo.Commit("Synthetic stable candidate source");
        pin = PinAt(source, ledger);
        WriteInputs(pin, ApprovedIds, SelectedIds);
    }

    [Fact]
    public async Task Named_refs_plan_deterministically_from_a_detached_checkout()
    {
        Repo.Git("checkout", "--detach", previewSource);
        var before = Repo.Git("status", "--porcelain");

        var first = await Run();
        WriteInputs(pin, [.. ApprovedIds.Reverse()], ["elsa.new", "elsa.http"]);
        var second = await Run();

        Assert.Equal(0, first.ExitCode);
        Assert.Empty(first.Error);
        Assert.Equal(first, second);
        using var json = JsonDocument.Parse(first.Output);
        var plan = json.RootElement;
        Assert.Equal(1, plan.GetProperty("schema_version").GetInt32());
        Assert.Equal("ga-candidate", plan.GetProperty("kind").GetString());
        Assert.Equal(pin, plan.GetProperty("pins").Deserialize<CandidatePlanPin>(JsonOptions));
        var packages = plan.GetProperty("packages").EnumerateArray().ToArray();
        Assert.Equal(SelectedIds, packages.Select(package => package.GetProperty("package_id").GetString()));
        Assert.Equal("essentials/src/Http/Elsa.Http.csproj", packages[0].GetProperty("project_path").GetString());
        Assert.Equal("B", packages[0].GetProperty("version_line").GetString());
        Assert.Equal("4.0.5", packages[0].GetProperty("version").GetString());
        Assert.Equal("4.0.0", packages[1].GetProperty("version").GetString());
        Assert.All(packages, package => Assert.Matches("^sha256:[a-f0-9]{64}$", package.GetProperty("fingerprint").GetString()!));
        Assert.All(packages, package => Assert.True(package.GetProperty("requires_build").GetBoolean()));
        var buildProjects = plan.GetProperty("build_projects").EnumerateArray().Select(project => project.GetString()).ToArray();
        Assert.Equal(new[] { "essentials/src/Http/Elsa.Http.csproj", "essentials/src/New/Elsa.New.csproj" }, buildProjects);
        Assert.Equal(packages.Select(package => package.GetProperty("project_path").GetString()), buildProjects);
        var firstParty = plan.GetProperty("first_party_package_ids").EnumerateArray().Select(id => id.GetString()).ToArray();
        Assert.Contains("Elsa.Events.Core", firstParty);
        Assert.Contains("Elsa.Retired", firstParty);
        Assert.DoesNotContain("Jint", firstParty);
        Assert.Equal(previewSource, Repo.Head);
        Assert.Equal(pin.SourceCommit, Repo.Git("rev-parse", SourceRef));
        Assert.Equal(pin.PublishStateRevision, Repo.Git("rev-parse", LedgerRef));
        Assert.Equal(before, Repo.Git("status", "--porcelain"));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, "4.0.0")]
    [InlineData(true, "4.0.1")]
    public void A_declared_consumer_refuses_missing_or_inconsistent_profile_pins_before_writing_inputs(bool includeRoot, string? explicitPin)
    {
        var fixture = DeclareConsumer([new(NewPackage, explicitPin), new("Jint", "4.9.1")],
            includeRoot ? [HttpPackage, HostOnlyPackage, NewPackage] : [HttpPackage, HostOnlyPackage]);
        using var scratch = new PackScratch();

        var refusal = Assert.Throws<VersionGateException>(() => PlanConsumer(fixture, scratch.Output));

        Assert.Contains(NewPackage, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(includeRoot ? "version plan has 4.0.0" : "missing from the candidate selection", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [Fact]
    public void A_declared_consumer_requires_host_only_project_pins_even_when_every_profile_root_resolves()
    {
        var fixture = DeclareConsumer([new(NewPackage), new("Jint", "4.9.1")], SelectedIds);
        using var scratch = new PackScratch();

        var refusal = Assert.Throws<VersionGateException>(() => PlanConsumer(fixture, scratch.Output));

        Assert.Contains(FixtureHost, refusal.Message, StringComparison.Ordinal);
        Assert.Contains(HostOnlyPackage, refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("4.0.5")]
    public void A_declared_consumer_refuses_a_profile_pin_supplied_by_a_swapped_package_id(string? explicitPin)
    {
        var http = Repo.Project(HttpPackage);
        var added = Repo.Project(NewPackage);
        http.PackageId = NewPackage;
        added.PackageId = HttpPackage;
        var fixture = DeclareConsumer([new(HttpPackage, explicitPin)], [.. SelectedIds, HostOnlyPackage]);
        using var scratch = new PackScratch();
        using var generic = JsonDocument.Parse(CandidatePlanCommand.Run(Repo.Calculator, inputsFile, SourceRef, LedgerRef));
        var plan = generic.RootElement;
        var httpPackage = Assert.Single(plan.GetProperty("packages").EnumerateArray(),
            package => package.GetProperty("package_id").GetString() == HttpPackage);
        Assert.Equal("4.0.5", httpPackage.GetProperty("version").GetString());
        var props = XElement.Parse(plan.GetProperty("pack_properties").GetString()!);
        var httpProject = Assert.Single(props.Elements("PropertyGroup"), group =>
            (string?)group.Attribute("Condition") == $"'$(MSBuildProjectName)' == '{HttpPackage}'");
        Assert.Equal("4.0.0", (string?)httpProject.Element(PackProperties.VersionProperty));

        var refusal = Assert.Throws<VersionGateException>(() => PlanConsumer(fixture, scratch.Output));

        Assert.Contains($"computed profile pin for '{HttpPackage}' belongs to package '{NewPackage}'", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [Theory]
    [InlineData("4.9.1")]
    [InlineData("4.0.0")]
    public void A_declared_consumer_refuses_a_project_alias_that_shadows_an_external_root(string explicitPin)
    {
        Repo.Delete("essentials/src/New");
        Repo.AddProject("essentials/src/ProfileAlias/Jint.csproj", packageId: NewPackage);
        var fixture = DeclareConsumer([new("Jint", explicitPin)], [.. SelectedIds, HostOnlyPackage]);
        using var scratch = new PackScratch();

        var refusal = Assert.Throws<VersionGateException>(() => PlanConsumer(fixture, scratch.Output));

        Assert.Contains($"computed profile pin for 'Jint' belongs to package '{NewPackage}'", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [Fact]
    public void A_consumer_declaration_from_another_source_is_refused_even_when_the_selected_pins_match()
    {
        var fixture = DeclareConsumer([new(NewPackage, "4.0.0")], [.. SelectedIds, HostOnlyPackage]);
        using var scratch = new PackScratch();

        var refusal = Assert.Throws<VersionGateException>(() => PlanConsumer(fixture with { SourceCommit = pin.SourceCommit }, scratch.Output));

        Assert.Contains("consumer fixture source commit", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [Fact]
    public void A_complete_declared_consumer_accepts_an_external_pin_and_carries_host_only_build_inputs()
    {
        var fixture = DeclareConsumer([new("elsa.new", "4.0.0"), new("Jint", "4.9.1")], [.. SelectedIds, HostOnlyPackage]);
        using var scratch = new PackScratch();

        var result = PlanConsumer(fixture, scratch.Output);

        using var json = JsonDocument.Parse(result);
        var plan = json.RootElement;
        var versions = plan.GetProperty("packages").EnumerateArray().ToDictionary(package => package.GetProperty("package_id").GetString()!,
            package => package.GetProperty("version").GetString());
        Assert.Equal("4.0.0", versions[NewPackage]);
        Assert.Equal("4.0.0", versions[HostOnlyPackage]);
        Assert.False(versions.ContainsKey("Jint"));
        Assert.Equal(result, File.ReadAllText(Path.Join(scratch.Output, "candidate-plan.json")));
        var props = XElement.Load(Path.Join(scratch.Output, "candidate-pack.props"));
        Assert.Equal(fixture.SourceCommit, (string?)props.Element("PropertyGroup")?.Element(PackProperties.CommitProperty));
        var hostOnly = Assert.Single(props.Elements("PropertyGroup"), group =>
            (string?)group.Attribute("Condition") == $"'$(MSBuildProjectName)' == '{HostOnlyProject}'");
        Assert.Equal("4.0.0", (string?)hostOnly.Element(PackProperties.VersionProperty));
    }

    [Fact]
    public async Task The_same_source_can_plan_an_intentional_package_only_subset_when_no_consumer_is_requested()
    {
        DeclareConsumer([new(NewPackage)], [HttpPackage]);

        var result = await Run();

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(HttpPackage, Assert.Single(json.RootElement.GetProperty("packages").EnumerateArray()).GetProperty("package_id").GetString());
    }

    [Fact]
    public async Task Build_metadata_supplies_the_stable_project_reference_range_and_omits_an_excluded_project()
    {
        const string dependencyId = "Elsa.Stable";
        const string excluded = "essentials/src/Http/Elsa.Http.csproj";
        var root = RootBuildFileTests.FindRepoRoot();
        foreach (var buildFile in new[] { "PackageVersioning.props", "PackageRanges.targets" })
            Repo.Write(buildFile, File.ReadAllText(Path.Join(root, buildFile)));
        Repo.Write("Directory.Build.props", Repo.Read("Directory.Build.props").Replace("</Project>", """
              <PropertyGroup><ElsaVersionLine>B</ElsaVersionLine></PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)PackageVersioning.props" />
              <Import Project="$(MSBuildThisFileDirectory)PackageRanges.targets" />
            </Project>
            """, StringComparison.Ordinal));
        var app = Repo.Project(NewPackage);
        var dependency = Repo.AddProject("essentials/src/Stable/Elsa.Stable.csproj");
        app.References.Add(dependency.Path);
        WriteSolution();
        var settledSource = Repo.Commit("Record the synthetic stable dependency");
        var settled = new PublishedPackage(dependencyId, new PackageVersionNumber(4, 0, 40, null), settledSource);
        var record = new PublishedVersions(settledSource, [.. previewRecord.Packages, settled]);
        var ledger = Repo.WriteBack(record);
        Repo.Write(app.Directory + "Input.cs", "internal sealed class ChangingInput;");
        var source = Repo.Commit("Change only the dependent project");
        var candidatePin = PinAt(source, ledger);
        WriteInputs(candidatePin, [NewPackage, dependencyId], [dependencyId, NewPackage]);
        Repo.Write(".git/info/exclude", "bin/\nobj/\n");
        Repo.Write(app.Directory + "bin/SDK-output.test", "ignored build output");
        Repo.Write(app.Directory + "obj/SDK-output.test", "ignored restore output");

        var before = Repo.Git("status", "--porcelain");
        Assert.Empty(before);
        using var scratch = new PackScratch();
        var result = await Run(extraArguments: ["--pack-inputs", scratch.Output]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        Assert.Equal(before, Repo.Git("status", "--porcelain"));
        Assert.Equal(result, await Run());
        using var json = JsonDocument.Parse(result.Output);
        var plan = json.RootElement;
        Assert.Equal(app.Path, Assert.Single(plan.GetProperty("build_projects").EnumerateArray()).GetString());
        Assert.Collection(plan.GetProperty("packages").EnumerateArray(),
            built => Assert.True(built.GetProperty("requires_build").GetBoolean()),
            reused =>
            {
                Assert.Equal(dependencyId, reused.GetProperty("package_id").GetString());
                Assert.Equal("4.0.40", reused.GetProperty("version").GetString());
                Assert.False(reused.GetProperty("requires_build").GetBoolean());
            });
        Assert.Equal(result.Output, File.ReadAllText(Path.Join(scratch.Output, "candidate-plan.json")));
        Assert.Equal(["candidate-build.slnf", "candidate-pack.props", "candidate-plan.json"],
            Directory.EnumerateFiles(scratch.Output).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        using var filter = JsonDocument.Parse(File.ReadAllText(Path.Join(scratch.Output, "candidate-build.slnf")));
        var solution = filter.RootElement.GetProperty("solution");
        Assert.Equal(app.Path, Assert.Single(solution.GetProperty("projects").EnumerateArray()).GetString());
        Assert.Equal(Path.Join(Repo.Root, "Elsa.Server.slnx"),
            Path.GetFullPath(Path.Join(scratch.Output, solution.GetProperty("path").GetString())));
        var props = Path.Join(scratch.Output, "candidate-pack.props");
        Assert.Equal(plan.GetProperty("pack_properties").GetString(), File.ReadAllText(props));
        var assets = Path.Join(Repo.Root, ".git", "candidate-project.assets.json");
        var library = new Dictionary<string, object>
        {
            ["Elsa.Stable/4.0.40"] = new { type = "project", msbuildProject = Path.GetRelativePath(Path.Join(Repo.Root, app.Directory), Path.Join(Repo.Root, dependency.Path)) }
        };
        // The SDK target reads project paths from its assets input. No restore, compilation or pack is needed here.
        File.WriteAllText(assets, JsonSerializer.Serialize(new
        {
            version = 3,
            libraries = library,
            project = new { version = "4.0.0", restore = new { projectPath = Path.Join(Repo.Root, app.Path) } }
        }));

        var expected = VersionCalculator.Compute(Repo.Calculator, source, record);
        Assert.Equal(expected[NewPackage].Fingerprint, plan.GetProperty("packages")[0].GetProperty("fingerprint").GetString());
        Assert.Equal(expected[dependencyId].Fingerprint, plan.GetProperty("packages")[1].GetProperty("fingerprint").GetString());
        using var evaluated = await Evaluate(app.Path, props, "-target:_GetProjectReferenceVersions",
            "-getItem:_ProjectReferencesWithVersions", $"-property:ProjectAssetsFile={assets}");
        var actual = evaluated.RootElement;
        AssertProperties(actual, "4.0.0", expected[NewPackage].Fingerprint, source);
        var reference = Assert.Single(actual.GetProperty("Items").GetProperty("_ProjectReferencesWithVersions").EnumerateArray());
        Assert.Equal("[4.0.40, 5.0.0)", reference.GetProperty("ProjectVersion").GetString());

        using var evaluatedDependency = await Evaluate(dependency.Path, props);
        AssertProperties(evaluatedDependency.RootElement, "4.0.40", expected[dependencyId].Fingerprint, source);
        using var evaluatedExcluded = await Evaluate(excluded, props);
        var excludedProperties = evaluatedExcluded.RootElement.GetProperty("Properties");
        Assert.Equal("4.0.0-dev", excludedProperties.GetProperty("PackageVersion").GetString());
        Assert.Equal(string.Empty, excludedProperties.GetProperty("ElsaInputFingerprint").GetString());
    }

    [Fact]
    public async Task Pack_inputs_with_only_reused_selection_have_no_pack_roots()
    {
        var reused = new PublishedPackage(NewPackage, new PackageVersionNumber(4, 0, 40, null), pin.SourceCommit);
        var ledger = Repo.WriteBack(new PublishedVersions(pin.SourceCommit, [.. previewRecord.Packages, reused]));
        WriteInputs(PinAt(pin.SourceCommit, ledger), [NewPackage], [NewPackage]);
        using var scratch = new PackScratch();

        var result = await Run(extraArguments: ["--pack-inputs", scratch.Output]);

        Assert.Equal(0, result.ExitCode);
        using var bundled = JsonDocument.Parse(File.ReadAllText(Path.Join(scratch.Output, "candidate-plan.json")));
        Assert.Empty(bundled.RootElement.GetProperty("build_projects").EnumerateArray());
        Assert.Contains("<ElsaComputedPackageVersion>4.0.40</ElsaComputedPackageVersion>",
            File.ReadAllText(Path.Join(scratch.Output, "candidate-pack.props")), StringComparison.Ordinal);
        using var filter = JsonDocument.Parse(File.ReadAllText(Path.Join(scratch.Output, "candidate-build.slnf")));
        Assert.Empty(filter.RootElement.GetProperty("solution").GetProperty("projects").EnumerateArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Offline_pack_requires_exact_locks_and_emits_only_the_built_root_with_the_reused_floor(bool staleLock)
    {
        const string dependencyId = "Elsa.Stable";
        var root = RootBuildFileTests.FindRepoRoot();
        foreach (var buildFile in new[] { "PackageVersioning.props", "PackageRanges.targets" })
            Repo.Write(buildFile, File.ReadAllText(Path.Join(root, buildFile)));
        Repo.Write(".gitignore", "bin/\nobj/\n");
        Repo.Write("NuGet.config", "<configuration><packageSources><clear /></packageSources></configuration>");
        Repo.Write("Directory.Build.props", Repo.Read("Directory.Build.props").Replace("</Project>", """
              <PropertyGroup><ElsaVersionLine>B</ElsaVersionLine></PropertyGroup>
              <Import Project="$(MSBuildThisFileDirectory)PackageVersioning.props" />
              <Import Project="$(MSBuildThisFileDirectory)PackageRanges.targets" />
            </Project>
            """, StringComparison.Ordinal));

        var app = Repo.Project(NewPackage);
        var dependency = Repo.AddProject("essentials/src/Stable/Elsa.Stable.csproj");
        app.References.Add(dependency.Path);
        Repo.Write(dependency.Directory + "Stable.cs", "public static class Stable;");
        WriteSolution();

        var settledSource = Repo.Commit("Record a normally locked synthetic stable dependency");
        var settled = new PublishedPackage(dependencyId, new PackageVersionNumber(4, 0, 40, null), settledSource);
        var ledger = Repo.WriteBack(new PublishedVersions(settledSource, [.. previewRecord.Packages, settled]));
        Repo.Write(app.Directory + "App.cs", "public static class App { public static System.Type Dependency => typeof(Stable); }");
        var source = Repo.Commit("Add a selected synthetic pack root with a reusable dependency");
        if (staleLock)
        {
            var path = app.Directory + "packages.lock.json";
            Repo.Write(path, Repo.Read(path).Replace("net10.0", "net9.0", StringComparison.Ordinal));
            source = Repo.CommitAsIs("Pin a stale framework in the lock file");
        }
        WriteInputs(PinAt(source, ledger), [NewPackage, dependencyId], [NewPackage, dependencyId]);
        Assert.Empty(Repo.Git("ls-tree", "-r", "--name-only", source, "--", "tools/versioning/package-evidence"));

        using var scratch = new PackScratch();
        var offlinePackages = Directory.CreateDirectory(Path.Join(scratch.Root, "offline-packages")).FullName;
        var result = await Run(extraArguments: ["--pack-offline", scratch.Output, "--offline-packages", offlinePackages]);

        Assert.Empty(Repo.Git("status", "--porcelain", "--ignored"));
        Assert.Equal(source, Repo.Git("rev-parse", SourceRef));
        Assert.Equal(ledger, Repo.Git("rev-parse", LedgerRef));
        Assert.Empty(Directory.EnumerateFileSystemEntries(offlinePackages));
        if (staleLock)
        {
            Assert.Equal(2, result.ExitCode);
            Assert.Empty(result.Output);
            Assert.Contains("Candidate restore failed", result.Error, StringComparison.Ordinal);
            Assert.Contains("NU1004", result.Error, StringComparison.Ordinal);
            Assert.Equal(offlinePackages, Assert.Single(Directory.EnumerateFileSystemEntries(scratch.Root)));
            return;
        }
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Empty(result.Error);
        Assert.Equal(result.Output, File.ReadAllText(Path.Join(scratch.Output, "candidate-plan.json")));
        Assert.False(Directory.Exists(Path.Join(scratch.Output, "pack-work")));
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var security = new DirectoryInfo(scratch.Output).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            Assert.True(security.AreAccessRulesProtected);
            Assert.Equal(identity.User, security.GetOwner(typeof(SecurityIdentifier)));
            var rule = Assert.Single(security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>());
            Assert.Equal(identity.User, rule.IdentityReference);
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights);
        }
        else
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(scratch.Output));
        }

        var archivePath = Assert.Single(Directory.EnumerateFiles(Path.Join(scratch.Output, "nuget")));
        Assert.Equal("Elsa.New.4.0.0.nupkg", Path.GetFileName(archivePath));
        using var archive = ZipFile.OpenRead(archivePath);
        using var nuspec = archive.GetEntry("Elsa.New.nuspec")!.Open();
        var metadata = XDocument.Load(nuspec).Descendants().Single(element => element.Name.LocalName == "metadata");
        Assert.Equal(source, (string?)metadata.Elements().Single(element => element.Name.LocalName == "repository").Attribute("commit"));
        var reference = Assert.Single(metadata.Descendants(), element => element.Name.LocalName == "dependency");
        Assert.Equal(dependencyId, (string?)reference.Attribute("id"));
        Assert.Equal("[4.0.40, 5.0.0)", (string?)reference.Attribute("version"));
        using var fingerprint = JsonDocument.Parse(archive.GetEntry("elsa-input-fingerprint.json")!.Open());
        using var plan = JsonDocument.Parse(result.Output);
        var build = plan.RootElement.GetProperty("packages").EnumerateArray().Single(row => row.GetProperty("requires_build").GetBoolean());
        Assert.Equal(build.GetProperty("fingerprint").GetString(), fingerprint.RootElement.GetProperty("fingerprint").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pack_inputs_cannot_overwrite_an_existing_destination(bool directory)
    {
        using var scratch = new PackScratch();
        var sentinel = directory ? Path.Join(Directory.CreateDirectory(scratch.Output).FullName, "keep.txt") : scratch.Output;
        File.WriteAllText(sentinel, "keep these bytes");

        var result = await Run(extraArguments: ["--pack-inputs", scratch.Output]);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("already exists", result.Error, StringComparison.Ordinal);
        Assert.Equal("keep these bytes", File.ReadAllText(sentinel));
        Assert.Equal(scratch.Output, Assert.Single(Directory.EnumerateFileSystemEntries(scratch.Root)));
    }

    [Fact]
    public async Task Pack_inputs_cannot_write_to_a_directory_inside_the_checkout()
    {
        var output = Path.Join(Repo.Root, "candidate-pack-inputs");

        var result = await Run(extraArguments: ["--pack-inputs", output]);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("outside the source checkout", result.Error, StringComparison.Ordinal);
        Assert.False(Path.Exists(output));
        Assert.Empty(Repo.Git("status", "--porcelain"));
    }

    [Theory]
    [InlineData("wrong revision", "checkout at the pinned source")]
    [InlineData("tracked change", "clean checkout")]
    [InlineData("untracked file", "clean checkout")]
    [InlineData("solution byte difference", "must match the solution at the pinned source")]
    public async Task Pack_inputs_require_the_exact_clean_solution_checkout(string condition, string reason)
    {
        switch (condition)
        {
            case "wrong revision": Repo.Git("checkout", "--detach", previewSource); break;
            case "tracked change": Edit("README.md"); break;
            case "untracked file": Repo.Write("candidate-local.test", "untracked"); break;
            case "solution byte difference":
                Repo.Write(".gitattributes", "Elsa.Server.slnx text eol=crlf\n");
                var source = Repo.Commit("Normalize the solution's line endings in Git");
                WriteInputs(PinAt(source, pin.PublishStateRevision), ApprovedIds, SelectedIds);
                File.WriteAllText(Path.Join(Repo.Root, "Elsa.Server.slnx"), Repo.Read("Elsa.Server.slnx").ReplaceLineEndings("\r\n"));
                Repo.Git("add", "--", "Elsa.Server.slnx");
                Assert.Empty(Repo.Git("status", "--porcelain"));
                break;
        }
        using var scratch = new PackScratch();

        var result = await Run(extraArguments: ["--pack-inputs", scratch.Output]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains(reason, result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [Theory]
    [InlineData(false, "assume-unchanged")]
    [InlineData(true, "skip-worktree")]
    public async Task Pack_inputs_refuse_index_flags_that_hide_tracked_source(bool sparse, string flag)
    {
        using var scratch = new PackScratch();
        var objectPlan = await Run();
        Assert.Equal(0, objectPlan.ExitCode);

        if (sparse)
        {
            const string missing = "essentials/src/Http/Http.cs";
            Repo.Git("sparse-checkout", "set", "--no-cone", "/*", $"!/{missing}");
            Assert.False(File.Exists(Path.Join(Repo.Root, missing)));
            Assert.StartsWith("S ", Repo.Git("ls-files", "-v", "--", missing), StringComparison.Ordinal);
        }
        else
        {
            var project = Repo.Project(NewPackage).Path;
            Repo.Git("update-index", "--assume-unchanged", project);
            Repo.Write(project, Repo.Read(project) + "\n<!-- hidden project edit -->");
            Assert.StartsWith("h ", Repo.Git("ls-files", "-v", "--", project), StringComparison.Ordinal);
        }
        Assert.Empty(Repo.Git("status", "--porcelain"));
        Assert.Equal(objectPlan, await Run());

        var result = await Run(extraArguments: ["--pack-inputs", scratch.Output]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains(flag, result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [PosixTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pack_input_alias_must_resolve_the_same_solution_from_the_supplied_path(bool differentDepth)
    {
        using var scratch = new PackScratch();
        var physical = Path.Join(scratch.Root, "physical");
        if (differentDepth)
            physical = Path.Join(physical, "nested");
        Directory.CreateDirectory(physical);
        var alias = Path.Join(scratch.Root, "alias");
        Directory.CreateSymbolicLink(alias, physical);
        var supplied = Path.Join(alias, "candidate");

        var result = await Run(extraArguments: ["--pack-inputs", supplied]);

        if (differentDepth)
        {
            Assert.Equal(2, result.ExitCode);
            Assert.Empty(result.Output);
            Assert.Contains("directory alias", result.Error, StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFileSystemEntries(physical));
        }
        else
        {
            Assert.Equal(0, result.ExitCode);
            Assert.Empty(result.Error);
            Assert.Equal(Repo.Read("Elsa.Server.slnx"), File.ReadAllText(ResolveFilterSolution(supplied)));
        }
    }

    [PosixTheory]
    [InlineData("checkout with a trailing space ")]
    public async Task Pack_inputs_keep_trailing_spaces_in_the_pinned_checkout_path(string directory)
    {
        using var scratch = new PackScratch();
        var checkout = Path.Join(scratch.Root, directory);
        Repo.Git("worktree", "add", "--detach", checkout, pin.SourceCommit);

        var result = await Run(extraArguments: ["--repo", checkout, "--pack-inputs", scratch.Output]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Error);
        Assert.Equal(Path.Join(checkout, "Elsa.Server.slnx"), ResolveFilterSolution(scratch.Output));
    }

    [Fact]
    public async Task Pack_roots_must_exist_in_the_solution_at_the_pinned_commit()
    {
        var missing = Repo.Project(NewPackage).Path;
        WriteSolution(missing);
        var source = Repo.Commit("Omit a selected project from the pinned solution");
        WriteInputs(PinAt(source, pin.PublishStateRevision), ApprovedIds, SelectedIds);
        using var scratch = new PackScratch();

        var result = await Run(extraArguments: ["--pack-inputs", scratch.Output]);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("Build roots missing from the pinned Elsa.Server.slnx", result.Error, StringComparison.Ordinal);
        Assert.Contains(missing, result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [PosixTheory]
    [InlineData(true, "source")]
    [InlineData(false, "publish-state")]
    public async Task Pack_inputs_discard_the_staged_files_if_a_ref_moves(bool moveSource, string reason)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();

        var reference = moveSource ? SourceRef : LedgerRef;
        var original = moveSource ? pin.SourceCommit : pin.PublishStateRevision;
        var advanced = moveSource ? Repo.Commit("Advance main past candidate") : Repo.WriteBack(previewRecord);
        Repo.Git("update-ref", reference, original, advanced);
        Repo.Git("checkout", "--detach", pin.SourceCommit);
        using var scratch = new PackScratch();
        var shim = Path.Join(Repo.Root, ".git", "candidate-pack-git-test");
        Directory.CreateDirectory(shim);
        var script = Path.Join(shim, "git");
        File.WriteAllText(script, """
            #!/bin/sh
            PATH="$ELSA_CANDIDATE_TEST_PATH"
            export PATH
            if [ "$3" = --no-optional-locks ]; then
              for stage in "$ELSA_CANDIDATE_TEST_SCRATCH"/.elsa-candidate-pack-*; do
                if [ -f "$stage/candidate-plan.json" ] && [ -f "$stage/candidate-pack.props" ] && [ -f "$stage/candidate-build.slnf" ]; then
                  git -C "$2" update-ref "$ELSA_CANDIDATE_TEST_REF" "$ELSA_CANDIDATE_TEST_TIP" || exit 1
                fi
              done
            fi
            exec git "$@"
            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var gitPath = Environment.GetEnvironmentVariable("PATH");

        var result = await Run(extraArguments: ["--pack-inputs", scratch.Output], environment: new Dictionary<string, string?>
        {
            ["PATH"] = shim + Path.PathSeparator + gitPath,
            ["ELSA_CANDIDATE_TEST_PATH"] = gitPath,
            ["ELSA_CANDIDATE_TEST_SCRATCH"] = scratch.Root,
            ["ELSA_CANDIDATE_TEST_REF"] = reference,
            ["ELSA_CANDIDATE_TEST_TIP"] = advanced
        });

        Assert.Equal(advanced, Repo.Git("rev-parse", reference));
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains($"{reason} ref moved", result.Error, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch.Root));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task First_party_package_references_cannot_be_emitted_as_build_metadata(bool pinnedTransitive)
    {
        Repo.PackageVersions[NewPackage] = "4.0.0-preview";
        var project = Repo.Project(HttpPackage);
        var references = pinnedTransitive ? project.PinnedTransitive : project.Packages;
        references.Add(NewPackage);
        var source = Repo.Commit("Reach an approved package by ID instead of by project reference");
        WriteInputs(PinAt(source, pin.PublishStateRevision), ApprovedIds, SelectedIds);

        await AssertFailure(1, "first-party PackageReference dependencies");
    }

    [Fact]
    public async Task A_selected_project_cannot_assign_pack_properties_to_an_excluded_namesake()
    {
        Repo.AddProject("essentials/src/Excluded/Elsa.New.csproj", packageId: "Elsa.Excluded");
        var source = Repo.Commit("Name an excluded project after a selected one");
        WriteInputs(PinAt(source, pin.PublishStateRevision), ApprovedIds, SelectedIds);

        await AssertFailure(1, "cannot distinguish projects named Elsa.New");
    }

    [Fact]
    public async Task A_moved_source_ref_is_refused_even_when_its_map_is_unchanged()
    {
        Repo.Commit("Move main without changing its map");

        await AssertFailure(1, "source commit");
    }

    [Fact]
    public async Task A_moved_ledger_ref_is_refused_even_when_its_record_is_unchanged()
    {
        Repo.WriteBack(previewRecord);

        await AssertFailure(1, "publish-state revision");
    }

    [Fact]
    public async Task A_mismatched_map_digest_is_refused()
    {
        WriteInputs(pin with { DependencyMapSha256 = new string('a', 64) }, ApprovedIds, SelectedIds);

        await AssertFailure(1, "dependency map");
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"schema_version\":1}")]
    [InlineData("null")]
    public async Task Malformed_input_does_not_emit_a_plan(string contents)
    {
        File.WriteAllText(inputsFile, contents);

        await AssertFailure(2, "candidate input");
    }

    [Fact]
    public async Task Duplicate_document_members_are_refused_even_when_the_values_match()
    {
        var contents = File.ReadAllText(inputsFile);
        File.WriteAllText(inputsFile, contents.Replace("\"schema_version\":1", "\"schema_version\":1,\"schema_version\":1", StringComparison.Ordinal));

        await AssertFailure(2, "candidate input");
    }

    [Theory]
    [InlineData("elsa.http", "more than once")]
    [InlineData("Elsa.Events.Core", "excluded from the approved inventory")]
    public async Task Invalid_selection_does_not_emit_a_plan(string package, string reason)
    {
        WriteInputs(pin, ApprovedIds, [.. SelectedIds, package]);

        await AssertFailure(1, reason);
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("refs/heads/main~1")]
    [InlineData("refs/heads/missing")]
    public async Task Source_observation_requires_an_exact_named_branch(string reference) =>
        await AssertFailure(2, "ref", reference);

    [Fact]
    public async Task A_remote_tracking_ref_cannot_peel_a_tag_to_the_pinned_commit()
    {
        const string reference = "refs/remotes/synthetic/main";
        Repo.Git("tag", "--annotate", "candidate-source", "--message", "Synthetic tag", pin.SourceCommit);
        Repo.Git("update-ref", reference, "refs/tags/candidate-source");
        Assert.NotEqual(pin.SourceCommit, Repo.Git("rev-parse", reference));
        Assert.Equal(pin.SourceCommit, Repo.Git("rev-parse", $"{reference}^{{commit}}"));

        await AssertFailure(2, "directly to a commit", reference);
    }

    [PosixTheory]
    [InlineData(true, "source")]
    [InlineData(false, "publish-state")]
    public async Task A_ref_that_moves_during_computation_cannot_emit_a_plan(bool moveSource, string reason)
    {
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();

        var reference = moveSource ? SourceRef : LedgerRef;
        var original = moveSource ? pin.SourceCommit : pin.PublishStateRevision;
        var advanced = moveSource ? Repo.Commit("Advance synthetic main") : Repo.WriteBack(previewRecord);
        Repo.Git("update-ref", reference, original, advanced);

        var shim = Path.Join(Repo.Root, ".git", "candidate-git-test");
        Directory.CreateDirectory(shim);
        var script = Path.Join(shim, "git");
        File.WriteAllText(script, """
            #!/bin/sh
            PATH="$ELSA_CANDIDATE_TEST_PATH"
            export PATH
            if [ "$3" = merge-base ] && [ "$4" = --is-ancestor ]; then
              if [ -f "$ELSA_CANDIDATE_TEST_MARKER" ]; then
                git -C "$2" update-ref "$ELSA_CANDIDATE_TEST_REF" "$ELSA_CANDIDATE_TEST_TIP" || exit 1
              else
                touch "$ELSA_CANDIDATE_TEST_MARKER" || exit 1
              fi
            fi
            exec git "$@"
            """);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var gitPath = Environment.GetEnvironmentVariable("PATH");

        var result = await Run(environment: new Dictionary<string, string?>
        {
            ["PATH"] = shim + Path.PathSeparator + gitPath,
            ["ELSA_CANDIDATE_TEST_PATH"] = gitPath,
            ["ELSA_CANDIDATE_TEST_MARKER"] = Path.Join(shim, "validated"),
            ["ELSA_CANDIDATE_TEST_REF"] = reference,
            ["ELSA_CANDIDATE_TEST_TIP"] = advanced
        });

        Assert.Equal(advanced, Repo.Git("rev-parse", reference));
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains($"{reason} ref moved", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ordinary_calculator_options_cannot_override_the_observed_refs()
    {
        var result = await Run(extraArguments: ["--commit", pin.SourceCommit]);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains("Unexpected argument '--commit'", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Local_object_replacements_cannot_change_the_candidate()
    {
        var original = await Run();
        var replacementFile = Path.Join(Repo.Root, ".git", "replacement");
        File.WriteAllText(replacementFile, "Invalid replacement for either a project or the ledger.");
        var replacement = Repo.Git("hash-object", "-w", replacementFile);
        var project = Repo.Git("rev-parse", $"{pin.SourceCommit}:essentials/src/Http/Elsa.Http.csproj");
        var ledger = Repo.Git("rev-parse", $"{pin.PublishStateRevision}:{PublishedVersions.DefaultPath}");
        Repo.Git("replace", project, replacement);
        Repo.Git("replace", ledger, replacement);

        var candidate = await Run();

        Assert.Equal(0, original.ExitCode);
        Assert.Equal(original, candidate);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Missing_objects_fail_without_fetching_from_a_promisor(bool missingLedger)
    {
        var objectName = missingLedger ? $"{pin.PublishStateRevision}:{PublishedVersions.DefaultPath}"
            : $"{pin.SourceCommit}:essentials/src/Http/Elsa.Http.csproj";
        var missing = Repo.Git("rev-parse", objectName);
        var cache = Path.Join(Repo.Root, ".git", "promisor.git");
        Repo.Git("clone", "--bare", "--local", "--no-hardlinks", Repo.Root, cache);
        Repo.Git("config", "remote.origin.url", cache);
        Repo.Git("config", "remote.origin.promisor", "true");
        Assert.Equal("blob", Repo.Git("-C", cache, "cat-file", "-t", missing));
        var looseObject = Path.Join(Repo.Root, ".git", "objects", missing[..2], missing[2..]);
        Assert.True(File.Exists(looseObject));
        File.Delete(looseObject);

        await AssertFailure(2, "names no file");

        var localCheck = GitProcess.Run(Repo.Root, ["cat-file", "-e", missing], environment: new Dictionary<string, string>
        {
            ["GIT_NO_LAZY_FETCH"] = "1",
            ["GIT_ALLOW_PROTOCOL"] = string.Empty
        });
        Assert.NotEqual(0, localCheck.ExitCode);
    }

    private void WriteInputs(CandidatePlanPin pins, string[] approvedPackageIds, string[] selectedPackageIds) =>
        File.WriteAllText(inputsFile, JsonSerializer.Serialize(new { SchemaVersion = 1, Pins = pins, ApprovedPackageIds = approvedPackageIds, SelectedPackageIds = selectedPackageIds }, JsonOptions));

    private CandidateConsumerFixture DeclareConsumer(CandidateProfileRoot[] profileRoots, string[] selection)
    {
        var hostInput = Repo.AddProject($"essentials/src/FixtureHostOnly/{HostOnlyProject}.csproj", packageId: HostOnlyPackage);
        var hostSupport = Repo.AddProject("server/apps/FixtureSupport/Elsa.Fixture.Host.Support.csproj", packable: false, references: [hostInput.Path]);
        Repo.AddProject(FixtureHost, packable: false, references: [hostSupport.Path], packages: ["Jint"]);
        WriteSolution();
        var source = Repo.Commit("Add a synthetic consumer with a transitive host-only build input");
        WriteInputs(PinAt(source, pin.PublishStateRevision), [.. ApprovedIds, HostOnlyPackage], selection);
        return new(source, profileRoots, FixtureHost);
    }

    private string PlanConsumer(CandidateConsumerFixture fixture, string destination) =>
        CandidatePlanCommand.Run(new GitRepository(Repo.Root, exactLocalObjects: true), inputsFile, SourceRef, LedgerRef,
            packInputsDirectory: destination, consumer: fixture);

    private void WriteSolution(string? excluded = null) => Repo.Write("Elsa.Server.slnx", new XElement("Solution",
        new XElement("Folder", new XAttribute("Name", "/essentials/"), Repo.Projects.Where(project => project.Path != excluded)
            .Select(project => new XElement("Project", new XAttribute("Path", project.Path))))).ToString());

    private static string ResolveFilterSolution(string suppliedDirectory)
    {
        using var filter = JsonDocument.Parse(File.ReadAllText(Path.Join(suppliedDirectory, "candidate-build.slnf")));
        return Path.GetFullPath(filter.RootElement.GetProperty("solution").GetProperty("path").GetString()!, suppliedDirectory);
    }

    private CandidatePlanPin PinAt(string source, string ledger)
    {
        using var objects = new ObjectCache(Repo.Calculator);
        var mapSha = new CommitSnapshot(objects, source, DatasetSource.Derived).ComputeMapSha256();
        return new CandidatePlanPin(source, ledger, mapSha);
    }

    private async Task<JsonDocument> Evaluate(string project, string props, params string[] arguments)
    {
        var result = await RunDotnet(["msbuild", project, "-nologo", "-nodeReuse:false", $"-property:CustomBeforeDirectoryBuildProps={props}",
            "-getProperty:PackageVersion,ElsaInputFingerprint,ElsaVersionComputationCommit", .. arguments]);
        Assert.True(result.ExitCode == 0, result.Output + result.Error);
        return JsonDocument.Parse(result.Output);
    }

    private static void AssertProperties(JsonElement result, string version, string fingerprint, string source)
    {
        var properties = result.GetProperty("Properties");
        Assert.Equal(version, properties.GetProperty("PackageVersion").GetString());
        Assert.Equal(fingerprint, properties.GetProperty("ElsaInputFingerprint").GetString());
        Assert.Equal(source, properties.GetProperty("ElsaVersionComputationCommit").GetString());
    }

    private async Task AssertFailure(int exitCode, string reason, string sourceRef = SourceRef)
    {
        var result = await Run(sourceRef);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.Empty(result.Output);
        Assert.Contains(reason, result.Error, StringComparison.Ordinal);
    }

    private Task<(int ExitCode, string Output, string Error)> Run(string sourceRef = SourceRef,
        string[]? extraArguments = null, IReadOnlyDictionary<string, string?>? environment = null) =>
        RunDotnet([typeof(VersionCalculator).Assembly.Location, "candidate-plan", "--inputs", inputsFile,
            "--source-ref", sourceRef, "--ledger-ref", LedgerRef, .. extraArguments ?? []], environment);

    private async Task<(int ExitCode, string Output, string Error)> RunDotnet(string[] arguments,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = Repo.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        if (environment is not null)
            foreach (var (name, value) in environment)
                startInfo.Environment[name] = value;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the version calculator.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }

    private sealed class PosixTheoryAttribute : TheoryAttribute
    {
        public PosixTheoryAttribute()
        {
            if (OperatingSystem.IsWindows())
                Skip = "The process fixture wraps Git with a POSIX executable script.";
        }
    }

    private sealed class PackScratch : IDisposable
    {
        private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("elsa-pack-input-test-");

        public string Root => scratch.FullName;
        public string Output => Path.Join(Root, "pack-inputs");

        public void Dispose() => scratch.Delete(recursive: true);
    }
}
