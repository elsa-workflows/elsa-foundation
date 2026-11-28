using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.ActorFoundation.Hosting;
using Elsa.ActorFoundation.TestSupport;
using Kernel.Foundation.Sqlite;
using Kernel.WorkflowActor;
using Contract = Kernel.Foundation.Contracts;
using PublicActor = Kernel.WorkflowActor.WorkflowActor;

namespace Kernel.Native.AssignmentCapture;

internal static class AssignmentCaptureExperiment
{
    private const string Definition = "assignment-capture-proof";
    private const string Unselected = "assignment-capture-unselected";
    private const string Variable = "Observed";
    private const string First = """{"quote":"é","list":[true,null,{"count":9007199254740993}]}""";
    private const string UnselectedValue = "synthetic unselected data";
    private const string ShadowedValue = "synthetic shadowed data";
    private const string Final = """{"state":"final","list":[1,false,null]}""";

    private static async Task<int> Main()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;
        var directory = Directory.CreateTempSubdirectory(Definition);
        try
        {
            var path = Path.Combine(directory.FullName, "kernel.db");
            var scope = EmbeddedTenant.Bind(Definition);
            var otherScope = ContractScopes.Bind("other-tenant");
            var registry = new WorkflowRegistry().Add(Build(Definition)).Add(Build(Unselected));
            var disabled = await ExecuteAsync("capture-disabled", new() { UseStructuralJournal = true },
                new Scenario(Definition, Overflow: false));
            var enabled = await ExecuteAsync("capture-enabled", new()
            {
                UseStructuralJournal = true,
                AssignmentCaptureExperiment = new(Definition, Variable)
            }, new(Definition, Overflow: false), new(Definition, Overflow: true), new(Unselected, Overflow: false));

            var reopened = new SqliteEmbeddedFoundation(path, "fresh-reader", PublicActor.ActorType);
            await reopened.InstallShippedAsync(token);
            var reads = reopened.CreateReads();
            var journal = (Contract.IActorSequencedJournalReads)reads;
            var outputs = (Contract.IActorTerminalOutputReads)reads;
            Require(journal.SupportsSequencedJournal, "shipped SQLite exposes the committed sequenced journal");

            var entries = await CaptureAsync(enabled[0].Actor);
            var overBudget = await CaptureAsync(enabled[1].Actor);
            Require(entries.Select(x => x.Data.GetProperty("entry").GetProperty("activity").GetString())
                .SequenceEqual(new[] { "first", "null", "latest" }),
                "three selected assignments appear in order, including the assignment from an activity result");
            Require(entries.Select(x => x.Position.Revision).Distinct().Count() == 1 &&
                entries[0].Position.CommitOrdinal < entries[1].Position.CommitOrdinal &&
                entries[1].Position.CommitOrdinal < entries[2].Position.CommitOrdinal &&
                entries[0].Position.Sequence < entries[1].Position.Sequence &&
                entries[1].Position.Sequence < entries[2].Position.Sequence,
                "the persisted entries have distinct ordered positions within one committed turn");
            Require(entries.Select(x => x.Data.GetProperty("entry").GetProperty("frame").GetString())
                .OfType<string>().Where(frame => frame.Length > 0).Distinct().Count() == entries.Length &&
                entries.All(x => x.Data.GetProperty("entry").GetProperty("variable").GetString() == Variable),
                "each assignment identifies its activity run and selected declaration");
            using var first = JsonDocument.Parse(First);
            Require(entries[0].Data.GetProperty("disposition").GetString() == "captured" &&
                JsonElement.DeepEquals(entries[0].Data.GetProperty("value"), first.RootElement) &&
                entries[0].Data.GetProperty("value").GetProperty("list")[2].GetProperty("count").GetRawText() == "9007199254740993",
                "cold read-back returns JSON with its nested values and exact large integer");
            using var final = JsonDocument.Parse(Final);
            Require(entries[2].Data.GetProperty("disposition").GetString() == "captured" &&
                JsonElement.DeepEquals(entries[2].Data.GetProperty("value"), final.RootElement),
                "the third committed history value is the latest variable assignment");
            Require(entries[1].Data.GetProperty("disposition").GetString() == "captured" &&
                entries[1].Data.GetProperty("value").ValueKind == JsonValueKind.Null,
                "a captured null retains its JSON value");
            Require(overBudget.Select(x => x.Data.GetProperty("entry").GetProperty("activity").GetString())
                .SequenceEqual(new[] { "first", "null", "budget-first", "budget-second" }) &&
                overBudget[2].Data.GetProperty("disposition").GetString() == "captured" &&
                overBudget[3].Data.GetProperty("disposition").GetString() == "budgetOmitted" &&
                !overBudget[3].Data.TryGetProperty("value", out _),
                "two individually fitting writes exceed the turn budget together and the first omission retains metadata alone");

            Require((await CaptureAsync(disabled[0].Actor)).Length == 0 &&
                (await CaptureAsync(enabled[2].Actor)).Length == 0,
                "default-off host and unselected workflow retain no assignment records");
            Require(await journal.ReadSequencedJournalAsync(otherScope, enabled[0].Actor, 0, null, 64, token) is null &&
                await outputs.ReadTerminalOutputAsync(otherScope, enabled[0].Actor, enabled[0].EndedAt, true, token) is null,
                "a different tenant cannot read the journal or the final output for this actor");

            foreach (var (actor, endedAt) in disabled.Concat(enabled))
            {
                var output = await outputs.ReadTerminalOutputAsync(scope, actor, endedAt, true, token);
                if (output is not { Omitted: false, Values: { } values })
                    throw new InvalidOperationException($"Missing terminal output for {actor.Id}.");
                using var named = JsonDocument.Parse(values);
                if (!JsonElement.DeepEquals(named.RootElement.GetProperty("Result"), final.RootElement))
                    throw new InvalidOperationException($"Unexpected terminal output for {actor.Id}.");
            }
            Console.WriteLine("PASS the normal terminal output returns the latest value as JSON in all four runs");
            return 0;

            async Task<(Contract.ActorRef Actor, long EndedAt)[]> ExecuteAsync(
                string owner, NativeExecutionOptions options, params Scenario[] scenarios)
            {
                var foundation = new SqliteEmbeddedFoundation(path, owner, PublicActor.ActorType);
                await foundation.InstallShippedAsync(token);
                var actor = new PublicActor([new NativeExecutionModel(registry, options)]);
                await using var host = foundation.CreateHostedService(actor, reason => throw new InvalidOperationException(reason));
                var ownerReads = foundation.CreateReads();
                var runtime = new WorkflowRuntime(await foundation.OpenIngressAsync(token), ownerReads);
                await host.StartAsync(token);
                var result = new List<(Contract.ActorRef, long)>();
                foreach (var (workflow, overflow) in scenarios)
                {
                    var input = new JsonObject { ["overflow"] = overflow };
                    var start = await runtime.StartAsync(scope, $"{owner}-{workflow}-{overflow}",
                        NativeExecutionModel.Start(workflow, input: input), cancellationToken: token);
                    if (start is not { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } reference })
                        throw new InvalidOperationException($"Workflow admission failed for {workflow}.");
                    while (true)
                    {
                        var point = await ownerReads.GetAsync(scope, reference, token);
                        if (point is { Header.Status: Contract.ActorStatus.Finished, Header.EndedAt: { } endedAt })
                        {
                            result.Add((reference, endedAt));
                            break;
                        }
                        if (host.LastError is { } error) throw new InvalidOperationException("SQLite owner failed.", error);
                        if (point is { Header.Status: Contract.ActorStatus.Faulted })
                            throw new InvalidOperationException($"Workflow {workflow} faulted.");
                        await Task.Delay(25, token);
                    }
                }
                await host.StopAsync(token);
                return [.. result];
            }

            async Task<(Contract.SequencedJournalEntry Position, JsonElement Data)[]> CaptureAsync(Contract.ActorRef actor)
            {
                var page = await journal.ReadSequencedJournalAsync(scope, actor, 0, null, 64, token);
                if (page is null || !page.CapturedFromStart || page.UpperSequence == 0 ||
                    page.ScannedThroughSequence != page.UpperSequence)
                    throw new InvalidOperationException("The proof requires the full committed journal.");
                var captured = new List<(Contract.SequencedJournalEntry, JsonElement)>();
                foreach (var item in page.Items)
                {
                    if (item.Entry is null) throw new InvalidOperationException("A committed journal entry was unavailable.");
                    if (item.Entry.Contains(UnselectedValue, StringComparison.Ordinal) ||
                        item.Entry.Contains(ShadowedValue, StringComparison.Ordinal))
                        throw new InvalidOperationException("An unselected or shadowed value entered the journal.");
                    using var decoded = JsonDocument.Parse(item.Entry);
                    if (decoded.RootElement.ValueKind == JsonValueKind.Object &&
                        decoded.RootElement.TryGetProperty("entry", out var entry) &&
                        entry.TryGetProperty("marker", out var marker) &&
                        marker.GetString() == AssignmentCaptureJournal.Marker)
                        captured.Add((item, decoded.RootElement.Clone()));
                }
                return [.. captured];
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static Workflow Build(string id) => Wf.Workflow(id,
        Wf.Sequence("root",
            Wf.Node<ProduceJson>("first").Capture(Variable),
            Wf.Set("unselected", "Other", UnselectedValue),
            Wf.GraphActivity("shadow", new GraphBoundary { Variables = [new(Variable)] },
                Wf.Set("shadowed-assignment", Variable, ShadowedValue)),
            Wf.Set("null", Variable, Binding.Literal(null)),
            Wf.If("budget-case", Binding.Var("input", "overflow"),
                Wf.Sequence("budget-writes",
                    Wf.Set("budget-first", Variable, new string('x', AssignmentCaptureJournal.TurnByteBudget / 2)),
                    Wf.Set("budget-second", Variable, new string('y', AssignmentCaptureJournal.TurnByteBudget / 2)))),
            Wf.Set("latest", Variable, Binding.Literal(JsonNode.Parse(Final))),
            Wf.Node<SetOutput>("output", ("Name", "Result"), ("Value", Binding.Var(Variable)))),
        (Variable, "initializer"), ("Other", null));

    private sealed class ProduceJson : Activity<JsonNode>
    {
        protected override ValueTask<Transition> ExecuteAsync(ActivityContext context) =>
            ValueTask.FromResult(Complete(JsonNode.Parse(First)!));
    }

    private sealed record Scenario(string Workflow, bool Overflow);

    private static void Require(bool condition, string expectation)
    {
        if (!condition) throw new InvalidOperationException(expectation);
        Console.WriteLine($"PASS {expectation}");
    }
}
