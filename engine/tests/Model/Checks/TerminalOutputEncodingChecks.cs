using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Contract = Elsa.Workflows.Engine.Contracts;
using ContractKinds = Elsa.Workflows.Engine.Contracts.Kinds;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Checks which end results the store keeps with a run, and which it leaves out.</summary>
internal static class TerminalOutputEncodingChecks
{
    internal static async Task<int> RunAsync(bool postgres)
    {
        CheckEncodingBudget();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = deadline.Token;
        const string node = "terminal-output-probe";
        var actor = new EncodingProbe();
        var scope = ContractScopes.Bind("terminal-output");
        var folder = Directory.CreateTempSubdirectory("terminal-output-");
        try
        {
            var sqlite = postgres ? null : new SqliteEmbeddedFoundation(Path.Combine(folder.FullName, "engine.db"), node, actor.Type);
            var options = postgres
                ? new DbContextOptionsBuilder<EngineDb>().UseServer(Environment.GetEnvironmentVariable("ENGINE_PREVIEW_POSTGRES") ??
                    throw new InvalidOperationException("Supply an empty dedicated PostgreSQL fixture.")).Options
                : null;
            EngineDb Open() => PostgresPreviewHosting.CreateShippedContext(options!, actor.Type);
            if (sqlite is not null) await sqlite.InstallAsync(token);
            else await ProductStore.PrepareAsync(Open, token);
            var requests = postgres ? PostgresPreviewHosting.CreateRequests(Open, node, actor.Type) : null;
            IHostedService host = sqlite is null
                ? new PostgresPreviewHostedService(Open, node, actor, Escalate, requests: requests)
                : sqlite.CreateHostedService(actor, Escalate);
            await using var dispose = (IAsyncDisposable)host;
            var ingress = sqlite is null
                ? (IIngress)await PostgresPreviewHosting.OpenFoundationAsync(Open, actor.Type, requests, cancellationToken: token)
                : await sqlite.OpenIngressAsync(token);
            var reads = sqlite is null ? (IActorReads)ingress : sqlite.CreateReads();
            await host.StartAsync(token);
            foreach (var kind in new[] { "kept", "oversized", "deep", "unsupported" })
            {
                var response = await ingress.SendAsync(scope, new Target.Start(new Contract.StartSpec(actor.Type, kind)), kind,
                    ContractKinds.Start, cancellationToken: token);
                if (response is not { Outcome: AdmissionOutcome.Accepted, Actor: { } exact })
                    throw new InvalidOperationException($"The encoding probe did not admit its {kind} root.");
                ActorView? point;
                while ((point = await reads.GetAsync(scope, exact, token)) is null) await Task.Delay(25, token);
                var output = point.Header.EndedAt is { } endedAt
                    ? await ((IActorTerminalOutputReads)reads).ReadTerminalOutputAsync(scope, exact, endedAt, true, token) : null;
                Require(point.Header.Status == ActorStatus.Finished && output is { Names: """["Result"]""" } && (kind == "kept"
                        ? output is { Omitted: false, Values: not null } : output is { Omitted: true, Values: null }),
                    kind == "kept" ? "an ordinary end result is kept with the exact terminal checkpoint"
                        : $"a {kind} end result keeps the exact terminal checkpoint and omits the value");
            }
            await host.StopAsync(token);
            return 0;
        }
        finally { folder.Delete(recursive: true); }

        static void Escalate(string reason) => throw new InvalidOperationException(reason);
    }

    private sealed class EncodingProbe : Contract.IActorType
    {
        public string Type => Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor.ActorType;
        public bool Withholds(ActorHeader header) => false;
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => false;
        public RestorePlan RestoreWaits(ActorHeader header, string state) => new([], [], []);
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
        {
            JsonNode value;
            switch (turn.Header.TypeData)
            {
                case "oversized":
                    value = JsonValue.Create(new string('π', 3 * 1024 * 1024))!;
                    break;
                case "kept":
                    value = JsonValue.Create("kept value")!;
                    break;
                case "deep":
                    value = JsonValue.Create("deep")!;
                    for (var depth = 0; depth < 64; depth++) value = new JsonArray(value);
                    break;
                default:
                    value = JsonValue.Create(double.NaN)!;
                    break;
            }
            turn.End(ActorStatus.Finished, new JsonObject { ["Result"] = value });
            return ValueTask.CompletedTask;
        }
    }

    private static void CheckEncodingBudget()
    {
        const int limit = 64 * 1024;
        var split = new string('a', 4095) + "💠" + "\n";
        var within = new JsonObject
        {
            ["Result"] = new JsonArray(JsonValue.Create(split), JsonValue.Create(10), (JsonNode?)null)
        };
        var complete = TerminalOutputEncoding.Capture(within, limit)!;
        using var restored = JsonDocument.Parse(complete.Value!);
        Require(complete.Names == """["Result"]""" && restored.RootElement.GetProperty("Result")[0].GetString() == split &&
            restored.RootElement.GetProperty("Result")[1].GetInt32() == 10 &&
            restored.RootElement.GetProperty("Result")[2].ValueKind == JsonValueKind.Null,
            "bounded encoding preserves a Unicode scalar across chunks and exact JSON types");

        var escapedProperty = new JsonObject { ["\n💠"] = 7 };
        var encodedProperty = TerminalOutputEncoding.Capture(escapedProperty, limit)!.Value!;
        Require(TerminalOutputEncoding.Capture(escapedProperty, encodedProperty.Length).Value is { } exact &&
            exact.SequenceEqual(encodedProperty) && TerminalOutputEncoding.Capture(escapedProperty, encodedProperty.Length - 1) is { Value: null },
            "the output byte cap accepts its exact boundary and refuses one byte less");

        var large = new string('x', 2 * 1024 * 1024);
        using var parsed = JsonDocument.Parse($$"""{"large":"{{large}}"}""");
        var strings = new JsonObject { ["Result"] = large };
        var raw = new JsonObject { ["Result"] = JsonValue.Create(parsed.RootElement.GetProperty("large")) };
        var names = new JsonObject { [large] = "sample" };
        var nestedName = new JsonObject { ["Result"] = new JsonObject { [new string('Ω', limit / 2)] = 5 } };
        var start = GC.GetAllocatedBytesForCurrentThread();
        var streamed = TerminalOutputEncoding.Capture(strings, limit);
        var quoted = TerminalOutputEncoding.Capture(raw, limit);
        var named = TerminalOutputEncoding.Capture(names, limit);
        var nested = TerminalOutputEncoding.Capture(nestedName, limit);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Require(streamed is { Names: """["Result"]""", Value: null } && quoted is { Names: """["Result"]""", Value: null } &&
            named is null && nested is { Names: """["Result"]""", Value: null } &&
            allocated < 2 * 1024 * 1024,
            $"oversized managed strings, parsed tokens and output names are omitted before allocating a full body ({allocated} allocation bytes)");

        JsonNode nestedValue = JsonValue.Create("deep")!;
        for (var depth = 0; depth < 64; depth++) nestedValue = new JsonArray(nestedValue);
        var tooDeep = new JsonObject { ["Result"] = nestedValue };
        var unsupported = new JsonObject { ["Result"] = double.NaN };
        var malformed = JsonNode.Parse("""{"Result":1,"Result":2}""")!.AsObject();
        Require(TerminalOutputEncoding.Capture(tooDeep, limit) is { Names: """["Result"]""", Value: null } &&
            TerminalOutputEncoding.Capture(unsupported, limit) is { Names: """["Result"]""", Value: null } &&
            TerminalOutputEncoding.Capture(malformed, limit) is null,
            "deep, invalid and malformed values omit capture without throwing");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"ok {message}");
    }
}
