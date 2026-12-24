using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.Hosting;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Sqlite;
using Kernel.Native.Run;
using Kernel.Native;
using Kernel.WorkflowActor;

namespace Elsa.Workbench.Qualification;

internal static partial class WorkbenchPostgresPreview
{
    private static async Task VerifyNativeDestinationsAsync(string directory, CancellationToken token)
    {
        const string variable = "balance";
        var definition = new Workflow("assignment-destination-proof",
            TestWf.Sequence("root",
                Wf.Node<FixtureResult>("bound-result").Capture(variable),
                Wf.GraphActivity("shadow", new GraphBoundary { Variables = [new(variable)] },
                    Wf.Set("local-write", variable, Binding.Literal(840))),
                Wf.Set("unapproved-shape", variable, Binding.Literal("outside-number-shape")),
                Wf.Set("root-write", variable, Binding.Literal(120))),
            new Dictionary<string, JsonNode?> { [variable] = JsonValue.Create(910) })
        {
            ExecutableSelection = "fixture-exact-selection",
            CapturedVariable = new(variable, variable, IsScalar: true)
        };
        var registry = new WorkflowRegistry().Add(definition);
        var model = new NativeExecutionModel(registry, new NativeExecutionOptions
        {
            UseStructuralJournal = true,
            AssignmentCapture = new(64, 60_000, (_, _, shape) => shape == JsonValueKind.Number)
        });
        var scope = EmbeddedTenant.Bind("fixture-assignments");
        var foundation = new SqliteEmbeddedFoundation(Path.Combine(directory, "assignment-destination.sqlite"),
            "assignment-destination-owner", WorkflowActor.ActorType);
        await foundation.InstallAsync(token);
        await using var owner = foundation.CreateHostedService(new WorkflowActor([model]), reason => throw new InvalidOperationException(reason));
        await owner.StartAsync(token);
        var reads = foundation.CreateReads();
        var runtime = new WorkflowRuntime(await foundation.OpenIngressAsync(token), reads);
        var receipt = await runtime.StartAsync(scope, "exact-assignment-destinations", NativeExecutionModel.Start(definition),
            cancellationToken: token);
        if (receipt.Actor is not { } actor) throw new InvalidOperationException("The assignment destination fixture did not start.");
        while (await reads.GetAsync(scope, actor, token) is not { Header.Status: ActorStatus.Finished })
        {
            if (owner.LastError is { } error) throw new InvalidOperationException("The assignment destination owner failed.", error);
            await Task.Delay(20, token);
        }

        var history = (IActorAssignmentCapture)reads;
        var entries = await history.ListAssignmentsAsync(scope, actor, 0, 0, 10, token);
        Require(entries.Count == 2 && entries.All(entry => entry.Declaration == variable),
            "root result binding and explicit Set capture, with zero occurrences for initialization, a shadowing graph, and an unapproved shape");
        var values = new List<int>();
        foreach (var entry in entries)
        {
            var payload = await history.ReadAssignmentAsync(scope, actor, entry.Revision, entry.Ordinal,
                "assignment-fixture", "destination-check", token);
            values.Add(JsonSerializer.Deserialize<int>(payload!.Payload!));
        }
        Require(values.SequenceEqual([110, 120]), "the two exact destination values remain in assignment order");
        await owner.StopAsync(token);
    }

    private sealed class FixtureResult : Activity<JsonNode>
    {
        protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) =>
            ValueTask.FromResult(Complete(JsonValue.Create(110)!));
    }
}
