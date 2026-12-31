using System.Text;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;
using ElsaScript.Testing;

namespace ElsaScript.Cli;

internal sealed partial class Execution
{
    public async Task<int> TestAsync(CancellationToken token)
    {
        var path = project.Source(command.Target!);
        var source = await File.ReadAllTextAsync(path, token);
        project.ValidateSource(source);
        var entry = Entry(source);
        var cases = command.Get("--cases") ?? Path.ChangeExtension(path, ".tests.json");
        var selected = WorkflowTests.Read(await File.ReadAllTextAsync(cases, token))
            .Where(c => command.Get("--case") is not string filter || c.Name == filter).ToArray();
        if (selected.Length == 0) throw new ArgumentException("No matching scenario.");
        var temp = Directory.CreateTempSubdirectory("elsascript-test-");
        var results = new List<TestResult>();
        try
        {
            // Use this project's trusted catalog, with a disposable publication store and no live worker.
            await LocalElsa.RunAsync(temp.FullName, services => Configure(services, temp.FullName), factory =>
                LocalElsa.InScope(factory, async services =>
                {
                    var scripts = services.GetRequiredService<ScriptDirectory>();
                    foreach (var publication in plugins.Modules.SelectMany(m => m.Publications))
                        await scripts.PublishAsync(publication, token);
                    await scripts.LoadWorkflowsAsync(token);
                    var script = Script.Compile(source, scripts.Language);
                    var tests = new WorkflowTests(script, entry);
                    var breakpoint = command.Get("--break");
                    if (breakpoint != null && !script.Bindings.ContainsKey(breakpoint))
                        throw new ArgumentException("Choose an imported call name for --break.");
                    foreach (var scenario in selected)
                    {
                        var next = false;
                        async Task Pause(Invocation call, CancellationToken ct)
                        {
                            if (!next && call.Name != breakpoint) return;
                            Console.WriteLine($"Paused in {scenario.Name} at {Describe(path, call)}");
                            while (true)
                            {
                                Console.Write("[n]ext call, [c]ontinue, [q]uit > ");
                                switch (await Console.In.ReadLineAsync(ct))
                                {
                                    case "n": next = true; return;
                                    case "c": next = false; return;
                                    case null or "q": throw new InvalidOperationException("Debug session stopped.");
                                }
                            }
                        }
                        results.Add(await tests.RunAsync(scenario, breakpoint == null ? null : Pause, token));
                    }
                    return true;
                }), token, plugins.Features);
        }
        finally { temp.Delete(true); }

        var passed = results.Count(r => r.Passed);
        var text = new StringBuilder();
        foreach (var result in results)
        {
            text.AppendLine($"{(result.Passed ? "PASS" : "FAIL")} {result.Name} · {result.ElapsedMs} ms virtual");
            if (command.Has("--trace"))
                foreach (var step in result.Steps)
                    text.AppendLine($"  {Describe(path, step.Call)} -> {step.Fault ?? step.Value?.ToJsonString() ?? "null"} at {step.ReplyAtMs} ms");
            if (result.Failure != null) text.AppendLine($"  {Describe(path, result.Failure)}");
            if (!result.Passed) text.AppendLine($"  {result.Error}");
        }
        text.Append($"{passed}/{results.Count} passed");
        output.Print(new { entry, passed, failed = results.Count - passed, results }, text.ToString());
        return passed == results.Count ? 0 : 1;
    }

    private static string Describe(string path, Invocation call) =>
        $"{Path.GetFileName(path)}:{call.Line}:{call.Column} +{call.AtMs} ms {call.Name}{call.Args.ToJsonString()}";
}
