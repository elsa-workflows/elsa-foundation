using CShells.Configuration;
using Elsa.Activities;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Design.Core.Authoring;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Hosting;

/// <summary>Chooses what Elsa runs with in this app. See <see cref="ElsaServiceCollectionExtensions.AddElsa"/>.</summary>
public sealed class ElsaBuilder
{
    private readonly EmbeddedWorkflows _workflows = new();
    private ElsaEmbeddedOptions? _embedded;
    private Action<ShellBuilder>? _database;

    internal ElsaBuilder(IServiceCollection services) => Services = services;

    /// <summary>The app's own services.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Runs the workflow engine inside this app, for one tenant.</summary>
    public ElsaBuilder UseEmbedded(Action<ElsaEmbeddedOptions>? configure = null)
    {
        _embedded ??= new ElsaEmbeddedOptions();
        configure?.Invoke(_embedded);
        return this;
    }

    /// <summary>
    /// Keeps workflows in a SQLite file, for development and for apps that run as one process. The engine keeps its runs in a
    /// second file next to it: <c>app.db</c> gets <c>app.engine.db</c>.
    /// </summary>
    public ElsaBuilder UseSqlite(string connectionString) => UseDatabase(SqliteDatabase.Configure(connectionString));

    /// <summary>Keeps workflows in a PostgreSQL database, which any number of instances of this app can share.</summary>
    public ElsaBuilder UsePostgreSql(string connectionString) => UseDatabase(PostgreSqlDatabase.Configure(connectionString));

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

    internal Action<ShellBuilder> BuildShell()
    {
        if (_embedded is null)
            throw new InvalidOperationException("AddElsa needs to know how Elsa runs. Call UseEmbedded().");
        if (_database is not { } database)
            throw new InvalidOperationException("AddElsa needs a database. Call UseSqlite(...) or UsePostgreSql(...).");

        var policy = _embedded.SchemaMode == ElsaSchemaMode.ApplyMigrations ? EfMigratePolicy.AutoMigrate : EfMigratePolicy.Validate;
        Services.Configure<EfMigrateOptions>(options => options.Policy = policy);
        return shell =>
        {
            EmbeddedShell.Configure(shell, _workflows);
            database(shell);
        };
    }

    private ElsaBuilder UseDatabase(Action<ShellBuilder> database)
    {
        if (_database is not null)
            throw new InvalidOperationException("AddElsa already has a database. Call UseSqlite(...) or UsePostgreSql(...) once.");
        _database = database;
        return this;
    }
}
