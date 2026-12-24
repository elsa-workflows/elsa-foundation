using Elsa.Hosting;
using HelloElsa;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddElsa(elsa => elsa
    .UseEmbedded(options => options.SchemaMode = ElsaSchemaMode.ApplyMigrations)
    .UseSqlite("Data Source=hello.db")
    .AddActivity<Greet>()
    .AddWorkflow<HelloWorkflow>());

using var app = builder.Build();
await app.StartAsync();

var runner = app.Services.GetRequiredService<IWorkflowRunner>();
var result = await runner.RunAsync<HelloWorkflow, HelloRequest, string>(new HelloRequest("Ada"));
Console.WriteLine($"{result.Status}: {result.Output}");

await app.StopAsync();
return result.Status == WorkflowRunStatus.Completed ? 0 : 1;
