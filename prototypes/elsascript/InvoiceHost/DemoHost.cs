using ElsaScript.Hosting.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace ElsaScript.Invoices;

public static class DemoHost
{
    public static Task RunAsync(string directory, Func<IServiceScopeFactory, Task> execute, CancellationToken token) =>
        LocalElsa.RunAsync(directory, services => InvoiceFeature.Configure(services, Path.GetFullPath(Path.Join(directory, "gateway.db"))), execute, token);
}
