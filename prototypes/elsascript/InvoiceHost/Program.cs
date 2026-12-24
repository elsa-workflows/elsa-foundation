using System.Text.Json;
using CShells;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Events;
using Elsa.Expressions;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Locking.FileSystem;
using Elsa.Persistence.EntityFramework;
using Elsa.Serialization.SystemText;
using Elsa.Tasks;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Kernel.Foundation.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Elsa.UserTasks;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Elsa.Workflows.Runtime.KernelHost;
using ElsaScript.Hosting;
using ElsaScript.Invoices;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

try
{
    await ExecuteAsync(args);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static async Task ExecuteAsync(string[] args)
{
    if (args.Length < 3 || args[0] switch
        {
            "start" => args.Length > 4,
            "show" or "wait" => args.Length != 3,
            "approve" or "reject" => args.Length != 4,
            _ => true
        })
        throw new ArgumentException("start STATE DIRECTORY [invoice] | show STATE RUN | approve|reject STATE RUN TASK | wait STATE RUN");
    var directory = Directory.CreateDirectory(args[1]).FullName;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    var token = timeout.Token;
    var connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Join(directory, "runtime.db") }.ToString();
    var key = Path.Join(directory, "recovery.key");
    if (!File.Exists(key))
    {
        using var output = new FileStream(key, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(key, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using var writer = new StreamWriter(output);
        writer.Write(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }
    var settings = new ServiceCollection().AddLogging();
    new RuntimeArtifactsEntityFrameworkCoreFeature { ConnectionString = connection }.ConfigureServices(settings);
    await using (var preparer = settings.BuildServiceProvider())
    await using (var migration = preparer.CreateAsyncScope())
        await migration.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory });
    builder.Logging.SetMinimumLevel(LogLevel.Warning).AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Warning);
    builder.Services.Configure<EfMigrateOptions>(options => options.Policy = EfMigratePolicy.Validate);
    builder.Services.AddCShells(shells => shells
        .WithAssemblies(
            typeof(WorkflowsRuntimeKernelInProcessHostingFeature).Assembly,
            typeof(WorkflowsRuntimeKernelFeature).Assembly,
            typeof(WorkflowsPublishingFeature).Assembly,
            typeof(WorkflowDesignValidationsFeature).Assembly,
            typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly,
            typeof(EventsFeature).Assembly, typeof(TasksFeature).Assembly,
            typeof(FileSystemLockingFeature).Assembly, typeof(SerializationFeature).Assembly,
            typeof(ExpressionsFeature).Assembly, typeof(JintFeature).Assembly,
            typeof(UserTasksRuntimeFeature).Assembly, typeof(InvoiceFeature).Assembly)
        .AddShell("default", shell => shell
            .WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature => feature.SqlitePath = Path.Join(directory, "actor.db"))
            .WithFeature<RuntimeArtifactsEntityFrameworkCoreFeature>(feature =>
            {
                feature.ConnectionString = connection;
                feature.RecoveryContinuationSigningKey = File.ReadAllText(key);
            })
            .WithFeature<RuntimePublicationEntityFrameworkCoreFeature>()
            .WithFeature<FileSystemLockingFeature>(feature => feature.LocksFolderPath = Path.Join(directory, "locks"))
            .WithFeature<SerializationFeature>()
            .WithFeature<ExpressionsFeature>()
            .WithFeature<InvoiceFeature>(feature => feature.Ledger = Path.Join(directory, "gateway.db"))));

    await using var app = builder.Build();
    var registry = app.Services.GetRequiredService<IShellRegistry>();
    var shell = await registry.GetOrActivateAsync("default", token);
    try
    {
        await using var scope = await shell.ServiceProvider.GetRequiredService<IServiceScopeFactory>()
            .CreateAsyncScopeAsync(new PersistenceScope(PersistenceScope.DefaultValue));
        var services = scope.ServiceProvider;
        var scripts = services.GetRequiredService<ScriptDirectory>();
        var tasks = services.GetRequiredService<IUserTaskOperations>();
        var runs = services.GetRequiredService<KernelRuns>();
        var store = services.GetRequiredService<IWorkflowExecutableStore>();
        string run;
        if (args[0] == "start")
        {
            var script = scripts.Discover(args[2])["invoice.delivery"];
            await scripts.PublishAsync(script, token);
            var invoice = new JsonObject { ["id"] = args.ElementAtOrDefault(3) ?? "INV-1042" };
            run = await scripts.StartAsync(script, new JsonObject { ["invoice"] = invoice }, token);
            Console.Error.WriteLine("Run " + run);
        }
        else run = args[2];
        if (args[0] is "approve" or "reject")
        {
            var task = await tasks.GetAsync(args[3], token);
            if (task.WorkflowExecutionId != run || task.Status != UserTaskStatus.Open)
                throw new InvalidOperationException("This task is not open for the selected run.");
            await tasks.CompleteAsync(task.Id, new(task.Revision, Guid.NewGuid().ToString("N"),
                args[0] == "approve" ? "Approve" : "Reject", JsonSerializer.SerializeToElement(new { })), token);
        }

        if (run.Length != 64 || !run.All(char.IsAsciiHexDigit)) throw new ArgumentException("Expected a run ID.");
        var actor = new ActorRef(run);
        while (true)
        {
            await Task.Delay(150, token);
            var current = (await runs.GetAsync(actor, token)).Run;
            if (current == null)
            {
                if (args[0] != "start") throw new InvalidOperationException("Run not found.");
                continue;
            }
            var (view, header) = current.Value;
            var entries = new List<JournalEntry>();
            PageToken? next = null;
            do
            {
                var page = await runs.TailAsync(actor, next, token);
                entries.AddRange(page.Items);
                next = page.Next;
            } while (next != null);
            var history = entries.Select(e => new { e.Revision, Step = ScriptEvent.Read(e.Entry) }).Where(e => e.Step != null).ToArray();
            UserTaskRecord? task = null;
            string? cursor = null;
            do
            {
                var inbox = await tasks.ListAsync("mine", 100, cursor, cancellationToken: token);
                task = inbox.Items.FirstOrDefault(t => t.WorkflowExecutionId == run && t.Status == UserTaskStatus.Open);
                cursor = inbox.Next;
            } while (task == null && cursor != null);
            var ended = view.Header.EndedAt;
            var waiting = ended == null && history.LastOrDefault()?.Step is { Name: "delay", Phase: "scheduled" };
            if (ended == null && !(args[0] == "show" || (args[0] == "start" && task != null) || (args[0] == "approve" && waiting))) continue;
            var executable = await store.FindAsync(header.Workflow, token) ?? throw new InvalidOperationException("Missing pinned executable.");
            var payload = executable.RootActivity.Structure!.Payload;
            JsonElement? output = null;
            if (ended != null && (await runs.ReadTerminalOutputAsync(actor, ended.Value, true, token))?.Values is { } bytes)
                output = JsonSerializer.Deserialize<JsonElement>(bytes);
            var report = new
            {
                run, process = Environment.ProcessId, observedAt = DateTimeOffset.UtcNow, header.StartedAt,
                artifact = header.Workflow, definition = header.Definition, version = executable.Identity.ArtifactVersion,
                source = payload.GetProperty("source"), imports = payload.GetProperty("imports"),
                status = view.Header.Status.ToString(), header.Suspended, view.Header.Fault,
                task = task == null ? null : new { task.Id, task.Title, task.AssigneeId, task.Revision },
                waiting, output, history
            };
            var json = JsonSerializer.Serialize(report, JsonSerializerOptions.Web);
            var target = Path.Join(Directory.CreateDirectory(Path.Join(directory, "inspect")).FullName, run + ".json");
            File.WriteAllText(target + ".tmp", json);
            File.Move(target + ".tmp", target, true);
            Console.WriteLine(json);
            break;
        }
    }
    finally
    {
        await registry.DrainAsync(shell);
    }
}
