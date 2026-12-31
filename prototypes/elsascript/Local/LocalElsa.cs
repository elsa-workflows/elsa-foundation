using System.Text.Json;
using CShells;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
using Kernel.Foundation.Sqlite;
using Kernel.WorkflowActor;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Elsa.UserTasks;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Elsa.Workflows.Runtime.KernelHost;
using ElsaScript.Hosting;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace ElsaScript.Hosting.Sqlite;

[CShells.Features.ShellFeature("LocalScripts", DependsOn = ["UserTasksRuntime"])]
public sealed class LocalScriptsFeature : CShells.Features.IShellFeature
{
    internal Action<IServiceCollection> Configure { get; set; } = null!;
    public void ConfigureServices(IServiceCollection services) => Configure(services);
}

public sealed record LocalFeature(Type Type, IReadOnlyDictionary<string,object> Settings);

/// <summary>Single local operator. The caller owns the service registrations and the lifetime of the callback.</summary>
public static class LocalElsa
{
    public static async Task RunAsync(string directory, Action<IServiceCollection> configure, Func<IServiceScopeFactory, Task> execute, CancellationToken token = default,
        IReadOnlyList<LocalFeature>? features = null)
    {
        directory = Directory.CreateDirectory(directory).FullName;
        var file = Path.Join(directory, "actor.db");
        // Open the local host's SQLite profile before the shell owns the file. No starts are admitted here.
        var foundation = SqliteEmbeddedFoundation.WithFailedDeliveryRecovery(file, "elsascript-operator", WorkflowActor.ActorType,
            (_, _) => ValueTask.FromResult(false), null);
        await foundation.InstallShippedAsync(token);
        var cancellation = await LocalCancellation.OpenAsync(foundation, token);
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
        features ??= [];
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
                typeof(UserTasksRuntimeFeature).Assembly, typeof(LocalScriptsFeature).Assembly)
            .WithAssemblies(features.Select(f => f.Type.Assembly).Distinct().ToArray())
            .AddShell("default", shell =>
            {
                shell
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
                    .WithFeature<LocalScriptsFeature>(feature =>
                    {
                        feature.Configure = services =>
                        {
                            services.TryAddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(builder.Environment);
                            services.AddSingleton(cancellation);
                            configure(services);
                        };
                    });
                foreach (var feature in features)
                    shell.WithFeature(feature.Type, settings =>
                    {
                        foreach (var (key, value) in feature.Settings) settings.WithSetting(key, value);
                    });
            }));

        await using var app = builder.Build();
        var registry = app.Services.GetRequiredService<IShellRegistry>();
        var shell = await registry.GetOrActivateAsync("default", token);
        try { await execute(shell.ServiceProvider.GetRequiredService<IServiceScopeFactory>()); }
        finally { await registry.DrainAsync(shell); }
    }

    public static async Task<T> InScope<T>(IServiceScopeFactory factory, Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = await factory.CreateAsyncScopeAsync(new PersistenceScope(PersistenceScope.DefaultValue));
        return await action(scope.ServiceProvider);
    }

    public static async Task CancelAsync(IServiceProvider services, string run, CancellationToken token)
    {
        var runs = services.GetRequiredService<KernelRuns>();
        var actor = new ActorRef(run);
        // A newly started owner may still be waiting for the previous SQLite lease.
        // Confirm on the read side. Never repeat an admitted command for the same selection.
        string? submitted = null;
        var attempts = 0;
        for (var i = 0; i < 150; i++)
        {
            var view = (await runs.GetAsync(actor, token)).Run?.View;
            if (view?.Header.Status == ActorStatus.Cancelled) return;
            if (view?.Header.Status != ActorStatus.Running || view.Selection is not { } selection)
                throw new InvalidOperationException("Only a running workflow can be cancelled.");
            if (submitted != selection && attempts < 3)
            {
                var receipt = await services.GetRequiredService<LocalCancellation>().SendAsync(runs.Tenant, actor,
                    new OperatorCommand(selection, ExpectedTarget: actor), token);
                if (receipt.Outcome != AdmissionOutcome.Accepted)
                    throw new InvalidOperationException("Cancellation was refused. Refresh the run and try again.");
                submitted = selection;
                attempts++;
            }
            await Task.Delay(200, token);
        }
        throw new InvalidOperationException("Cancellation has not been confirmed. Refresh the run to check its status.");
    }

    public static async Task DecideAsync(IServiceProvider services, string run, string taskId, bool approve, CancellationToken token)
    {
        var tasks = services.GetRequiredService<IUserTaskOperations>();
        var task = await tasks.GetAsync(taskId, token);
        var runs = services.GetRequiredService<KernelRuns>();
        if ((await runs.GetAsync(new ActorRef(run), token)).Run?.View.Header.Status != ActorStatus.Running)
            throw new InvalidOperationException("This task is not open for the selected run.");
        if (task.WorkflowExecutionId != run || task.Status != UserTaskStatus.Open)
            throw new InvalidOperationException("This task is not open for the selected run.");
        await tasks.CompleteAsync(task.Id, new(task.Revision, Guid.NewGuid().ToString("N"),
            approve ? "Approve" : "Reject", JsonSerializer.SerializeToElement(new { })), token);
    }

    public static async Task<JsonElement> ObserveAsync(IServiceProvider services, string run, string operation, CancellationToken token, string? afterStep = null, string? answered = null)
    {
        var tasks = services.GetRequiredService<IUserTaskOperations>();
        var runs = services.GetRequiredService<KernelRuns>();
        var store = services.GetRequiredService<IWorkflowExecutableStore>();
        if (run.Length != 64 || !run.All(char.IsAsciiHexDigit)) throw new ArgumentException("Expected a run ID.");
        var actor = new ActorRef(run);
        var inboxView = services.GetService<LocalTaskInbox>()?.View ?? "mine";
        while (true)
        {
            if (operation != "show") await Task.Delay(150, token);
            var current = (await runs.GetAsync(actor, token)).Run;
            if (current == null)
            {
                if (operation is not ("start" or "admitted")) throw new InvalidOperationException("Run not found.");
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
            var open = new List<UserTaskRecord>();
            string? cursor = null;
            do
            {
                var inbox = await tasks.ListAsync(inboxView, 100, cursor, cancellationToken: token);
                open.AddRange(inbox.Items.Where(t => t.WorkflowExecutionId == run && t.Status == UserTaskStatus.Open));
                cursor = inbox.Next;
            } while (cursor != null);
            var ended = view.Header.EndedAt;
            if (ended != null) open.Clear();
            var pending = open.Select(t => new { t.Id, t.Title, t.AssigneeId, t.Revision,
                reference = history.FirstOrDefault()?.Step?.Reference }).ToArray();
            var waiting = ended == null && history.GroupBy(e => (e.Step!.Frame, e.Step.Sequence))
                .Any(group => group.Last().Step is { Name: "delay", Phase: "scheduled" });
            var ready = operation switch
            {
                "show" or "cancel" or "admitted" => true,
                "start" => pending.Length > 0 && (afterStep == null ||
                    history.Any(e => e.Step!.Name == afterStep && e.Step.Phase == "completed")),
                "approve" or "reject" => waiting || pending.Any(t => t.Id != answered),
                _ => false
            };
            if (ended == null && !ready) continue;
            var executable = await store.FindAsync(header.Workflow, token) ?? throw new InvalidOperationException("Missing pinned executable.");
            var script = executable.RootActivity.ActivityType == "ElsaScript.Program";
            var payload = script ? executable.RootActivity.Structure!.Payload : default;
            JsonElement? output = null;
            if (ended != null && (await runs.ReadTerminalOutputAsync(actor, ended.Value, true, token))?.Values is { } bytes)
                output = JsonSerializer.Deserialize<JsonElement>(bytes);
            var report = new
            {
                run, parent = view.Header.Parent?.Id, process = Environment.ProcessId, observedAt = DateTimeOffset.UtcNow, header.StartedAt,
                artifact = header.Workflow, definition = header.Definition, version = executable.Identity.ArtifactVersion,
                source = script ? payload.GetProperty("source").GetString() : "",
                origin = script ? "ElsaScript" : "External workflow",
                imports = script ? payload.GetProperty("imports").Deserialize<string[]>() : [],
                dependencies = executable.Dependencies.Select(d => d.ArtifactId),
                status = view.Header.Status.ToString(), header.Suspended, view.Header.Fault,
                task = pending.FirstOrDefault(), tasks = pending,
                waiting, output, history
            };
            return JsonSerializer.SerializeToElement(report, JsonSerializerOptions.Web);
        }
    }
}

// The local profile lets its single trusted operator cancel only the run selected in the shell's tenant.
internal sealed class LocalCancellation
{
    private readonly AsyncLocal<(BoundScope Scope, ActorRef Actor)?> selected = new();
    private IIngress ingress = null!;

    internal static async Task<LocalCancellation> OpenAsync(SqliteEmbeddedFoundation foundation, CancellationToken token)
    {
        var control = new LocalCancellation();
        control.ingress = await foundation.OpenIngressWithOperatorsAsync((scope, target, kind) =>
            kind == Kinds.Terminate && control.selected.Value is { } current &&
            current.Scope.Tenant == scope.Tenant && current.Actor == target, token);
        return control;
    }

    internal async Task<Admission> SendAsync(BoundScope scope, ActorRef actor, OperatorCommand command, CancellationToken token)
    {
        selected.Value = (scope, actor);
        try
        {
            return await ingress.SendAsync(scope, new Target.Ref(actor), Guid.NewGuid().ToString("N"), Kinds.Terminate,
                JsonSerializer.Serialize(command), cancellationToken: token);
        }
        finally { selected.Value = null; }
    }
}
