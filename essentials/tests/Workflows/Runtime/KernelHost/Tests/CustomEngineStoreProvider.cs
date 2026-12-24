using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Sqlite;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>An engine store provider that the host does not know. It wraps one of the built-in stores.</summary>
internal sealed class CustomEngineStoreProvider(string name, IEngineStoreProvider inner) : IEngineStoreProvider
{
    internal CustomEngineStoreProvider(string name, string path) : this(name, new SqliteEngineStoreProvider(path,
        (connection, token) => ActorFoundationMigrations.ApplySqliteAsync(connection, new(), token))) { }

    internal int Created { get; private set; }

    public string Name => name;

    public IEngineStore Create(EngineStoreHost host)
    {
        Created++;
        return inner.Create(host);
    }
}
