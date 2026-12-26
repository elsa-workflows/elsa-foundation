using System.Text.Json;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using WorkflowActorType = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using static Elsa.Workflows.Engine.Model.TestWf;
using static Elsa.Workflows.Engine.Model.Wf;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Two invocations so that an earlier binary can leave a real SQLite checkpoint for a later binary to resume.</summary>
internal static class SqlitePairedLabelChecks
{
    private const string Tenant = "paired-labels";
    private const string Original = "embedded-original";
    private const string Correlation = "attempted-new";
    private const string Name = "attempted-name";

    /// <summary>
    /// Labels that, beside the correlation ID, fill all that a workflow may set. The actor keeps three labels of the header for itself.
    /// </summary>
    private static readonly string[] Sentinels =
        [.. Enumerable.Range(1, HeaderLimits.MaxLabels - 3 - 1).Select(index => $"sentinel-label-{index}")];

    private sealed record Scenario(
        string Id, bool NameFirst = false, bool AtCapacity = false, bool EarlierWrite = false,
        bool ClearCorrelation = false, bool PriorName = false, bool OversizedName = false, bool CorrelationOnly = false)
    {
        public string EventKey => $"resume-{Id}";
        public bool Refused => OversizedName || (AtCapacity && !ClearCorrelation && !CorrelationOnly);
    }

    private static readonly Scenario[] Cases =
    [
        new("correlation-first", AtCapacity: true),
        new("name-first", NameFirst: true, AtCapacity: true),
        new("preserve-earlier-write", NameFirst: true, AtCapacity: true, EarlierWrite: true),
        new("preserve-existing-name", PriorName: true, OversizedName: true),
        new("replace-at-capacity", AtCapacity: true, CorrelationOnly: true),
        new("clear-then-add-at-capacity", NameFirst: true, AtCapacity: true, ClearCorrelation: true),
        new("write-both", NameFirst: true)
    ];

    internal static async Task<int> RunAsync(string phase, string folder)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = budget.Token;
        var path = Path.Combine(folder, "labels.db");
        var referencesPath = Path.Combine(folder, "actors.json");
        var scope = EmbeddedTenant.Bind(Tenant);
        var registry = new WorkflowRegistry();
        foreach (var scenario in Cases)
        {
            var write = Node<StagedLabels>("writer", ("Scenario", scenario.Id));
            write.Script = new ScriptAccess([], [], WorkflowState: true);
            var steps = new List<Node> { Event("gate", scenario.EventKey) };
            if (scenario.EarlierWrite)
                steps.Add(SetCorrelationId("earlier", "earlier-this-turn"));
            steps.Add(write);
            registry.Add(Workflow(scenario.Id, Sequence("root", [.. steps])));
        }

        var actor = new WorkflowActorType([new NativeExecutionModel(registry, new NativeOptions())]);
        var foundation = new SqliteEmbeddedFoundation(path, $"labels-{phase}", actor.Type);
        if (phase == "seed")
        {
            Directory.CreateDirectory(folder);
            Require(!File.Exists(path) && !File.Exists(referencesPath), "seed requires a fresh fixture directory");
        }
        else
            Require(File.Exists(path) && File.Exists(referencesPath), "resume requires the original SQLite file and actor IDs");

        await foundation.InstallAsync(token);
        var reads = foundation.CreateReads();
        var ingress = await foundation.OpenIngressAsync(token);
        await using var owner = foundation.CreateHostedService(actor, reason => throw new InvalidOperationException(reason));
        await owner.StartAsync(token);

        if (phase == "seed")
        {
            var references = new Dictionary<string, string>(StringComparer.Ordinal);
            var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false };
            var options = new DbContextOptionsBuilder<KernelDb>().UseSqlite(connection.ToString()).Options;
            await using var db = KernelDb.ForRoots(options);
            foreach (var scenario in Cases)
            {
                var labels = new Dictionary<string, string> { [NativeLabels.CorrelationId] = Original };
                if (scenario.AtCapacity)
                    foreach (var sentinel in Sentinels) labels.Add(sentinel, "untouched");
                if (scenario.PriorName) labels.Add(NativeLabels.InstanceName, "original name");
                var start = WorkflowActorType.Start(NativeExecutionModel.Start(scenario.Id, Modes.Balanced)) with { Labels = labels };
                var admitted = await ingress.SendAsync(scope, new Contract.Target.Start(start), scenario.Id, Contract.Kinds.Start,
                    cancellationToken: token);
                Require(admitted.Outcome == Contract.AdmissionOutcome.Accepted && admitted.Actor is not null, $"{scenario.Id}: start admitted");
                var reference = admitted.Actor!.Value;
                var waitKey = $"{Tenant}_event:{scenario.EventKey}";
                while (!await db.Subscriptions.AnyAsync(item => item.Key == waitKey, token)) await WaitAsync();
                CheckWaiting(scenario, (await reads.GetAsync(scope, reference, token))!.Header);
                references.Add(scenario.Id, reference.Id);
                Console.WriteLine($"{scenario.Id}: committed wait and original labels on {reference.Id}");
            }
            await File.WriteAllTextAsync(referencesPath, JsonSerializer.Serialize(references), token);
        }
        else
        {
            var references = JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllTextAsync(referencesPath, token))!;
            foreach (var scenario in Cases)
            {
                var reference = new Contract.ActorRef(references[scenario.Id]);
                CheckWaiting(scenario, (await reads.GetAsync(scope, reference, token))!.Header);
                var admitted = await ingress.SendAsync(scope, new Contract.Target.Event($"event:{scenario.EventKey}"), scenario.EventKey,
                    Contract.Kinds.Event, cancellationToken: token);
                Require(admitted.Outcome == Contract.AdmissionOutcome.Accepted, $"{scenario.Id}: resume event admitted");
                Contract.ActorHeader? header;
                while ((header = (await reads.GetAsync(scope, reference, token))?.Header) is null or { Status: Contract.ActorStatus.Running })
                    await WaitAsync();

                var expectedCorrelation = scenario.Refused ? scenario.EarlierWrite ? "earlier-this-turn" : Original
                    : scenario.ClearCorrelation ? null : Correlation;
                var expectedName = scenario.Refused ? scenario.PriorName ? "original name" : null : scenario.CorrelationOnly ? null : Name;
                Require(header.Ref == reference, $"{scenario.Id}: original actor resumed");
                Require(header.Status == (scenario.Refused ? Contract.ActorStatus.Faulted : Contract.ActorStatus.Finished),
                    $"{scenario.Id}: terminal status was {header.Status}");
                if (scenario.Refused)
                    Require(header.TypeData.Contains("workflow.label.refused", StringComparison.Ordinal), $"{scenario.Id}: label refusal");
                Require(header.Labels.GetValueOrDefault(NativeLabels.CorrelationId) == expectedCorrelation,
                    $"{scenario.Id}: correlation label after resume; expected {expectedCorrelation ?? "<absent>"}");
                Require(header.Labels.GetValueOrDefault(NativeLabels.InstanceName) == expectedName,
                    $"{scenario.Id}: instance name after resume; expected {expectedName ?? "<absent>"}");
                Require(HoldsSentinels(scenario, header),
                    $"{scenario.Id}: unrelated embedded label preserved");
                Console.WriteLine($"{scenario.Id}: {header.Status} with expected labels on {reference.Id}");
            }
        }

        return 0;

        async Task WaitAsync()
        {
            if (owner.LastError is { } fault) throw new InvalidOperationException("The SQLite owner failed.", fault);
            await Task.Delay(20, token);
        }
    }

    private static void CheckWaiting(Scenario scenario, Contract.ActorHeader header)
    {
        Require(header.Status == Contract.ActorStatus.Running && header.Labels.GetValueOrDefault(NativeLabels.CorrelationId) == Original,
            $"{scenario.Id}: committed wait with the embedded correlation label");
        Require(header.Labels.GetValueOrDefault(NativeLabels.InstanceName) == (scenario.PriorName ? "original name" : null) &&
            HoldsSentinels(scenario, header),
            $"{scenario.Id}: original name and unrelated labels");
    }

    private static bool HoldsSentinels(Scenario scenario, Contract.ActorHeader header) =>
        Sentinels.All(sentinel => header.Labels.GetValueOrDefault(sentinel) == (scenario.AtCapacity ? "untouched" : null));

    private static void Require(bool expected, string message)
    {
        if (!expected) throw new InvalidOperationException(message);
    }

    [WorkflowState]
    public sealed class StagedLabels : Activity<string>
    {
        [Input] public string Scenario { get; set; } = "";

        protected override ValueTask<Transition> ExecuteAsync(TestContext context)
        {
            var scenario = Cases.Single(item => item.Id == Scenario);
            var state = context.WorkflowState ?? throw new InvalidOperationException("The fixture has no workflow-state access.");
            var name = scenario.OversizedName ? new string('x', 1_025) : Name;
            if (scenario.NameFirst) state.InstanceName = name;
            state.CorrelationId = scenario.ClearCorrelation ? null : Correlation;
            if (!scenario.NameFirst && !scenario.CorrelationOnly) state.InstanceName = name;
            return new(Complete("probe"));
        }
    }
}
