using Azure.Core;
using Elsa.Hosting.Tests;
using Elsa.Persistence.AzureIdentity;
using Elsa.Primitives.Exceptions;
using Microsoft.Data.SqlClient;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.Hosting.ProviderTests;

/// <summary>
/// Apps that sign in with an Azure identity. The PostgreSQL here can't check a real access token, so the token is the current
/// password of the role: a new token refuses the old one, as an expired token would be.
/// </summary>
[Collection(nameof(ChangingWorkflow))]
public sealed class AzureDatabaseIdentityTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public Task InitializeAsync() => _database.StartAsync();

    public Task DisposeAsync() => _database.DisposeAsync().AsTask();

    [Fact]
    public async Task Apps_without_a_password_keep_running_workflows_when_tokens_are_renewed_or_fail_for_a_while()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var migrator = new StandInCredential("migrator-token");
        var app = new StandInCredential("first-token");
        // The identity that runs the app can't change tables. Another one applies the migrations.
        await ExecuteAsync($"""
            CREATE ROLE elsa_migrator LOGIN PASSWORD '{migrator.Token}';
            CREATE ROLE elsa_app LOGIN PASSWORD '{app.Token}';
            """);
        await ExecuteAsync("CREATE DATABASE elsa OWNER elsa_migrator");
        await ExecuteAsync("""
            GRANT USAGE ON SCHEMA public TO elsa_app;
            ALTER DEFAULT PRIVILEGES FOR ROLE elsa_migrator GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO elsa_app;
            ALTER DEFAULT PRIVILEGES FOR ROLE elsa_migrator GRANT USAGE, SELECT ON SEQUENCES TO elsa_app;
            """, "elsa");
        await using (var migrating = CreateApp("elsa_migrator", migrator))
            await migrating.MigrateElsaAsync(token);
        ChangingWorkflow.Answer = "old";
        await using var first = CreateApp("elsa_app", app);
        await using var second = CreateApp("elsa_app", app);
        await Task.WhenAll(first.StartAsync(token), second.StartAsync(token));
        await RunOnBothAsync();

        var listeners = await CountListenersAsync();
        Assert.NotEqual(0, listeners);

        // The next token: every session is cut, and a new one can't sign in with the first token.
        app.Token = "second-token";
        await ExecuteAsync("ALTER ROLE elsa_app PASSWORD 'second-token'");
        await EndSessionsAsync();
        await UntilAsync(RunOnBothAsync);
        // No token at all, for longer than the pause of the loops that work in the background.
        app.Token = null;
        await EndSessionsAsync();
        await Task.Delay(TimeSpan.FromSeconds(5), token);
        var failure = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(first));
        Assert.True(DatabaseFailures.IsTemporary(failure), failure.ToString());

        app.Token = "second-token";
        await UntilAsync(RunOnBothAsync);
        // The sessions that wake the other app stay open outside the pool, so they have to come back by themselves.
        await UntilAsync(async () => Assert.True(await CountListenersAsync() >= listeners));
        // So does the loop that looks for what other hosts publish.
        ChangingWorkflow.Answer = "new";
        await using var newRelease = CreateApp("elsa_app", app);
        await newRelease.StartAsync(token);
        await UntilAsync(async () => Assert.Equal("new",
            (await first.Runner.RunAsync<ChangingWorkflow, OrderRequest, string>(new("A-1", 1), cancellationToken: token)).Output));

        async Task RunOnBothAsync()
        {
            await RunAsync(first);
            await RunAsync(second);
        }

        async Task RunAsync(TestApp host)
        {
            var run = await host.Runner.RunAsync<OrderWorkflow, OrderRequest, OrderResult>(new("A-1", 3), cancellationToken: token);
            Assert.Equal(new OrderResult("A-1", 30m), run.Output);
        }

        async Task UntilAsync(Func<Task> check)
        {
            while (true)
            {
                try
                {
                    await check();
                    return;
                }
                catch (Exception) when (!token.IsCancellationRequested) { await Task.Delay(250, token); }
            }
        }
    }

    [Fact]
    public async Task A_connection_string_with_a_password_does_not_ask_for_a_token()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await using var app = new TestApp(elsa => elsa.UsePostgreSql(_database.GetConnectionString()).AddWorkflow<ChangingWorkflow>(),
            services => services.AddAzureDatabaseIdentity(new StandInCredential(token: null)));

        await app.MigrateElsaAsync(deadline.Token);
    }

    [Theory]
    [InlineData(SqlAuthenticationMethod.ActiveDirectoryWorkloadIdentity)]
    [InlineData(SqlAuthenticationMethod.ActiveDirectoryManagedIdentity)]
    [InlineData(SqlAuthenticationMethod.ActiveDirectoryDefault)]
    public void The_SQL_Server_driver_finds_how_to_sign_in_with_an_Azure_identity(SqlAuthenticationMethod method) =>
        Assert.NotNull(SqlAuthenticationProvider.GetProvider(method));

    private TestApp CreateApp(string role, StandInCredential credential)
    {
        var connection = new NpgsqlConnectionStringBuilder(_database.GetConnectionString()) { Database = "elsa", Username = role, Password = null };
        return new(elsa => elsa.UsePostgreSql(connection.ConnectionString).AddActivity<PriceOrder>().AddWorkflow<OrderWorkflow>().AddWorkflow<ChangingWorkflow>(),
            services => services.AddAzureDatabaseIdentity(credential));
    }

    private Task EndSessionsAsync() => ExecuteAsync("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE usename = 'elsa_app'");

    private async Task<long> CountListenersAsync()
    {
        await using var connection = await OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE application_name = 'elsa-engine-wake-listener'", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task ExecuteAsync(string sql, string? database = null)
    {
        await using var connection = await OpenAsync(database);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<NpgsqlConnection> OpenAsync(string? database = null)
    {
        var settings = new NpgsqlConnectionStringBuilder(_database.GetConnectionString()) { Pooling = false };
        if (database is not null) settings.Database = database;
        var connection = new NpgsqlConnection(settings.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private sealed class StandInCredential(string? token) : TokenCredential
    {
        public string? Token { get; set; } = token;

        public override AccessToken GetToken(TokenRequestContext context, CancellationToken cancellationToken) =>
            new(Token ?? throw new InvalidOperationException("The identity has no token."), DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken cancellationToken) =>
            new(GetToken(context, cancellationToken));
    }
}
