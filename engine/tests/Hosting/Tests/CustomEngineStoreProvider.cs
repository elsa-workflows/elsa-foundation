using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>An engine store provider that the host does not know. It wraps one of the built-in stores.</summary>
internal sealed class CustomEngineStoreProvider(string name, IEngineStoreProvider inner) : IEngineStoreProvider
{
    internal CustomEngineStoreProvider(string name, string path) : this(name, new SqliteEngineStoreProvider(path,
        (connection, token) => EngineMigrations.ApplyAsync("Sqlite", connection, new(), cancellationToken: token))) { }

    internal int Created { get; private set; }

    public string Name => name;

    public IEngineStore Create(EngineStoreHost host)
    {
        Created++;
        return inner.Create(host);
    }
}
