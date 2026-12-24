using CShells.Lifecycle;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.EntityFramework.HostMigration;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>An embedded app that applies its own migrations (#2570), as its deployment runs it: migrate first, then start and only check.</summary>
public sealed partial class KernelPublishedExecuteTests
{
    private const int AppReplicas = 4;

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostgreSql_replicas_that_migrate_at_once_then_start_at_once_as_a_user_that_may_not_change_the_schema(bool oneDatabase)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        var user = $"elsa_app_{Guid.NewGuid():N}";
        var password = Guid.NewGuid().ToString("N");
        var maintenance = Environment.GetEnvironmentVariable(SharedDatabase)!;
        var directory = Directory.CreateTempSubdirectory("elsa-app-migrations-");
        await SharedPostgresDatabase.ExecuteAsync(maintenance, $"CREATE ROLE {user} LOGIN PASSWORD '{password}'", token);
        try
        {
            await using var engine = await SharedPostgresDatabase.CreateAsync("app_engine", token);
            await using var runtime = await SharedPostgresDatabase.CreateAsync("app_runtime", token);
            string As(string connection) => new Npgsql.NpgsqlConnectionStringBuilder(connection) { Username = user, Password = password }.ToString();
            WebApplication BuildReplica(Func<string, string> connect) => InProcessShellHost.Build(directory.FullName, "PostgreSql",
                connect(runtime.ConnectionString),
                shell => shell.WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature =>
                {
                    feature.Provider = "PostgreSql";
                    feature.PostgresConnectionString = oneDatabase ? null : connect(engine.ConnectionString);
                }),
                services => services.AddElsaMigrations());

            await using (var unmigrated = BuildReplica(As))
            {
                var refusal = await Assert.ThrowsAsync<EfPendingMigrationsException>(() => ActivateAsync(unmigrated, token));
                Assert.Contains(nameof(ElsaMigrationHostExtensions.MigrateElsaAsync), refusal.Message, StringComparison.Ordinal);
                var denied = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => unmigrated.MigrateElsaAsync(token));
                Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            }

            await UseReplicasAsync(() => BuildReplica(connection => connection), async replicas =>
            {
                await Task.WhenAll(replicas.Select(replica => Task.Run(() => replica.MigrateElsaAsync(token), token)));
                Assert.All(replicas, replica => Assert.Empty(replica.Services.GetRequiredService<IShellRegistry>().GetActiveShells()));
            });

            foreach (var database in new[] { engine, runtime })
                await database.GrantDataAccessAsync(user, token);

            string artifact;
            await using (var publisher = BuildReplica(As))
            {
                var shell = await ActivateAsync(publisher, token);
                artifact = await InProcessShellHost.PublishAsync(shell, token);
                await DrainAsync(publisher, shell, token);
            }

            await UseReplicasAsync(() => BuildReplica(As), async replicas =>
            {
                var shells = await Task.WhenAll(replicas.Select(replica => Task.Run(() => ActivateAsync(replica, token), token)));
                await Task.WhenAll(shells.Select(shell => InProcessShellHost.RunAsync(shell, artifact, token)));
                foreach (var (replica, shell) in replicas.Zip(shells))
                    await DrainAsync(replica, shell, token);
            });
        }
        finally
        {
            await SharedPostgresDatabase.ExecuteAsync(maintenance, $"DROP ROLE {user}", CancellationToken.None);
            directory.Delete(recursive: true);
        }
    }

    /// <summary>The app keeps its own tables in the default schema, so none of Elsa's may land there, the engine's included (#7187).</summary>
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostgreSql_an_app_keeps_every_Elsa_table_in_the_configured_schema(bool oneConnection)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        var directory = Directory.CreateTempSubdirectory("elsa-app-schema-");
        try
        {
            await using var database = await SharedPostgresDatabase.CreateAsync("app_schema", token);
            WebApplication BuildApp() => InProcessShellHost.Build(directory.FullName, "PostgreSql", database.ConnectionString,
                shell => shell.WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature =>
                {
                    feature.Provider = "PostgreSql";
                    feature.PostgresConnectionString = oneConnection ? null : database.ConnectionString + ";Application Name=engine;Search Path=public";
                }),
                services => services.AddElsaMigrations(), schema: "Elsa");

            for (var run = 0; run < 2; run++)
            {
                await using (var migration = BuildApp())
                    await migration.MigrateElsaAsync(token);
                await using var app = BuildApp();
                var shell = await ActivateAsync(app, token);
                Assert.Equal(oneConnection, shell.ServiceProvider.GetRequiredService<KernelShellStorage>().AtomicAdmission);
                await InProcessShellHost.RunAsync(shell, await InProcessShellHost.PublishAsync(shell, token), token);
                await DrainAsync(app, shell, token);
            }

            await SharedPostgresDatabase.ExecuteAsync(database.ConnectionString, """
                SELECT 1 FROM "Elsa"."KernelStoreVersions";
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM pg_tables WHERE schemaname = 'public') THEN RAISE EXCEPTION 'Elsa has a table in the default schema.'; END IF;
                END $$;
                """, token);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static Task<IShell> ActivateAsync(WebApplication app, CancellationToken token) =>
        app.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync(InProcessShellHost.ShellName, token);

    private static async Task DrainAsync(WebApplication app, IShell shell, CancellationToken token)
    {
        var drain = await app.Services.GetRequiredService<IShellRegistry>().DrainAsync(shell, token);
        await drain.WaitAsync(token);
    }

    private static async Task UseReplicasAsync(Func<WebApplication> build, Func<IReadOnlyList<WebApplication>, Task> use)
    {
        var replicas = Enumerable.Range(0, AppReplicas).Select(_ => build()).ToArray();
        try { await use(replicas); }
        finally
        {
            foreach (var replica in replicas)
                await replica.DisposeAsync();
        }
    }
}
