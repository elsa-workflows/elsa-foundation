using System.Text.Json;
using System.Text.Json.Nodes;

namespace ElsaScript.Cli;

internal sealed record Command(string Name, string? Target, Dictionary<string,string> Options)
{
    internal const string Usage = """
        ElsaScript 0.11 · local innovation tool
          elsascript FILE.elsa [--entry NAME] [--input JSON|@FILE] [--detach | --interactive]
          elsascript run FILE.elsa             Same as direct execution
          elsascript check FILE.elsa [--entry NAME]
          elsascript restore --source DIR --trust
          elsascript list | catalog
          elsascript status|inspect|logs|wait|cancel RUN
          elsascript approve|reject RUN [--task ID] [--detach]
          elsascript worker                    Process outstanding work until idle
          elsascript studio [--open] [--write]

        Common options: --project DIR (default current directory), --json
        Use a full run ID or a unique prefix of at least eight characters.
        Local state persists in .elsa. Run a worker to resume timers after shutdown.
        Only restore trusted .NET packages. They run with your permissions.
        """;
    public bool Has(string key) => Options.ContainsKey(key);
    public string? Get(string key) => Options.GetValueOrDefault(key);
    public bool Json => Has("--json");

    public static Command Parse(string[] args)
    {
        var options = new Dictionary<string,string>(StringComparer.Ordinal);
        var words = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var word = args[i];
            if (word is "--help" or "-h" or "--version") { words.Add(word); continue; }
            if (!word.StartsWith('-')) { words.Add(word); continue; }
            var value = "";
            if (word is "--project" or "--entry" or "--input" or "--task" or "--source")
            {
                if (++i == args.Length || args[i].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[i]))
                    throw new ArgumentException($"Missing value for {word}.");
                value = args[i];
            }
            if (!options.TryAdd(word, value)) throw new ArgumentException($"Duplicate option {word}.");
        }
        if (words.Count == 0) words.Add("help");
        if (words[0].EndsWith(".elsa", StringComparison.Ordinal)) words.Insert(0, "run");
        var name = words[0];
        var target = name is "run" or "check" or "approve" or "reject" or "cancel" or "status" or "logs" or "wait" or "inspect";
        if (words.Count != (target ? 2 : 1)) throw new ArgumentException("Expected a single command and its required argument. See --help.");
        string[] allowed = name switch
        {
            "run" => ["--entry", "--input", "--interactive", "--detach"],
            "check" => ["--entry"],
            "approve" or "reject" => ["--task", "--detach"],
            "restore" => ["--source", "--trust"],
            "studio" => ["--open", "--write"],
            "worker" => ["--background"],
            "help" or "-h" or "--help" or "--version" or "list" or "catalog" or "cancel" or "status" or "logs" or "wait" or "inspect" => [],
            _ => throw new ArgumentException($"Unknown command '{name}'. See --help.")
        };
        foreach (var key in options.Keys)
            if (key is not ("--project" or "--json") && !allowed.Contains(key))
                throw new ArgumentException($"Unexpected option for {name}: {key}.");
        if (options.ContainsKey("--interactive") && (options.ContainsKey("--json") || options.ContainsKey("--detach")))
            throw new ArgumentException("Use --interactive without --json or --detach.");
        if (name == "restore" && !(options.ContainsKey("--source") && options.ContainsKey("--trust")))
            throw new ArgumentException("Restore requires --source DIR and --trust. Review the project and packages first.");
        return new(name, words.ElementAtOrDefault(1), options);
    }

    public JsonObject Inputs()
    {
        var input = Get("--input") ?? "{}";
        if (input.StartsWith('@')) input = File.ReadAllText(input[1..]);
        return JsonNode.Parse(input, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject
            ?? throw new ArgumentException("Expected a JSON input object.");
    }
}

internal sealed class Output(bool json, TextWriter writer)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public void Print(object value, string text)
    {
        writer.WriteLine(json ? JsonSerializer.Serialize(value, Options) : text);
        writer.Flush();
    }

    public int Report(string command, JsonElement report)
    {
        var run = report.GetProperty("run").GetString()!;
        var status = report.GetProperty("status").GetString();
        var output = report.GetProperty("output");
        var result = output.ValueKind == JsonValueKind.Object && output.TryGetProperty("result", out var value) ? value : output;
        var tasks = report.GetProperty("tasks");
        var wait = tasks.GetArrayLength() > 0;
        var title = wait ? $"Awaiting approval · {tasks[0].GetProperty("title")}" :
            report.GetProperty("waiting").GetBoolean() ? "Waiting for timer" : status;
        var text = $"{run}  {title}";
        if (status == "Finished" && result.ValueKind != JsonValueKind.Null)
            text = command == "run" ? result.ToString() : $"{text}\n{result}";
        if (status == "Faulted") text += $"\n{report.GetProperty("fault")}";
        if (wait)
        {
            foreach (var task in tasks.EnumerateArray())
                text += $"\n  {task.GetProperty("title")} · {task.GetProperty("assigneeId")} · {task.GetProperty("id")}";
            text += $"\nUse approve or reject with run {run[..12]}." + (tasks.GetArrayLength() > 1 ? " Select a task with --task ID." : "");
        }
        if (command == "logs")
        {
            var history = report.GetProperty("history");
            foreach (var item in history.EnumerateArray())
            {
                var step = item.GetProperty("step");
                text += $"\n  {step.GetProperty("phase"),-10} {step.GetProperty("name")} {step.GetProperty("label")}";
            }
            Print(new { run, status, history }, text);
        }
        else if (command == "inspect")
            Print(report, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        else Print(new { run, status, definition = report.GetProperty("definition"), version = report.GetProperty("version"),
                artifact = report.GetProperty("artifact"), waiting = report.GetProperty("waiting"), tasks,
                result, fault = report.GetProperty("fault") }, text);
        return status == "Faulted" ? 1 : 0;
    }
}
