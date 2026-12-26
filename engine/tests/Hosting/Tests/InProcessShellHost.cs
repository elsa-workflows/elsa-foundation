using Elsa.Workflows.Engine.Serving;
using System.Reflection;
using System.Text.Json;
using CShells;
using CShells.Configuration;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Events;
using Elsa.Expressions;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Locking.FileSystem;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Serialization.SystemText;
using Elsa.Tasks;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Actors;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>An app that embeds the engine in one shell, without management routes, and only checks its databases when it starts.</summary>
internal static class InProcessShellHost
{
    public const string ShellName = "default";

    internal static readonly Assembly[] Assemblies =
    [
        typeof(WorkflowsRuntimeKernelInProcessHostingFeature).Assembly,
        typeof(WorkflowsRuntimeKernelFeature).Assembly,
        typeof(InProcessShellHost).Assembly,
        typeof(WorkflowsPublishingFeature).Assembly,
        typeof(WorkflowDesignValidationsFeature).Assembly,
        typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly,
        typeof(EventsFeature).Assembly,
        typeof(TasksFeature).Assembly,
        typeof(FileSystemLockingFeature).Assembly,
        typeof(SerializationFeature).Assembly,
        typeof(ExpressionsFeature).Assembly,
        typeof(JintFeature).Assembly
    ];

    /// <param name="directory">The app's content root, which also holds its lock files.</param>
    /// <param name="runtimeProvider">The Runtime store's EF provider.</param>
    /// <param name="runtimeConnection">The Runtime store's connection string.</param>
    /// <param name="addEngine">Adds the engine's hosting feature with its own store.</param>
    /// <param name="configureServices">Adds to the app's own services.</param>
    /// <param name="schema">The host-wide database schema.</param>
    public static WebApplication Build(
        string directory,
        string runtimeProvider,
        string runtimeConnection,
        Action<ShellBuilder> addEngine,
        Action<IServiceCollection>? configureServices = null,
        string? schema = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory });
        builder.Configuration[EfSchema.ConfigurationKey] = schema;
        builder.Services.Configure<EfMigrateOptions>(options => options.Policy = EfMigratePolicy.Validate);
        configureServices?.Invoke(builder.Services);
        builder.Services.AddCShells(shells => shells
            .WithAssemblies(Assemblies)
            .AddShell(ShellName, shell =>
            {
                addEngine(shell);
                shell
                    .WithFeature<RuntimeArtifactsEntityFrameworkCoreFeature>(feature =>
                    {
                        feature.Provider = runtimeProvider;
                        feature.ConnectionString = runtimeConnection;
                        // The existing EF store resolves its recovery codec during startup, even without HTTP.
                        feature.RecoveryContinuationSigningKey = new string('r', 32);
                    })
                    .WithFeature<RuntimePublicationEntityFrameworkCoreFeature>()
                    .WithFeature<FileSystemLockingFeature>(feature => feature.LocksFolderPath = Path.Join(directory, "locks"))
                    .WithFeature<SerializationFeature>()
                    .WithFeature<ExpressionsFeature>();
            }));
        return builder.Build();
    }

    /// <summary>Publishes a workflow whose output is <c>message: in-process</c> and returns the artifact to start.</summary>
    public static async Task<string> PublishAsync(IShell shell, CancellationToken token)
    {
        await using var scope = await OpenScopeAsync(shell);
        var services = scope.ServiceProvider;
        var executable = Executable(SetOutput("fixed-output", "message", Literal("value", "in-process", "String")));
        await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
        var identity = executable.Identity;
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("fixture", identity.ArtifactId, "definition", identity.DefinitionId,
            identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion,
            now, now, WorkflowExecutableReferenceScope.Published);
        var prepared = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
            new(executable, source, "default", "fixture-activation", WorkflowActivationSource.Publishing, 0), token);
        Assert.True(prepared.Succeeded, prepared.Diagnostic);
        return identity.ArtifactId;
    }

    /// <summary>Runs the workflow of <see cref="PublishAsync"/> to its end and checks its output.</summary>
    public static async Task RunAsync(IShell shell, string artifactId, CancellationToken token)
    {
        await using var scope = await OpenScopeAsync(shell);
        var services = scope.ServiceProvider;
        var receipt = await services.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(
            new(artifactId, "fixture", runKind: WorkflowRunKind.PublishedRun,
                provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference), cancellationToken: token);
        Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, receipt.CommandDispatch.Status);
        var runs = services.GetRequiredService<KernelRuns>();
        var actor = new ActorRef(receipt.WorkflowExecutionId);
        ActorHeader? ended;
        while ((ended = (await runs.GetAsync(actor, token)).Run?.View.Header)?.EndedAt is null)
            await Task.Delay(TimeSpan.FromMilliseconds(50), token);

        Assert.Equal(ActorStatus.Finished, ended.Status);
        var output = await runs.ReadTerminalOutputAsync(actor, ended.EndedAt!.Value, includeValues: true, token);
        using var result = JsonDocument.Parse(Assert.IsType<byte[]>(output?.Values));
        Assert.Equal("in-process", result.RootElement.GetProperty("message").GetString());
    }

    private static ValueTask<AsyncServiceScope> OpenScopeAsync(IShell shell) =>
        shell.ServiceProvider.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(new PersistenceScope(PersistenceScope.DefaultValue));
}
