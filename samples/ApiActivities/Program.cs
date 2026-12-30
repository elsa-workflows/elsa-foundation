using ApiActivities;
using Elsa.Hosting;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using var shop = new ShopApi();

// The workflow waits for the shipment, so the first app returns before it is done.
using (var app = await StartAsync())
{
    var runner = app.Services.GetRequiredService<IWorkflowRunner>();
    var run = await runner.RunAsync<OrderWorkflow, Order, string>(new Order("Bicycle bell", 2));
    Console.WriteLine(run.Fault ?? run.Status.ToString());
    await app.StopAsync();
}

// While no app runs, the carrier accepts. The second app finds the waiting run in the database and goes on with it.
shop.CarrierHasAccepted = true;
using (var app = await StartAsync())
{
    Console.WriteLine(await shop.Confirmed.WaitAsync(TimeSpan.FromSeconds(30)));
    await app.StopAsync();
}

async Task<IHost> StartAsync()
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["Secrets:shop-api-key"] = ShopApi.ApiKey; // A real app reads it from its environment.
    builder.Services.AddSingleton(new HttpClient(shop, disposeHandler: false) { BaseAddress = new Uri("https://shop.example") });
    builder.Services.AddSingleton<IRuntimeSecretResolver, ConfiguredSecrets>();
    builder.Services.AddElsa(elsa => elsa
        .UseSqlite("Data Source=api-activities.db")
        .ApplyMigrationsAtStart()
        .AddActivitySource<ShopOperations>()
        .AddWorkflow<OrderWorkflow>());
    var app = builder.Build();
    await app.StartAsync();
    return app;
}
