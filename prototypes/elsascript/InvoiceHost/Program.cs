using ElsaScript.Hosting;
using ElsaScript.Invoices;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;

try
{
    await ExecuteAsync(args);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static async Task ExecuteAsync(string[] args)
{
    if (args.Length < 3 || args[0] switch
        {
            "run" => args.Length is < 4 or > 6,
            "start" => args.Length > 4,
            "show" or "wait" or "cancel" => args.Length != 3,
            "approve" or "reject" => args.Length != 4,
            _ => true
        })
        throw new ArgumentException("run STATE DIRECTORY ID [inputs-json [after-step]] | start STATE DIRECTORY [invoice] | show STATE RUN | approve|reject STATE RUN TASK | wait STATE RUN | cancel STATE RUN");
    var directory = Directory.CreateDirectory(args[1]).FullName;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    var token = timeout.Token;
    await DemoHost.RunAsync(directory, factory => DemoHost.InScope(factory, async services =>
    {
        string run;
        if (args[0] is "start" or "run")
        {
            var scripts = services.GetRequiredService<ScriptDirectory>();
            var script = scripts.Discover(args[2])[args[0] == "start" ? "invoice.delivery" : args[3]];
            var inputs = args[0] == "start"
                ? new JsonObject { ["invoice"] = new JsonObject { ["id"] = args.ElementAtOrDefault(3) ?? "INV-1042" } }
                : JsonNode.Parse(args.ElementAtOrDefault(4) ?? "{}")!.AsObject();
            run = await scripts.PublishAndStartAsync(script, inputs, token);
            Console.Error.WriteLine("Run " + run);
        }
        else run = args[2];
        if (args[0] == "cancel") await DemoHost.CancelAsync(services, run, token);
        if (args[0] is "approve" or "reject")
            await DemoHost.DecideAsync(services, run, args[3], args[0] == "approve", token);

        var report = await DemoHost.ObserveAsync(services, run, args[0] == "run" ? "start" : args[0], token,
            afterStep: args.ElementAtOrDefault(5), answered: args[0] is "approve" or "reject" ? args[3] : null);
        var target = Path.Join(Directory.CreateDirectory(Path.Join(directory, "inspect")).FullName, run + ".json");
        var json = report.GetRawText();
        File.WriteAllText(target + ".tmp", json);
        File.Move(target + ".tmp", target, true);
        Console.WriteLine(json);
        return true;
    }), token);
}
