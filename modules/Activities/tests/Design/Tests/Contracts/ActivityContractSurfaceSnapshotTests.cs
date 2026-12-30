using System.Text.Json.Nodes;
using CShells.Features;
using Elsa.Activities.Bpmn;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Activities.Flowchart;
using Elsa.Activities.Graph.Runtime;
using Elsa.Activities.Http;
using Elsa.Activities.Primitives;
using Elsa.Activities.Scheduling;
using Elsa.Activities.Scripting;
using Elsa.Activities.Sequence;
using Elsa.Activities.Design.Tests.Fixtures;
using Elsa.Activities.Design.Tests.Integration;
using Elsa.Decisions.Workflows;
using Elsa.Integrations.Connectors.Microsoft365;
using Elsa.Integrations.Connectors.Slack;
using Elsa.UserTasks;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Xunit;

namespace Elsa.Activities.Design.Tests.Contracts;

/// <summary>
/// Contract-surface snapshot guard (#1119). Reads the catalog entries of the shipped activity
/// modules, normalizes the result to a total ordinal ordering, and compares it against a committed
/// baseline. Any added, removed or altered input, output or outcome port lands as a reviewable JSON diff.
/// </summary>
/// <remarks>
/// <para>
/// The entries carry <c>[ActivityValueOutcomes]</c> too, so <c>SendHttpRequest</c>'s dynamic per-status-code ports —
/// the exact gap class that motivated this guard — appear in the baseline.
/// </para>
/// <para>
/// To accept an intended contract change, re-run this test with
/// <c>ELSA_UPDATE_ACTIVITY_CONTRACT_BASELINE=1</c> and commit the rewritten baseline alongside the source
/// change, mirroring the <c>ELSA_UPDATE_EF_CORE_BASELINE</c> ratchet in <c>tests/Architecture/Tests</c>.
/// </para>
/// </remarks>
public sealed class ActivityContractSurfaceSnapshotTests
{
    private const string UpdateEnvironmentVariable = "ELSA_UPDATE_ACTIVITY_CONTRACT_BASELINE";

    private const string RegenerationCommand =
        $"{UpdateEnvironmentVariable}=1 dotnet test modules/Activities/tests/Design/Tests/Elsa.Activities.Design.Tests.csproj " +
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
        var activities = await ReadShippedActivitiesAsync();
        var store = new InMemoryReconcilerHarness.CatalogStore();
        await InMemoryReconcilerHarness.BuildReconciler(store, new InMemoryReconcilerHarness.InMemorySource("shipped", "CLR", [.. activities]))
            .Reconcile(CancellationToken.None);
        var contractHashes = store.Versions.ToDictionary(version => store.Definitions.Single(item => item.Id == version.DefinitionId).ActivityTypeKey, version => version.Hash!);
        var actual = ActivityContractSurface.Serialize(ActivityContractSurface.Build(activities, contractHashes));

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
                $"The surface was written to '{ActualPath}'. Generate the baseline with:{Environment.NewLine}{RegenerationCommand}");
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

    private static async Task<IReadOnlyList<ActivityVersionReconciliationModel>> ReadShippedActivitiesAsync()
    {
        await using var catalog = RegisteredCatalog.Create(services =>
        {
            foreach (var module in ShippedModules)
                module.ConfigureServices(services);
            services.AddMicrosoft365Connector().AddSlackConnector();
        });
        return [.. await catalog.Source.Read(CancellationToken.None)];
    }

    /// <summary>The features that install the shipped activities, apart from the connectors, which have none. Removing one shrinks the surface, which fails the comparison.</summary>
    private static IReadOnlyList<IShellFeature> ShippedModules { get; } =
        [new UserTasksRuntimeFeature(), new ActivitiesPrimitivesFeature(), new ActivitiesSchedulingFeature(),
        new ActivitiesControlFlowFeature(), new ActivitiesSequenceFeature(), new ActivitiesScriptingFeature(),
        new ActivitiesFlowchartFeature(), new GraphActivitiesRuntimeHostingFeature(),
        new DispatchWorkflowDesignFeature(), new ActivitiesHttpFeature(), new ActivitiesBpmnFeature(), new DecisionsWorkflowsFeature()];

    private static string BaselinePath => Path.Combine(ContractsDirectory, "activity-contract-surface.baseline.json");

    private static string ActualPath => Path.Combine(ContractsDirectory, "activity-contract-surface.actual.json");

    private static string ContractsDirectory => Path.Combine(
        RepoRoot, "modules", "Activities", "tests", "Design", "Tests", "Contracts");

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
}
