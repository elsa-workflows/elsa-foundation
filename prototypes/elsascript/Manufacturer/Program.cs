using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.UserTasks;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;
using ElsaScript.Studio;
using Example.Resilience;
using Manufacturer;
using Microsoft.Extensions.DependencyInjection;

const string id = "plant.fulfil";
var edition = typeof(Inventory).Assembly.GetName().Version!.Major;
if (args.Length < 2 || edition is not (1 or 2))
{
    Console.Error.WriteLine("deploy STATE | studio STATE [--open] | order STATE REFERENCE UNITS | show|wait STATE RUN | approve|reject STATE RUN TASK");
    return 2;
}

var state = Path.GetFullPath(args[1]);
var folder = Path.Join(AppContext.BaseDirectory, "Workflows");
void Configure(IServiceCollection services, string store)
{
    services.AddSingleton<Inventory>().AddSingleton(new Supplier(Path.Join(store, "supplier.db")));
    services.AddActivity<StockOnHand>().AddActivity<PlaceOrder>();
    services.AddLocalManagerApproval();
    services.UseElsaScript(script => script
        .AddDirectory(folder)
        .AddExtension<Resilience>()
        .ExposeActivities(d => d.Type is "Plant.StockOnHand" or "Plant.PlaceOrder" or CreateUserTask.ActivityType)
        .ExposeWorkflows("default", name => name is id or "plant.sourcing"));
    services.AddSingleton<ScriptRunReference>((entry, inputs) =>
        entry == "FulfilOrder" ? inputs.GetProperty("order").GetString() : null);
    services.AddSingleton<ScriptStepLabel>((name, values) => name == "stockOnHand" ? values["arg0"]?.GetValue<string>() : null);
}

try
{
    using var timeout = new CancellationTokenSource();
    if (args[0] != "studio") timeout.CancelAfter(TimeSpan.FromSeconds(90));
    var token = timeout.Token;
    await LocalElsa.RunAsync(state, services => Configure(services, state), async live =>
    {
        if (args[0] == "studio")
        {
            var drafts = Path.Join(state, "drafts");
            await LocalElsa.RunAsync(drafts, services => Configure(services, drafts), isolated =>
                ScriptStudio.RunAsync(live, isolated, name => name == id ? Inputs("po-1042", 6) : new(),
                    openBrowser: args.Contains("--open"), jsonFiles: ["Dispatch.json"], token: token), token);
            return;
        }
        var result = await LocalElsa.InScope(live, services => Execute(services, token));
        Console.WriteLine(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
    }, token);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static JsonObject Inputs(string order, int units) => new() { ["order"] = order, ["units"] = units };

async Task<object> Execute(IServiceProvider services, CancellationToken token)
{
    var scripts = services.GetRequiredService<ScriptDirectory>();
    switch (args)
    {
        case ["deploy", _]:
            var policy = SourcingPolicy.Build(edition);
            await scripts.PublishAsync(policy, token);
            var mounted = await services.GetRequiredService<ScriptMount>().DiscoverAsync(scripts, token);
            var workflow = mounted[id];
            await scripts.PublishAsync(workflow, token);
            return new { edition, policy = policy.ArtifactId, parent = workflow.ArtifactId,
                version = workflow.Executable.Identity.ArtifactVersion };
        case ["order", _, var reference, var quantity] when int.TryParse(quantity, out var units):
            await scripts.LoadWorkflowsAsync(token);
            var run = await scripts.StartPublishedAsync(id, Inputs(reference, units), token);
            return await LocalElsa.ObserveAsync(services, run, "start", token);
        case ["approve" or "reject", _, var selected, var task]:
            await LocalElsa.DecideAsync(services, selected, task, args[0] == "approve", token);
            return await LocalElsa.ObserveAsync(services, selected, args[0], token, answered: task);
        case ["show" or "wait", _, var target]:
            return await LocalElsa.ObserveAsync(services, target, args[0], token);
        default:
            throw new ArgumentException("Expected deploy, studio, order, approve, reject, show or wait. Run without arguments for usage.");
    }
}
