using CShells.Configuration;
using Elsa.Activities;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

/// <summary>Chooses what Elsa runs with in this app. See <see cref="ElsaServiceCollectionExtensions.AddElsa"/>.</summary>
public sealed class ElsaBuilder
{
    private readonly IServiceCollection _services;
    private readonly EmbeddedWorkflows _workflows = new();
    private EfMigratePolicy _migratePolicy = EfMigratePolicy.Validate;
    private Action<ShellBuilder>? _database;

    internal ElsaBuilder(IServiceCollection services) => _services = services;

    /// <summary>
    /// Creates and updates Elsa's database tables when the app starts. Meant for development. Without it the app does not start when a
    /// migration is missing, and its database user needs no permission to create tables.
    /// </summary>
    public ElsaBuilder ApplyMigrationsAtStart()
    {
        _migratePolicy = EfMigratePolicy.AutoMigrate;
        return this;
    }

    /// <summary>
    /// Keeps workflows in a SQLite file, for development and for apps that run as one process. The engine keeps its runs in a
    /// second file next to it: <c>app.db</c> gets <c>app.engine.db</c>.
    /// </summary>
    public ElsaBuilder UseSqlite(string connectionString) => UseDatabase(SqliteDatabase.Configure(connectionString));

    /// <summary>Keeps workflows in a PostgreSQL database, which any number of instances of this app can share.</summary>
    public ElsaBuilder UsePostgreSql(string connectionString) => UseDatabase(ServerDatabase.Configure("PostgreSql", connectionString));

    /// <summary>
    /// Keeps workflows in a SQL Server database, which any number of instances of this app can share. The database needs the settings
    /// <c>READ_COMMITTED_SNAPSHOT</c> and <c>ALLOW_SNAPSHOT_ISOLATION</c>. Without them the app does not start, and says how to turn them on.
    /// </summary>
    public ElsaBuilder UseSqlServer(string connectionString) => UseDatabase(ServerDatabase.Configure("SqlServer", connectionString));

    /// <summary>Keeps workflows in a MySQL database, which any number of instances of this app can share.</summary>
    public ElsaBuilder UseMySql(string connectionString) => UseDatabase(ServerDatabase.Configure("MySql", connectionString));

    /// <summary>
    /// Adds a workflow written in C#. It is published when the app starts, so its triggers work from then on and
    /// <see cref="IWorkflowRunner"/> can run it. Its class name, with the namespace, is its identity: a renamed class is a new workflow.
    /// </summary>
    public ElsaBuilder AddWorkflow<TWorkflow>() where TWorkflow : class, ICodeFirstWorkflow
    {
        _workflows.Add<TWorkflow>();
        return this;
    }

    /// <summary>Adds an activity, which can take the app's own services in its constructor.</summary>
    public ElsaBuilder AddActivity<TActivity>() where TActivity : class, IActivityImplementation
    {
        _workflows.AddActivity<TActivity>();
        return this;
    }

    /// <summary>
    /// Adds the activities that a source returns, for example one for each operation of an imported API, so they need no class each.
    /// The source can take the app's own services in its constructor.
    /// </summary>
    public ElsaBuilder AddActivitySource<TSource>() where TSource : class, IActivitySource
    {
        _workflows.AddActivitySource<TSource>();
        return this;
    }

    /// <summary>
    /// Adds an activation strategy of your own. A workflow chooses it by its alias. One instance serves all starts,
    /// so it can take singleton services of the app in its constructor.
    /// </summary>
    public ElsaBuilder AddActivationStrategy<TStrategy>() where TStrategy : class, IWorkflowActivationStrategy
    {
        _workflows.AddActivationStrategy<TStrategy>();
        return this;
    }

    internal Action<ShellBuilder> BuildShell()
    {
        if (_database is not { } database)
            throw new InvalidOperationException("AddElsa needs a database. Call UseSqlite(...), UsePostgreSql(...), UseSqlServer(...) or UseMySql(...).");

        _services.Configure<EfMigrateOptions>(options => options.Policy = _migratePolicy);
        return shell =>
        {
            EmbeddedShell.Configure(shell, _workflows);
            database(shell);
        };
    }

    private ElsaBuilder UseDatabase(Action<ShellBuilder> database)
    {
        if (_database is not null)
            throw new InvalidOperationException("AddElsa already has a database. Choose one, once.");
        _database = database;
        return this;
    }
}
