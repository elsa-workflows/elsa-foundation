using Elsa.Connections.Core;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Persistence.EntityFrameworkCore;
using Elsa.Connections.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Connections.Persistence.EntityFrameworkCore.RestartProbe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

if (args.Length is not (2 or 3) || args[0] is not ("write" or "read") ||
    (args.Length == 3 && args[2] != "--consumer-context"))
    return 2;

var write = args[0] == "write";
var useApplicationContext = args.Length == 3;
var connectionString = $"Data Source={args[1]};Pooling=False";
var services = new ServiceCollection();
services.AddLogging();
if (useApplicationContext)
{
    services.AddDbContext<ApplicationDbContext>(options => options.UseSqlite(connectionString));
    services.AddConnectionsStore<ApplicationDbContext>();
}
else
    services.AddConnectionsEntityFrameworkCore(new() { ConnectionString = connectionString });

await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
await using var scope = provider.CreateAsyncScope();
var store = scope.ServiceProvider.GetRequiredService<IConnectionStore>();
DbContext context = useApplicationContext
    ? scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
    : scope.ServiceProvider.GetRequiredService<ConnectionsDbContext>();
if (!(await store.GetCapabilitiesAsync()).IsDurable)
    return 3;

var exitCode = write ? await WriteAsync() : await ReadAsync();
if (exitCode != 0)
    return exitCode;

Console.WriteLine(write ? "metadata-committed" : "metadata-restored");
Console.WriteLine($"process-id={Environment.ProcessId}");
return 0;

async Task<int> WriteAsync()
{
    if (useApplicationContext)
    {
        await context.Database.EnsureCreatedAsync();
        // Saving connection metadata must leave the application's pending change alone.
        context.Set<ApplicationItem>().Add(new() { Id = "uncommitted" });
    }
    else
        await context.Database.MigrateAsync();

    var document = new ConnectionDocument
    {
        Definition = new()
        {
            TenantId = "restart-tenant",
            Name = "restart-model",
            DisplayName = "restart model",
            TypeName = "http",
            AuthScheme = "bearer",
            SecretFields = new Dictionary<string, ConnectionSecretField>
            {
                ["token"] = new() { SecretName = "reference-only" }
            }
        },
        State = new() { CreatedAt = DateTimeOffset.UnixEpoch }
    };
    if (!await store.TryAddAsync(document))
        return 4;

    document.State.Status = ConnectionStatuses.Revoked;
    await store.SaveAsync(document);
    return useApplicationContext && !context.ChangeTracker.HasChanges() ? 8 : 0;
}

async Task<int> ReadAsync()
{
    var document = await store.FindAsync("restart-tenant", "RESTART-MODEL");
    if (document?.State.Version != 1 || document.State.Status != ConnectionStatuses.Revoked)
        return 5;
    if (!await store.IsSecretReferencedAsync("restart-tenant", "REFERENCE-ONLY"))
        return 6;
    if (await store.FindAsync("Restart-Tenant", "restart-model") is not null)
        return 7;
    return useApplicationContext && await context.Set<ApplicationItem>().AnyAsync() ? 9 : 0;
}
