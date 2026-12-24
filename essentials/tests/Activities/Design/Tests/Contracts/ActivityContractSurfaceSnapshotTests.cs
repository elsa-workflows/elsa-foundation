using LegacyAttributes = Elsa.Activities.Runtime.Core.Attributes;
using System.Reflection;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using CShells.Features;
using Elsa.Activities.Primitives;
using Elsa.Activities.Scheduling;
using Elsa.UserTasks;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using BpmnProcess = Elsa.Activities.Bpmn.Activities.BpmnProcess;
using DispatchWorkflowActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using GraphActivity = Elsa.Activities.Graph.Runtime.Activities.GraphActivity;
using HttpEndpoint = Elsa.Activities.Http.Activities.HttpEndpoint;
using IfActivity = Elsa.Activities.If.Activities.If;
using RunJavaScript = Elsa.Activities.Scripting.Activities.RunJavaScript;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Activities.Design.Tests.Contracts;

/// <summary>
/// Contract-surface snapshot guard (#1119). Reads the production CLR scan and explicitly registered module
/// catalog entries, normalizes the result to a total ordinal ordering, and compares it against a committed
/// baseline. Any added, removed or altered input, output or outcome port lands as a reviewable JSON diff.
/// </summary>
/// <remarks>
/// <para>
/// The scanner also reads <c>[ActivityValueOutcomes]</c>, so <c>SendHttpRequest</c>'s dynamic per-status-code ports —
/// the exact gap class that motivated this guard — appear in the baseline.
/// </para>
/// <para>
/// To accept an intended contract change, re-run this test with
/// <c>ELSA_UPDATE_ACTIVITY_CONTRACT_BASELINE=1</c> and commit the rewritten baseline alongside the source
/// change, mirroring the <c>ELSA_UPDATE_EF_CORE_BASELINE</c> ratchet in <c>essentials/tests/Architecture/Tests</c>.
/// </para>
/// </remarks>
public sealed class ActivityContractSurfaceSnapshotTests
{
    private const string UpdateEnvironmentVariable = "ELSA_UPDATE_ACTIVITY_CONTRACT_BASELINE";

    private const string RegenerationCommand =
        $"{UpdateEnvironmentVariable}=1 dotnet test essentials/tests/Activities/Design/Tests/Elsa.Activities.Design.Tests.csproj " +
        "--filter FullyQualifiedName~ActivityContractSurfaceSnapshotTests";

    [Fact]
    public async Task The_catalog_allows_an_http_response_without_a_body_or_content_type()
    {
        var activity = Assert.Single(await ReadShippedActivitiesAsync(), model => model.ActivityTypeKey == "Elsa.WriteHttpResponse");
        Assert.Equal("1.2.0", activity.Version);
        var body = Assert.Single(activity.Outputs, output => output.ReferenceKey == "Body");
        Assert.False(body.IsRequired);
        Assert.True(body.IsNullable);
        var contentType = Assert.Single(activity.Outputs, output => output.ReferenceKey == "ContentType");
        Assert.False(contentType.IsRequired);
        Assert.True(contentType.IsNullable);
        Assert.True(Assert.Single(activity.Outputs, output => output.ReferenceKey == "StatusCode").IsRequired);
        Assert.True(Assert.Single(activity.Outputs, output => output.ReferenceKey == "Headers").IsRequired);
    }

    [Fact]
    public async Task Activity_contract_surface_matches_the_committed_baseline()
    {
        var actual = ActivityContractSurface.Serialize(ActivityContractSurface.Build(await ReadShippedActivitiesAsync()));

        if (Environment.GetEnvironmentVariable(UpdateEnvironmentVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BaselinePath)!);
            File.WriteAllText(BaselinePath, actual);
            File.Delete(ActualPath);
            return;
        }

        if (!File.Exists(BaselinePath))
        {
            File.WriteAllText(ActualPath, actual);
            Assert.Fail(
                $"No activity contract baseline exists at '{BaselinePath}'. " +
                $"The scanned surface was written to '{ActualPath}'. Generate the baseline with:{Environment.NewLine}{RegenerationCommand}");
        }

        var expected = File.ReadAllText(BaselinePath);
        if (Normalize(expected) == Normalize(actual))
        {
            // Clear a stale artifact from an earlier failing run so the working tree does not carry noise.
            if (File.Exists(ActualPath))
                File.Delete(ActualPath);
            return;
        }

        File.WriteAllText(ActualPath, actual);
        Assert.Fail(
            $"The activity contract surface no longer matches the committed baseline.{Environment.NewLine}" +
            $"Baseline: {BaselinePath}{Environment.NewLine}" +
            $"Actual:   {ActualPath}{Environment.NewLine}{Environment.NewLine}" +
            $"{Diff(expected, actual)}{Environment.NewLine}" +
            $"If the change is intended, refresh the baseline in the same commit as the source change:{Environment.NewLine}{RegenerationCommand}");
    }

    /// <summary>
    /// Every activity module is represented in the scan. A module whose assembly stops being copied into the
    /// scan folder would otherwise silently drop its whole contract surface and still look like a green
    /// "no diff" run, so each anchor type is asserted present rather than trusted implicitly.
    /// </summary>
    [Fact]
    public async Task Every_shipped_activity_assembly_contributes_its_anchor_activity()
    {
        var models = await ReadShippedActivitiesAsync();

        foreach (var anchor in ActivityAnchors)
        {
            var key = anchor.GetCustomAttribute<LegacyAttributes.ActivityAttribute>(inherit: false)?.Type ?? anchor.FullName;
            Assert.True(models.Any(model => model.ActivityTypeKey == key),
                $"Assembly '{anchor.Assembly.GetName().Name}' contributed no activities to the contract scan (anchor '{key}' is missing).");
        }

        foreach (var registered in new[] { CreateUserTask.ActivityType, "Elsa.WriteLine", "Elsa.Delay" })
            Assert.Single(models, model => model.ActivityTypeKey == registered && model.ConsumerKey == ActivityRegistry.CatalogConsumer);
    }

    /// <summary>
    /// The scan folder holds only the shipped activity assemblies, never the test doubles
    /// (<c>ProbeActivity</c>, <c>FaultingActivity</c>, the ClrFixture activities). Those live in the same
    /// output directory, so a scan pointed at <c>AppContext.BaseDirectory</c> would smuggle them into the
    /// baseline; this asserts the isolation holds.
    /// </summary>
    [Fact]
    public async Task Scan_excludes_test_double_activities()
    {
        var models = await ReadShippedActivitiesAsync();

        Assert.DoesNotContain(models, model => model.ActivityTypeKey.Contains(".Testing.", StringComparison.Ordinal));
        Assert.DoesNotContain(models, model => model.ActivityTypeKey.Contains(".Tests.", StringComparison.Ordinal));
    }

    private static async Task<IReadOnlyList<ActivityVersionReconciliationModel>> ReadShippedActivitiesAsync()
    {
        using var folder = ActivityAssemblyFolder.Containing(ActivityAssemblies);
        var scanner = new ClrAssemblyScanner(
            new ActivityTypeVersionResolver(),
            new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);

        var services = new ServiceCollection();
        foreach (var feature in RegisteredModules)
            feature.ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<IActivityRegistry>();
        var source = new ClrActivityReconciliationSource(scanner, Options.Create(new ClrReconciliationOptions()), activityRegistry: registry);
        return [.. scanner.Scan(folder.Path), .. await source.Read(CancellationToken.None)];
    }

    /// <summary>The modules whose activities are only registered, never scanned from their assembly.</summary>
    private static IReadOnlyList<IShellFeature> RegisteredModules { get; } =
        [new UserTasksRuntimeFeature(), new ActivitiesPrimitivesFeature(), new KernelActivitiesSchedulingFeature()];

    /// <summary>
    /// One anchor type per scanned activity assembly. Referencing a type (rather than probing by assembly
    /// name) makes the compiler enforce that the project reference exists, so deleting a module breaks the
    /// build here instead of quietly shrinking the baseline.
    /// </summary>
    private static IReadOnlyList<Type> ActivityAnchors { get; } =
    [
        typeof(BpmnProcess),
        typeof(IfActivity),
        typeof(DispatchWorkflowActivity),
        typeof(FlowchartActivity),
        typeof(GraphActivity),
        typeof(HttpEndpoint),
        typeof(RunJavaScript),
        typeof(SequenceActivity)
    ];

    private static IReadOnlyList<Assembly> ActivityAssemblies { get; } =
        ActivityAnchors.Select(anchor => anchor.Assembly).Distinct().ToArray();

    /// <summary>The same assembly set, for sibling contract guards that read attributes through a normal load.</summary>
    public static IReadOnlyList<Assembly> ShippedActivityAssemblies => ActivityAssemblies;

    private static string BaselinePath => Path.Combine(ContractsDirectory, "activity-contract-surface.baseline.json");

    private static string ActualPath => Path.Combine(ContractsDirectory, "activity-contract-surface.actual.json");

    private static string ContractsDirectory => Path.Combine(
        RepoRoot, "essentials", "tests", "Activities", "Design", "Tests", "Contracts");

    private static string RepoRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Elsa.Server.slnx")))
                directory = directory.Parent;

            return directory?.FullName
                   ?? throw new InvalidOperationException("Could not locate the Elsa Foundation repository root.");
        }
    }

    // Compare on parsed structure, not raw text, so a line-ending or trailing-newline difference between a
    // Windows checkout and a macOS/Linux run never reads as a contract change.
    private static string Normalize(string json) =>
        JsonNode.Parse(json)?.ToJsonString() ?? throw new InvalidOperationException("Contract surface document is not valid JSON.");

    /// <summary>
    /// A minimal line diff. The repo has no snapshot library, and the point is to put the changed contract
    /// lines in the failure message so a reviewer sees *what* moved without opening two files.
    /// </summary>
    private static string Diff(string expected, string actual)
    {
        var expectedLines = expected.ReplaceLineEndings("\n").Split('\n');
        var actualLines = actual.ReplaceLineEndings("\n").Split('\n');
        var expectedSet = expectedLines.ToHashSet(StringComparer.Ordinal);
        var actualSet = actualLines.ToHashSet(StringComparer.Ordinal);

        var removed = expectedLines.Where(line => !actualSet.Contains(line) && line.Trim().Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var added = actualLines.Where(line => !expectedSet.Contains(line) && line.Trim().Length > 0).Distinct(StringComparer.Ordinal).ToArray();

        return string.Join(Environment.NewLine,
            [
                .. removed.Take(40).Select(line => "- " + line.Trim()),
                .. added.Take(40).Select(line => "+ " + line.Trim())
            ]);
    }

    /// <summary>
    /// A temp folder holding exactly the shipped activity assemblies. The scanner takes a folder and reads
    /// every DLL in it, so pointing it at the test output directory would sweep in the test-double activities
    /// as well; copying the intended set keeps the baseline scoped to what actually ships.
    /// </summary>
    private sealed class ActivityAssemblyFolder : IDisposable
    {
        private ActivityAssemblyFolder(string path) => Path = path;

        public string Path { get; }

        public static ActivityAssemblyFolder Containing(IEnumerable<Assembly> assemblies)
        {
            var directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "elsa-activity-contract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            foreach (var assembly in assemblies)
            {
                var source = assembly.Location;
                File.Copy(source, System.IO.Path.Combine(directory, System.IO.Path.GetFileName(source)), overwrite: true);
            }

            return new ActivityAssemblyFolder(directory);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup; a locked file must not fail the test.
            }
        }
    }
}
