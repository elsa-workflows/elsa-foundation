using Elsa.Activities.Design.Api.Contracts;
using System.Text.Json;
using CShells.Lifecycle;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Migration.Host;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Migration.Cli;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa3.Migration.Tests.Support;

/// <summary>
/// The migration host's committed composition, built in process through <c>MigrationHost.CreateBuilder</c> and
/// <c>MigrationHost.Build</c> (spec 1236 R-5) with its JSON workflow and activity reconciliation settings pointed at a
/// <c>migrated/</c> folder, and its default shell activated, which reconciles and publishes that folder (spec 1237 T024).
/// The app itself is never started, so no server listens. The content root holds copies of the host's committed settings
/// files; the database, the lock folder and the migrated paths are command-line overrides, the highest source.
/// </summary>
internal sealed class MigratedHostRun : IAsyncDisposable
{
    private const string Features = "CShells:Shells:default:Features";

    private readonly WebApplication _app;
    private readonly string _root;

    private MigratedHostRun(WebApplication app, IShell shell, string root)
    {
        _app = app;
        Shell = shell;
        _root = root;
    }

    public IShell Shell { get; }

    /// <summary>Composes the host on <paramref name="migratedFolder"/> and activates its default shell.</summary>
    public static async Task<MigratedHostRun> StartAsync(string migratedFolder)
    {
        var root = Path.Combine(Path.GetTempPath(), "elsa3-migration-tests", "host-" + Guid.NewGuid().ToString("N"));
        var content = Path.Combine(root, "content");
        Directory.CreateDirectory(content);
        var hostFolder = CliHostWiring.Create().SettingsFolder;
        foreach (var file in new[] { "appsettings.json", "appsettings.Development.json", "shells.json" })
            File.Copy(Path.Combine(hostFolder, file), Path.Combine(content, file));

        var settings = new Dictionary<string, string>
        {
            [$"{Features}:JsonWorkflowReconciliation:Options:FolderPath"] = Path.Combine(migratedFolder, "workflows"),
            [$"{Features}:JsonActivityReconciliation:Options:FilePath"] = Path.Combine(migratedFolder, "activities", "activities.json"),
            ["ConnectionStrings:Elsa"] = $"Data Source={Path.Combine(root, "data", "elsa.db")}",
            [$"{Features}:FileSystemDistributedLocking:LocksFolderPath"] = Path.Combine(root, "locks")
        };
        var args = new List<string> { "--environment=Development", $"--contentRoot={content}" };
        args.AddRange(settings.Select(setting => $"--{setting.Key}={setting.Value}"));

        WebApplication? app = null;
        try
        {
            var builder = MigrationHost.CreateBuilder([.. args]);
            builder.Services.AddSingleton<IRuntimeDurableValueStorageDriver, BlobStorageDriver>();
            builder.Services.AddSingleton<IActivityAuthoringContextAsync, ContentReader>();
            app = MigrationHost.Build(builder);
            var shell = await app.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync(MigrationHost.DefaultShell, CancellationToken.None);
            return new MigratedHostRun(app, shell, root);
        }
        catch
        {
            if (app is not null)
            {
                await DrainAsync(app);
                await app.DisposeAsync();
            }
            Delete(root);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await DrainAsync(_app);
            await _app.DisposeAsync();
        }
        finally
        {
            Delete(_root);
        }
    }

    /// <summary>The port of the export's custom Elsa 3 storage driver, without which this host refuses <c>session-cleanup</c>.</summary>
    private sealed class BlobStorageDriver : IRuntimeDurableValueStorageDriver
    {
        public string DriverKey => "Acme.Storage.BlobStorageDriver";

        public ValueTask<JsonElement> EncodeAsync(JsonElement value, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<JsonElement> DecodeAsync(JsonElement encoding, RuntimeStoredValueContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>How long one shell gets to drain, as the migration tool allows (MigrationComposition.ShellStopBudget).</summary>
    private static readonly TimeSpan ShellStopBudget = TimeSpan.FromSeconds(45);

    /// <summary>
    /// Stops what the shells run (#6799), best effort. The app is never started, so disposing it stops nothing: the engine
    /// runtime, its periodic workers and the EF backfill loops stop when the shell is drained, through its terminators.
    /// Without this each test left a running runtime behind, with its database files open. A drain that fails or overruns
    /// its budget must not hide the test's own outcome, nor keep the app from being disposed.
    /// </summary>
    private static async Task DrainAsync(WebApplication app)
    {
        try
        {
            var registry = app.Services.GetRequiredService<IShellRegistry>();
            foreach (var shell in registry.GetActiveShells().ToArray())
            {
                var drain = await registry.DrainAsync(shell).WaitAsync(ShellStopBudget);
                await drain.WaitAsync().WaitAsync(ShellStopBudget);
            }
        }
        catch (Exception)
        {
        }
    }

    private static void Delete(string root)
    {
        // The pools of this folder's own databases only (#2185): a process-wide clear can close another test's connection.
        if (Directory.Exists(root))
            foreach (var database in Directory.EnumerateFiles(root, "*.db", SearchOption.AllDirectories))
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(new($"Data Source={database}"));
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>A reader without a tenant that may see the content of every activity; no request signs in to this host.</summary>
internal sealed class ContentReader : IActivityAuthoringContextAsync
{
    public string? TenantId => null;
    public string ActorId => "reader";
    public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult("profile");
    public ValueTask<bool> CanAuthorProviderAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    public ValueTask<bool> CanReadProviderPayloadAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    public ValueTask<bool> CanManageActivityDefinitionsAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
}
