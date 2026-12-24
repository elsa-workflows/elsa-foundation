using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using Kernel.Foundation.Contracts;

namespace Innovation;

internal static class Playground
{
    internal static async Task<int> Try(string? file)
    {
        Console.WriteLine("ElsaScript 0.4  /  Elsa 4 Native  /  Innovation");
        Console.WriteLine("Local fixtures only. No packages will be published.");
        file ??= Select("Source", ["release.elsa", "release-list.elsa", "review.elsa", "runner-recovery.elsa", "await-evidence.elsa",
            "Demo/Workflows/Shipping.elsa", "Demo/Workflows/RetryInvoice.elsa"]);
        if (!File.Exists(file) && File.Exists(Path.Combine("examples", file)))
            file = Path.Combine("examples", file);
        var source = File.ReadAllText(file);
        var script = Script.Compile(source, Contracts.Create());
        var entry = script.Workflows.Keys.First();
        Console.WriteLine();
        Console.WriteLine(source);
        var scenario = Select("Scenario", Fixture.Scenarios);
        var inputs = Contracts.Defaults(entry);
        if (!Shape.Record(script.Workflows[entry].Parameters.ToDictionary(x => x.Key, x => Contracts.Create().Resolve(x.Value, new(1, 1)))).Matches(inputs))
        {
            Console.Write("Inputs as a JSON object > ");
            inputs = JsonNode.Parse(Console.ReadLine() ?? "{}") as JsonObject ?? throw new InvalidDataException("Expected a JSON object.");
        }
        var run = Session.Create(source, entry, inputs, new Fixture { Scenario = scenario });
        await run.Pump();
        int seen = 0;
        while (true)
        {
            var cp = run.Run;
            foreach (var e in cp.History.Skip(seen))
                Console.WriteLine("  " + e);
            seen = cp.History.Count;
            Console.WriteLine($"\n{cp.Status}   ·   {TimeSpan.FromMilliseconds(cp.Now)} elapsed on the fixture clock");
            if (cp.Output != null)
                Console.WriteLine(cp.Output.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var options = run.Eligible().ToArray();
            if (options.Length > 0)
            {
                var choice = Select("Retry one lost platform", [.. options.Select(r => r.Text(1) + " · " + r.Frame), "Stop"]);
                if (choice == "Stop")
                    return 1;
                await run.Retry(options.Single(r => choice == r.Text(1) + " · " + r.Frame).Frame);
                continue;
            }
            if (cp.Status != ActorStatus.Running)
                return cp.Status == ActorStatus.Faulted ? 1 : 0;
            if (cp.Waits.Values.FirstOrDefault() is { } wait)
            {
                Console.Write($"Event {wait.Key} {wait.Stamp} · enter JSON or cancel > ");
                var raw = Console.ReadLine() ?? "cancel";
                if (raw == "cancel") await run.Cancel();
                else
                {
                    try { await run.Resume(wait.Id, JsonSerializer.Deserialize<JsonElement>(raw)); }
                    catch (JsonException e) { Console.WriteLine(e.Message); }
                }
                continue;
            }
            var approval = cp.Pending.First();
            Console.WriteLine(approval[1]!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            var action = Select("Decision for " + approval.Text(0), ["held", "approved", "superseded", "Cancel run"]);
            if (action == "Cancel run")
                await run.Cancel();
            else
                await run.Decide(run.TaskId(approval), approval.Text(0), action);
        }
    }

    private static string Select(string title, string[] choices)
    {
        Console.WriteLine("\n" + title);
        for (int i = 0; i < choices.Length; i++)
            Console.WriteLine($"  {i + 1}. {choices[i]}");
        while (true)
        {
            Console.Write("> ");
            var text = Console.ReadLine() ?? throw new InvalidDataException("Input closed.");
            if (int.TryParse(text, out var selection) && selection > 0 && selection <= choices.Length)
                return choices[selection - 1];
            Console.WriteLine("Enter the number of one of the choices.");
        }
    }
}
