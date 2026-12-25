using System.Text.Json;
using System.Text.Json.Nodes;
using ElsaScript;
using ElsaScript.Native;
using Innovation;
using Kernel.Foundation.Contracts;
using Kernel.Native;

return await Cli.MainAsync(args);

internal static class Cli
{
    private const string Usage = """
        ElsaScript 0.4 · innovation CLI · local host
        release --help                   Plan, package or tag a committed workflow directory
        try [FILE]                       Guided local run with interactive owner decisions
        check FILE                       Validate all definitions and bindings
        plan FILE [--entry NAME]         Print the Native activity tree as JSON
        catalog                          Print host activity signatures
        run FILE [--entry NAME] [--input JSON] [--scenario NAME] [--state NEWFILE]
        show STATE                       Inspect a local checkpoint
        decide STATE TASK ACTOR approved|held
        replace STATE TASK ACTOR         Supersede the current fixture candidate
        resume STATE WAIT_ID EVENT_JSON  Deliver an event to a registered waiting activity
        retry STATE [FRAME]              Retry one eligible runner loss
        cancel STATE                     Cancel an open run
        Scenarios: clear, failed, lost, two-lost, timeout, replace, blocked, review-unavailable
        """;

    public static async Task<int> MainAsync(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help")
            { Console.WriteLine(Usage); return 0; }
            if (args[0] == "release")
                return ReleaseCommand.Execute(args[1..]);
            if (args[0] == "try" && args.Length <= 2)
                return await Playground.Try(args.ElementAtOrDefault(1));
            if (args[0] == "catalog")
            {
                var catalog = Contracts.Create();
                Print(new { activities = catalog.Calls, types = catalog.Types, help = catalog.Help,
                    exports = catalog.Exports.Select(e => new { e.Module, e.Name, e.Version, e.Signature, e.Help, slots = e.Block?.Slots }),
                    unsupported = catalog.Unsupported });
                return 0;
            }
            if (args.Length < 2)
                throw new ArgumentException(Usage);
            var (command, path) = (args[0], args[1]);
            if (command is "check" or "plan" or "run")
            {
                var options = new Dictionary<string, string>();
                for (int i = 2; i < args.Length; i += 2)
                {
                    if (i + 1 == args.Length || args[i] is not ("--entry" or "--scenario" or "--input" or "--state") ||
                        !options.TryAdd(args[i], args[i + 1]))
                        throw new ArgumentException("Invalid option " + args[i]);
                }
                var selected = options.GetValueOrDefault("--entry");
                string source;
                if (path.EndsWith(".elsapack", StringComparison.Ordinal))
                {
                    var package = WorkflowPackage.Load(path);
                    var item = package.Manifest.Workflows.SingleOrDefault(w => w.Id == selected)
                        ?? throw new ArgumentException("Supply --entry with a registered workflow ID from release inspect.");
                    if (!item.File.EndsWith(".elsa", StringComparison.Ordinal))
                        throw new ArgumentException("This host executes ElsaScript entries only.");
                    if (item.Dependencies is { Length: > 0 })
                        throw new ArgumentException("This entry needs the durable host. Install the package with --install.");
                    source = package.Sources[item.File];
                    selected = item.Entry;
                }
                else source = File.ReadAllText(path);
                var script = Script.Compile(source, Contracts.Create());
                var entry = selected ?? script.Workflows.Keys.First();
                var workflow = new Compiler(script, Contracts.Bind).Build(entry, Session.Revision(source, entry));
                if (command == "check")
                {
                    var registrations = script.Workflows.Values.Where(d => d.Id != null)
                        .Select(d => new { name = d.Name, id = d.Id, version = d.Version });
                    Print(new { valid = true, workflows = script.Workflows.Keys, registrations, entry, nodes = workflow.Nodes.Count });
                    return 0;
                }
                if (command == "plan")
                { Print(Tree(workflow.Root)); return 0; }
                var scenario = options.GetValueOrDefault("--scenario") ?? "clear";
                if (!Fixture.Scenarios.Contains(scenario))
                    throw new ArgumentException("Unknown scenario.");
                var inputs = options.TryGetValue("--input", out var raw) ? JsonNode.Parse(raw) as JsonObject
                    ?? throw new ArgumentException("--input expects a JSON object.") : Contracts.Defaults(entry);
                var session = Session.Create(source, entry, inputs, new() { Scenario = scenario });
                await session.Pump();
                var file = options.GetValueOrDefault("--state");
                if (file == null && session.Run.Status != ActorStatus.Finished)
                    file = Path.Combine(Path.GetTempPath(), "elsascript-" + session.Run.RunId + ".json");
                if (file != null)
                    Save(file, session, false);
                return Describe(session, file);
            }
            if (command is not ("show" or "resume" or "decide" or "replace" or "retry" or "cancel"))
                throw new ArgumentException(Usage);
            if (!File.Exists(path))
                throw new FileNotFoundException("Missing checkpoint " + path);
            using var guard = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var loaded = JsonSerializer.Deserialize<Session>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid checkpoint.");
            if (loaded.Version != Session.Revision(loaded.Source, loaded.Entry))
                throw new InvalidDataException("Pinned source changed.");
            switch (command)
            {
                case "show" when args.Length == 2:
                    return Describe(loaded, path);
                case "decide" when args.Length == 5 && args[4] is "approved" or "held":
                    await loaded.Decide(args[2], args[3], args[4]);
                    break;
                case "resume" when args.Length == 4:
                    await loaded.Resume(args[2], JsonSerializer.Deserialize<JsonElement>(args[3]));
                    break;
                case "replace" when args.Length == 4:
                    await loaded.Decide(args[2], args[3], "superseded");
                    break;
                case "retry" when args.Length is 2 or 3:
                    await loaded.Retry(args.ElementAtOrDefault(2));
                    break;
                case "cancel" when args.Length == 2:
                    await loaded.Cancel();
                    break;
                default:
                    throw new ArgumentException(Usage);
            }
            Save(path, loaded, true);
            return Describe(loaded, path);
        }
        catch (Exception ex) when (ex is ScriptError or IOException or InvalidDataException or ArgumentException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static object Tree(Node node) => new { id = node.Id, activity = node.Type.Name, children = node.Children.Select(Tree) };
    private static void Print(object value) => Console.WriteLine(JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    private static void Save(string path, Session session, bool replace)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, session);
                output.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static int Describe(Session session, string? path)
    {
        var cp = session.Run;
        var fault = cp.Status == ActorStatus.Faulted ? cp.Output?.Deserialize<ActivityFault>() : null;
        Print(new
        {
            status = cp.Status.ToString(),
            checkpoint = path,
            session.Entry,
            session.Version,
            cp.RunId,
            virtualMilliseconds = cp.Now,
            session.World.PeakChecks,
            retryable = session.Eligible().Select(r => new { r.Frame, platform = r.Text(1) }),
            waits = cp.Waits.Values.Select(w => new { id = w.Id, key = w.Key, stamp = w.Stamp }),
            tasks = cp.Pending.Where(r => !cp.Waits.ContainsKey(r.Frame)).Select(r => new { task = session.TaskId(r), operation = r.Operation, inputs = r.Arguments }),
            result = fault == null ? cp.Output : null,
            error = fault == null ? null : Faults.AsRecord(fault),
            history = cp.History
        });
        return cp.Status == ActorStatus.Faulted ? 1 : 0;
    }
}
