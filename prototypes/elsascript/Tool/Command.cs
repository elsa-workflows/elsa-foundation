using System.Text.Json;
using System.Text.Json.Nodes;

namespace ElsaScript.Cli;

internal sealed record Command(string Name, string? Target, Dictionary<string,string> Options)
{
    internal const string Usage = """
        ElsaScript 0.15 · innovation tool
        Connected commands
          elsascript connect URL --name NAME [--token-env VARIABLE] [--replace]
          elsascript catalog --target NAME
          elsascript pull DEFINITION --target NAME [--output FILE.elsa]
          elsascript preview FILE.elsa --target NAME [--entry NAME]
          elsascript proposal ID | audit --target NAME
          elsascript run --draft (--proposal ID | FILE.elsa) --target NAME [--input JSON|@FILE]
          elsascript publish (--proposal ID | FILE.elsa --preview ID) --target NAME
          Use --draft with status, inspect, logs, wait, approve, reject or cancel for a draft run.
          elsascript check FILE.elsa --target NAME [--entry NAME]  Sends source for validation only
          elsascript run DEFINITION --target NAME [--input JSON|@FILE] [--key KEY]
          elsascript status|inspect|logs|wait|cancel RUN --target NAME
          elsascript approve|reject RUN --target NAME [--task ID]
        Default token variable ELSASCRIPT_TOKEN. Reuse the same key and inputs after a lost response.

        Local commands
          elsascript FILE.elsa [--entry NAME] [--input JSON|@FILE] [--detach | --interactive]
          elsascript run FILE.elsa             Same as direct execution
          elsascript check FILE.elsa [--entry NAME]
          elsascript test FILE.elsa [--entry NAME] [--cases FILE] [--case NAME] [--trace] [--break CALL]
          elsascript requirements FILE.elsa     Inspect declarations without loading packages
          elsascript restore [FILE.elsa] --source DIR_OR_HTTPS --trust [--remember] [--lock]
          elsascript forget [FILE.elsa]         Revoke automatic installation for these requirements
          elsascript init FILE.elsa [--output DIR]
          elsascript list | catalog
          elsascript status|inspect|logs|wait|cancel RUN
          elsascript approve|reject RUN [--task ID] [--detach]
          elsascript worker                    Process outstanding work until idle
          elsascript studio [FILE.elsa] [--open] [--write]

        Common options: --project DIR, --file FILE.elsa for run management, --json
        Use --source or ELSASCRIPT_SOURCE for first use. --remember authorizes the exact locked graph.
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
            if (word is "--project" or "--entry" or "--input" or "--task" or "--source" or "--file" or "--output"
                or "--target" or "--name" or "--token-env" or "--key" or "--proposal" or "--preview" or "--cases" or "--case" or "--break")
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
        var selection = options.ContainsKey("--proposal");
        var target = name is "test" or "pull" or "preview" or "proposal" or "publish" or "connect" or "init" or "requirements" or "run" or "check" or "approve" or "reject" or "cancel" or "status" or "logs" or "wait" or "inspect";
        if (selection && name is "publish" or "run") target = false;
        var optionalFile = name is "restore" or "forget" or "studio";
        if (words.Count != (target ? 2 : 1) && !(optionalFile && words.Count == 2)) throw new ArgumentException("Expected a single command and its required argument. See --help.");
        if (name == "connect" || options.ContainsKey("--target"))
        {
            string[] remote = name switch
            {
                "connect" => ["--name", "--token-env", "--replace"],
                "pull" => ["--target", "--output"],
                "preview" => ["--target", "--entry"],
                "proposal" or "audit" => ["--target"],
                "publish" when selection => ["--target", "--proposal"],
                "publish" when options.ContainsKey("--preview") => ["--target", "--preview"],
                "run" when options.ContainsKey("--draft") && selection => ["--target", "--proposal", "--input", "--draft"],
                "run" when options.ContainsKey("--draft") && !selection && words[1].EndsWith(".elsa", StringComparison.OrdinalIgnoreCase)
                    => ["--target", "--draft", "--input", "--entry"],
                "run" when !selection && !words[1].EndsWith(".elsa", StringComparison.OrdinalIgnoreCase) => ["--target", "--input", "--key"],
                "check" => ["--target", "--entry"],
                "approve" or "reject" => ["--target", "--task", "--draft"],
                "catalog" => ["--target"],
                "cancel" or "status" or "inspect" or "logs" or "wait" => ["--target", "--draft"],
                _ => throw new ArgumentException("Connected execution requires a published definition. See --help.")
            };
            foreach (var key in options.Keys)
                if (key != "--json" && !remote.Contains(key)) throw new ArgumentException($"Unexpected option for connected {name}: {key}.");
            return new(name, words.ElementAtOrDefault(1), options);
        }
        string[] allowed = name switch
        {
            "run" => ["--source", "--entry", "--input", "--interactive", "--detach"],
            "test" => ["--entry", "--cases", "--case", "--trace", "--break"],
            "check" => ["--entry", "--source"],
            "init" => ["--output"],
            "requirements" or "forget" => [],
            "approve" or "reject" => ["--task", "--detach"],
            "restore" => ["--source", "--trust", "--remember", "--lock"],
            "studio" => ["--open", "--write", "--source"],
            "worker" => ["--background"],
            "help" or "-h" or "--help" or "--version" or "list" or "catalog" or "cancel" or "status" or "logs" or "wait" or "inspect" => [],
            _ => throw new ArgumentException($"Unknown command '{name}'. See --help.")
        };
        foreach (var key in options.Keys)
            if (key is not ("--project" or "--json") && !allowed.Contains(key) &&
                !(key == "--file" && name is "list" or "catalog" or "status" or "inspect" or "logs" or "wait" or "cancel" or "approve" or "reject" or "worker"))
                throw new ArgumentException($"Unexpected option for {name}: {key}.");
        if (options.ContainsKey("--break") && options.ContainsKey("--json"))
            throw new ArgumentException("Breakpoints require text output.");
        if (options.ContainsKey("--interactive") && (options.ContainsKey("--json") || options.ContainsKey("--detach")))
            throw new ArgumentException("Use --interactive without --json or --detach.");
        if (name == "restore" && !options.ContainsKey("--trust"))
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

    public int Report(string command, JsonElement report, string? target = null)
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
            text += $"\nUse approve or reject with run {run[..12]}" + (target == null ? "." : $" --target {target}.") + (tasks.GetArrayLength() > 1 ? " Select a task with --task ID." : "");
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
