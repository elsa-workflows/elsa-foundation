using Elsa.Workflows.Engine.Model.Checks;
using System.Diagnostics;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Elsa.Workflows.Engine.Contracts;
using WorkflowActorType = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;

namespace Elsa.Workbench.Qualification;

/// <summary>Checks that drive the built Workbench as a separate process, over its HTTP API.</summary>
internal static partial class WorkbenchChecks
{
    private sealed class WorkbenchOutput
    {
        internal readonly TaskCompletionSource<string> Listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal async Task ReadAsync(TextReader reader)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                const string listening = "Now listening on: ";
                var offset = line.IndexOf(listening, StringComparison.Ordinal);
                if (offset >= 0)
                    Listening.TrySetResult(line[(offset + listening.Length)..]);
            }
        }
    }

    private sealed class WorkbenchProcess(Process process, Task<string> log) : IDisposable
    {
        private readonly WorkbenchOutput output = new();
        private Task? stdout;

        internal int Id => process.Id;
        internal static WorkbenchProcess Start(string executable, DirectoryInfo workspace, string? sqlitePath,
            TimeSpan? requestTimeout = null, IReadOnlyDictionary<string, string>? engineSettings = null)
        {
            const string features = "CShells__Shells__default__Features__";
            const string engine = features + "WorkflowsRuntimeHosting__";
            var settings = new Dictionary<string, string>();
            if (sqlitePath is not null)
            {
                settings[engine + "SqlitePath"] = sqlitePath;
            }
            else
            {
                var actor = PostgresDatabase("ENGINE_WORKBENCH_ACTOR_POSTGRES");
                var runtime = PostgresDatabase("ENGINE_WORKBENCH_RUNTIME_POSTGRES");
                Require((actor.Host, actor.Port, actor.Database) != (runtime.Host, runtime.Port, runtime.Database),
                    "the Workbench check requires distinct disposable Actor and workflow-control databases");
                settings[engine + "Provider"] = "PostgreSql";
                settings[engine + "ConnectionString"] = actor.ConnectionString;
                foreach (var feature in new[]
                {
                    "ActivitiesDesignEntityFrameworkCore", "WorkflowsDesignEntityFrameworkCore", "WorkflowsPublishingEntityFrameworkCore",
                    "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence", "WorkflowsRuntimeTestScopeEntityFrameworkCorePersistence"
                })
                {
                    settings[features + feature + "__Provider"] = "PostgreSql";
                    settings[features + feature + "__ConnectionString"] = runtime.ConnectionString;
                }
            }

            if (engineSettings is not null)
                foreach (var (name, value) in engineSettings) settings[engine + name] = value;
            if (requestTimeout is { } timeout)
                settings[features + "ActivitiesHttp__SyncRequestTimeout"] = timeout.ToString("c");

            return Launch(executable, workspace, settings);
        }

        internal static async Task CheckPostgresStoresAsync(string publishedActor, string testActor, CancellationToken token)
        {
            var actorDatabase = PostgresDatabase("ENGINE_WORKBENCH_ACTOR_POSTGRES");
            var options = new DbContextOptionsBuilder<EngineDb>().UseServer(actorDatabase.ConnectionString).Options;
            var published = EmbeddedTenant.Bind("default");
            var test = EmbeddedTenant.Isolate(published, "workflow-test-run");
            EngineDb Open() => PostgresPreviewHosting.CreateShippedContext(options, WorkflowActorType.ActorType, publisherScope: published);
            var reads = await Elsa.Workflows.Engine.Model.Checks.ProductStore.OpenReadsAsync(new EfStore(Open, postgres: true), Open, token);
            Require(await reads.GetAsync(published, new(publishedActor), token) is { Header.Status: Contract.ActorStatus.Finished } &&
                    await reads.GetAsync(test, new(testActor), token) is { Header.Status: Contract.ActorStatus.Finished },
                "the configured PostgreSQL Actor database contains both exact completed hosted workflow executions.");

            await using var runtime = new NpgsqlConnection(PostgresDatabase("ENGINE_WORKBENCH_RUNTIME_POSTGRES").ConnectionString);
            await runtime.OpenAsync(token);
            await using var migrations = new NpgsqlCommand("""SELECT EXISTS (SELECT 1 FROM "__EFMigrationsHistory_ElsaRuntime")""", runtime);
            Require(await migrations.ExecuteScalarAsync(token) is true,
                "the independently configured PostgreSQL Runtime database has the applied Runtime EF migrations.");
        }

        private static NpgsqlConnectionStringBuilder PostgresDatabase(string key)
        {
            var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(key) ?? "");
            if (string.IsNullOrWhiteSpace(connection.Host) || string.IsNullOrWhiteSpace(connection.Database))
                throw new InvalidOperationException($"{key} must name a disposable PostgreSQL database.");
            return connection;
        }

        private static WorkbenchProcess Launch(string executable, DirectoryInfo workspace, IReadOnlyDictionary<string, string> settings)
        {
            var binary = Path.GetFullPath(executable);
            var source = Path.GetDirectoryName(binary)!;
            foreach (var file in new[] { "appsettings.json", "appsettings.Development.json", "shells.json", "shells.Development.json" })
                if (File.Exists(Path.Combine(source, file)) && !File.Exists(Path.Combine(workspace.FullName, file)))
                    File.Copy(Path.Combine(source, file), Path.Combine(workspace.FullName, file));
            workspace.CreateSubdirectory("packages");
            var start = new ProcessStartInfo(binary)
            {
                WorkingDirectory = workspace.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var argument in new[] { "--contentRoot", workspace.FullName, "--urls", "http://127.0.0.1:0" })
                start.ArgumentList.Add(argument);
            // Workbench reads database and module configuration from its environment at startup.
            start.Environment.Clear();
            foreach (var name in new[] { "HOME", "USERPROFILE", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "DOTNET_CLI_HOME", "TMPDIR" })
                start.Environment[name] = workspace.FullName;
            start.Environment["DOTNET_ROOT"] = Path.GetFullPath(Path.Combine(
                System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
            start.Environment["DOTNET_ENVIRONMENT"] = "Development";
            start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            start.Environment["Nuplane__Setup__StateFilePath"] = Path.Combine(workspace.FullName, ".nuplane", "store-state.json");
            start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
            foreach (var (key, value) in settings)
                start.Environment[key] = value;
            var process = Process.Start(start) ?? throw new InvalidOperationException("Workbench did not start.");
            return new WorkbenchProcess(process, process.StandardError.ReadToEndAsync());
        }

        internal Task<string> ListeningAsync(CancellationToken token) => WaitForOutputAsync(output.Listening.Task, "listening", token);

        internal async Task WaitReadyAsync(CancellationToken token)
        {
            // Kestrel emits this after hosted services have finished starting. The owner can enter a recovered job first.
            var address = await WaitForOutputAsync(output.Listening.Task, "listening", token);
            using var client = new HttpClient();
            using var response = await client.GetAsync(address, token);
            Require(response.IsSuccessStatusCode, "the normal Workbench root responds");
        }

        private async Task<T> WaitForOutputAsync<T>(Task<T> signal, string expected, CancellationToken token)
        {
            var read = stdout ??= output.ReadAsync(process.StandardOutput);
            await Task.WhenAny(signal, read).WaitAsync(token);
            if (signal.IsCompletedSuccessfully) return signal.Result;
            await read;
            throw new InvalidOperationException($"Workbench exited before {expected}. {await log.WaitAsync(token)}");
        }

        internal async Task CrashAsync(CancellationToken token)
        {
            Require(!process.HasExited, "the entered Workbench process is still running before abrupt exit");
            process.Kill();
            await process.WaitForExitAsync(token);
            if (stdout is not null) await stdout.WaitAsync(token);
            Require(process.ExitCode != 0, "the entered owner exited abruptly");
        }

        /// <summary>The exit code and standard error of a Workbench that ends on its own.</summary>
        internal async Task<(int ExitCode, string Error)> WaitForExitAsync(CancellationToken token)
        {
            var read = stdout ??= output.ReadAsync(process.StandardOutput);
            await process.WaitForExitAsync(token);
            await read.WaitAsync(token);
            return (process.ExitCode, await log.WaitAsync(token));
        }

        internal async Task StopAsync()
        {
            if (!process.HasExited)
            {
                using var terminate = Process.Start("kill", ["-TERM", process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)])
                    ?? throw new InvalidOperationException("Could not request Workbench shutdown.");
                await terminate.WaitForExitAsync();
            }
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await process.WaitForExitAsync(deadline.Token);
            if (stdout is not null) await stdout.WaitAsync(deadline.Token);
            Require(process.ExitCode == 0, $"Workbench exited cleanly (exit {process.ExitCode})");
        }

        public void Dispose()
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            process.Dispose();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"ok {message}");
    }
}
