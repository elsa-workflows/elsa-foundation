using ElsaScript.Hosting.Sqlite;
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
            "bundle" => args.Length < 4,
            "deploy" => args.Length != 4,
            "contract" or "children" => args.Length != 3,
            "policy" => args.Length != 3,
            "publish" => args.Length != 4,
            "run" => args.Length is < 4 or > 6,
            "start" or "launch" => args.Length > 4,
            "show" or "wait" or "cancel" => args.Length != 3,
            "approve" or "reject" => args.Length != 4,
            _ => true
        })
        throw new ArgumentException("bundle STATE NEW_FILE ID... | deploy NEW_STATE FILE SHA256 | publish STATE FILE ENTRY | contract STATE ID | children STATE RUN | policy STATE CHANNEL | launch STATE ID [inputs-json] | run STATE DIRECTORY ID [inputs-json [after-step]] | start STATE DIRECTORY [invoice] | show STATE RUN | approve|reject STATE RUN TASK | wait STATE RUN | cancel STATE RUN");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    var token = timeout.Token;
    if (args[0] == "deploy")
    {
        await BundleCommands.DeployAsync(args[1], args[2], args[3], token);
        return;
    }
    var directory = Directory.CreateDirectory(args[1]).FullName;
    await DemoHost.RunAsync(directory, factory => LocalElsa.InScope(factory, async services =>
    {
        var scripts = services.GetRequiredService<ScriptDirectory>();
        if (args[0] == "children")
        {
            var runs = services.GetRequiredService<Elsa.Workflows.Runtime.KernelHost.KernelRuns>();
            var children = new List<string>();
            await foreach (var (view, _) in runs.ListAsync(null, token))
                if (view.Header.Parent?.Id == args[2]) children.Add(view.Header.Ref.Id);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(children));
            return true;
        }
        if (args[0] is "publish" or "start" or "run" or "launch" or "contract" or "bundle") await scripts.LoadWorkflowsAsync(token);
        if (args[0] == "bundle")
        {
            await BundleCommands.ExportAsync(scripts, args[2], args[3..], token);
            return true;
        }
        if (args[0] == "contract")
        {
            var contract = scripts.Contracts.SingleOrDefault(x => x.Id == args[2])
                ?? throw new ArgumentException("Expected a visible versioned workflow.");
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(contract, System.Text.Json.JsonSerializerOptions.Web));
            return true;
        }
        if (args[0] == "policy")
        {
            var policy = ReleasePolicy.Build(args[2]);
            await scripts.PublishAsync(policy, token);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { policy.Id, policy.ArtifactId }));
            return true;
        }
        if (args[0] == "publish")
        {
            var published = scripts.Compile(File.ReadAllText(args[2]), args[3]);
            await scripts.PublishAsync(published, token);
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { published.Id, published.ArtifactId }));
            return true;
        }
        string run;
        if (args[0] == "launch")
            run = await scripts.StartPublishedAsync(args[2], JsonNode.Parse(args.ElementAtOrDefault(3) ?? "{}")!.AsObject(), token);
        else if (args[0] is "start" or "run")
        {
            var script = scripts.Discover(args[2])[args[0] == "start" ? "invoice.delivery" : args[3]];
            var inputs = args[0] == "start"
                ? new JsonObject { ["invoice"] = new JsonObject { ["id"] = args.ElementAtOrDefault(3) ?? "INV-1042" } }
                : JsonNode.Parse(args.ElementAtOrDefault(4) ?? "{}")!.AsObject();
            run = await scripts.PublishAndStartAsync(script, inputs, token);
            Console.Error.WriteLine("Run " + run);
        }
        else run = args[2];
        if (args[0] == "cancel") await LocalElsa.CancelAsync(services, run, token);
        if (args[0] is "approve" or "reject")
            await LocalElsa.DecideAsync(services, run, args[3], args[0] == "approve", token);

        var report = await LocalElsa.ObserveAsync(services, run, args[0] is "run" or "launch" ? "start" : args[0], token,
            afterStep: args.ElementAtOrDefault(5), answered: args[0] is "approve" or "reject" ? args[3] : null);
        var target = Path.Join(Directory.CreateDirectory(Path.Join(directory, "inspect")).FullName, run + ".json");
        var json = report.GetRawText();
        File.WriteAllText(target + ".tmp", json);
        File.Move(target + ".tmp", target, true);
        Console.WriteLine(json);
        return true;
    }), token);
}
