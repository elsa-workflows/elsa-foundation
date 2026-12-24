using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Sqlite;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>An engine store provider that the host does not know. It keeps its state in a SQLite file.</summary>
internal sealed class CustomEngineStoreProvider(string name, string path) : IEngineStoreProvider
{
    private readonly SqliteEngineStoreProvider _inner = new(path,
        (connection, token) => ActorFoundationMigrations.ApplySqliteAsync(connection, new(), token));

    internal int Created { get; private set; }

    public string Name => name;

    public IEngineStore Create(EngineStoreHost host)
    {
        Created++;
        return _inner.Create(host);
    }
}
