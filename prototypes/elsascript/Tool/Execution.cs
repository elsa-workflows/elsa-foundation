using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.UserTasks;
using Elsa.Workflows.Runtime.KernelHost;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;
using ElsaScript.Studio;

namespace ElsaScript.Cli;

internal sealed class TextLibrary : IScriptExtension
{
    public void Register(Catalog catalog)
    {
        Add("upper", "Convert to invariant uppercase.", text => text.ToUpperInvariant());
        Add("lower", "Convert to invariant lowercase.", text => text.ToLowerInvariant());
        Add("trim", "Remove leading and trailing whitespace.", text => text.Trim());

        void Add(string name, string help, Func<string,string> map) =>
            catalog.Register(new("Text", name, "1.0.0", new(new("String"), new Shape("String")),
                new(["text"], help, "ElsaScript CLI"), Function: args => JsonValue.Create(map(args[0]!.GetValue<string>()))));
    }
}

internal sealed partial class Execution(Project project, Plugins plugins, Command command, Output output)
{
    private readonly string runtime = Path.Join(project.State, "live");
    public int ExitCode { get; private set; }

    private void Configure(IServiceCollection services, string directory)
    {
        services.AddLocalManagerApproval();
        foreach (var module in plugins.Modules) module.Configure(services, directory);
        foreach (var extension in plugins.Extensions) services.AddSingleton(typeof(IScriptExtension), extension);
        services.UseElsaScript(options => options.AddDirectory(project.Folder).AddExtension<TextLibrary>()
            .ExposeActivities(d => d.Type == CreateUserTask.ActivityType || project.Settings.Activities.Contains(d.Type) ||
                project.Settings.Activities.Length == 0 && plugins.Features.Length > 0 && plugins.ActivityTypes.Contains(d.Type))
            .ExposeWorkflows("default", _ => true));
    }

    public Task OpenAsync(Func<IServiceScopeFactory, Task> action, CancellationToken token) =>
        LocalElsa.RunAsync(runtime, services => Configure(services, runtime), action, token, plugins.Features);

    public async Task ExecuteAsync(IServiceScopeFactory factory, CancellationToken token)
    {
        if (project.Restored)
        {
            await LocalElsa.InScope(factory, async services =>
            {
                var scripts = services.GetRequiredService<ScriptDirectory>();
                var definitions = plugins.Modules.SelectMany(m => m.Publications).ToArray();
                if (definitions.Select(d => d.Id).Distinct().Count() != definitions.Length)
                    throw new InvalidDataException("Multiple project modules publish the same definition.");
                foreach (var publication in definitions) await scripts.PublishAsync(publication, token);
                project.Confirm(command);
                if (command.Name == "restore")
                {
                    var published = definitions.Select(d => d.Id).ToArray();
                    output.Print(new { restored = project.Settings.Packages, features = project.Settings.Features.Keys,
                        published, automatic = command.Has("--remember") },
                        $"Restored {project.Settings.Packages.Count} packages. Enabled {plugins.Features.Length} features. Published {published.Length} project workflows."
                        + (command.Has("--remember") ? " Automatic installation approved for this locked configuration." : ""));
                }
                return true;
            });
            if (command.Name == "restore") return;
        }
        if (command.Name == "studio")
        {
            if (!Directory.Exists(project.Folder)) throw new DirectoryNotFoundException(project.Folder);
            var drafts = Path.Join(project.State, "drafts");
            await LocalElsa.RunAsync(drafts, services => Configure(services, drafts), isolated =>
                ScriptStudio.RunAsync(factory, isolated, id => project.Settings.Inputs.GetValueOrDefault(id) ?? new(),
                    writable: command.Has("--write"), openBrowser: command.Has("--open"), jsonFiles: project.Settings.JsonFiles,
                    token: token, localId: project.LocalId, listening: url => output.Print(new { url }, $"ElsaScript Studio {url}"),
                    singleFile: project.SingleFile, validateHost: project.ValidateSource), token, plugins.Features);
            return;
        }
        ExitCode = await LocalElsa.InScope(factory, services => RunAsync(services, token));
    }

    private string Entry(string source)
    {
        var entries = Script.Declarations(source).Values.ToArray();
        var publicEntries = entries.Where(d => d.Id != null).ToArray();
        var candidates = publicEntries.Length > 0 ? publicEntries : entries;
        return command.Get("--entry") ?? (candidates.Length == 1 ? candidates[0].Name :
            throw new ArgumentException("Choose an entry with --entry NAME: " + string.Join(", ", entries.Select(d => d.Name))));
    }

    private async Task<int> RunAsync(IServiceProvider services, CancellationToken token)
    {
        var scripts = services.GetRequiredService<ScriptDirectory>();
        if (command.Name == "list")
        {
            var rows = new List<JsonElement>();
            await foreach (var (view, _) in services.GetRequiredService<KernelRuns>().ListAsync(null, token))
                rows.Add(await LocalElsa.ObserveAsync(services, view.Header.Ref.Id, "show", token));
            var runs = rows.OrderByDescending(row => row.GetProperty("startedAt").GetDateTimeOffset()).Select(row => new
            {
                run = row.GetProperty("run"), definition = row.GetProperty("definition"), version = row.GetProperty("version"),
                status = row.GetProperty("status"), parent = row.GetProperty("parent"), waiting = row.GetProperty("waiting"),
                tasks = row.GetProperty("tasks").GetArrayLength()
            }).ToArray();
            output.Print(new { runs }, runs.Length == 0 ? "No local runs." :
                string.Join('\n', runs.Select(r => $"{r.run.GetString()![..12]}  {r.definition} v{r.version}  {r.status}  {r.tasks} task(s)")));
            return 0;
        }

        string run;
        if (command.Name is "check" or "run" or "catalog")
        {
            await scripts.LoadWorkflowsAsync(token);
            if (command.Name == "catalog")
            {
                var exports = scripts.Language.Exports.OrderBy(e => e.Identity).Select(e => new { e.Module, e.Name, e.Version, e.Signature }).ToArray();
                output.Print(new { exports, features = project.Settings.Features.Keys, builtins = new[] { "delay" } }, "delay\n" +
                    string.Join('\n', exports.Select(e => $"{e.Module}/{e.Name}@{e.Version}")));
                return 0;
            }
            var path = project.Source(command.Target!);
            var source = await File.ReadAllTextAsync(path, token);
            project.ValidateSource(source);
            var entry = Entry(source);
            var workflow = scripts.CompileLocal(source, entry, project.LocalId(path, entry));
            if (command.Name == "check")
            {
                output.Print(new { valid = true, entry, workflow.Id, workflow.ArtifactId, inputs = workflow.Parameters.Keys },
                    $"Valid · {entry} ({string.Join(", ", workflow.Parameters.Keys)})");
                return 0;
            }
            var inputs = command.Inputs();
            run = await scripts.PublishAndStartAsync(workflow, inputs, token);
            if (!command.Json) Console.Error.WriteLine($"Run {run}");
        }
        else run = await Resolve(services, command.Target!, token);

        if (command.Name == "cancel") await LocalElsa.CancelAsync(services, run, token);
        if (command.Name is "approve" or "reject")
        {
            var current = await LocalElsa.ObserveAsync(services, run, "show", token);
            var tasks = current.GetProperty("tasks").EnumerateArray().ToArray();
            var task = command.Get("--task") ?? (tasks.Length == 1 ? tasks[0].GetProperty("id").GetString()! :
                throw new ArgumentException(tasks.Length == 0 ? "No open approval for this run." : "Select one open task with --task ID."));
            if (!tasks.Any(t => t.GetProperty("id").GetString() == task)) throw new ArgumentException("Task is not open for this run.");
            await LocalElsa.DecideAsync(services, run, task, command.Name == "approve", token);
        }

        var operation = command.Has("--detach") ? "admitted" :
            command.Name is "run" or "wait" or "approve" or "reject" ? "start" : "show";
        while (true)
        {
            var report = await LocalElsa.ObserveAsync(services, run, operation, token);
            var tasks = report.GetProperty("tasks");
            if (!command.Has("--interactive") || tasks.GetArrayLength() == 0)
                return output.Report(command.Name, report);

            var task = tasks[0];
            Console.Error.Write($"{task.GetProperty("title")} · {task.GetProperty("assigneeId")} [approve/reject/later] ");
            var answer = (await Console.In.ReadLineAsync(token))?.Trim().ToLowerInvariant();
            if (answer is not ("approve" or "reject")) return output.Report(command.Name, report);
            await LocalElsa.DecideAsync(services, run, task.GetProperty("id").GetString()!, answer == "approve", token);
        }
    }

    private static async Task<string> Resolve(IServiceProvider services, string prefix, CancellationToken token)
    {
        if (prefix.Length is < 8 or > 64 || !prefix.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Use a full run ID or at least eight hexadecimal characters.");
        string? match = null;
        await foreach (var (view, _) in services.GetRequiredService<KernelRuns>().ListAsync(null, token))
            if (view.Header.Ref.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                if (match != null) throw new ArgumentException("Ambiguous run ID. Use a longer prefix.");
                match = view.Header.Ref.Id;
            }
        return match ?? throw new InvalidOperationException("Run not found in this project.");
    }
}
