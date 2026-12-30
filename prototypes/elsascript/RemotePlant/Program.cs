using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.UserTasks;
using ElsaScript.Hosting;
using ElsaScript.Hosting.Sqlite;
using ElsaScript.Remote;
using Example.Resilience;
using Manufacturer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

if (args.Length != 2 || !int.TryParse(args[1], out var port) || port is < 0 or > 65535)
{
    Console.Error.WriteLine("RemotePlant STATE PORT   (0 selects a free loopback port)");
    return 2;
}

var credentials = new PlantCredentials();
var state = Directory.CreateDirectory(args[0]).FullName;
using var owner = new FileStream(Path.Join(state, "owner.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
var module = new PlantModule();
const int motors = 8;
LocalFeature[] features =
[
    new(typeof(InventoryFeature), new Dictionary<string,object> { ["Motors"] = (long)motors }),
    new(typeof(PurchasingFeature), new Dictionary<string,object>())
];

await LocalElsa.RunAsync(state, services =>
{
    module.Configure(services, state);
    // This dedicated shell has one manager inbox. Only its authenticated assignee may act on it.
    services.AddLocalManagerApproval();
    services.UseElsaScript(host => host.AddExtension<Resilience>()
        .ExposeActivities(a => a.Type is "Plant.StockOnHand" or "Plant.PlaceOrder" or CreateUserTask.ActivityType)
        .ExposeWorkflows("default", id => id is "plant.fulfil" or "plant.sourcing"));
}, async factory =>
{
    // Deployment belongs to the application. No HTTP route installs a package or publishes source.
    await LocalElsa.InScope(factory, async provider =>
    {
        var scripts = provider.GetRequiredService<ScriptDirectory>();
        foreach (var policy in module.Publications) await scripts.PublishAsync(policy);
        await scripts.LoadWorkflowsAsync();
        var source = await File.ReadAllTextAsync(Path.Join(AppContext.BaseDirectory, "Workflows", "FulfilOrder.elsa"));
        var order = scripts.Compile(source, "FulfilOrder");
        await scripts.PublishAsync(order);
        return true;
    });

    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
    {
        ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production
    });
    builder.Logging.ClearProviders().AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Warning)
        .SetMinimumLevel(LogLevel.Warning);
    builder.WebHost.ConfigureKestrel(server =>
    {
        server.Listen(IPAddress.Loopback, port);
        server.Limits.MaxRequestBodySize = 128 * 1024;
    });
    builder.Services.ConfigureHttpJsonOptions(o =>
    {
        o.SerializerOptions.AllowDuplicateProperties = false;
        o.SerializerOptions.RespectRequiredConstructorParameters = true;
        o.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow;
    });
    builder.Services.AddSingleton(credentials);
    builder.Services.AddAuthentication("Plant").AddScheme<AuthenticationSchemeOptions, PlantAuthentication>("Plant", _ => { });
    builder.Services.AddAuthorization();

    await using var app = builder.Build();
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapElsaScript(factory, Path.Join(state, "starts.db"), new HashSet<string> { "plant.fulfil" },
        new Dictionary<string,string> { ["Manufacturer.Activities"] = "1.1.0-innovation",
            ["Manufacturer.Sourcing"] = "1.0.0-innovation", ["Example.Resilience"] = "1.0.1-innovation" },
        new Dictionary<string,JsonObject> { ["Plant.Inventory"] = new() { ["motors"] = motors }, ["Plant.Purchasing"] = new() });
    await app.StartAsync();
    Console.WriteLine(JsonSerializer.Serialize(new { url = app.Urls.Single() }));
    await app.WaitForShutdownAsync();
}, features: features);
return 0;

// Local sample only. A real application supplies its existing authentication scheme and maps claims.
internal sealed class PlantCredentials
{
    private readonly byte[] submitter = Read("PLANT_OPERATOR_TOKEN");
    private readonly byte[] manager = Read("PLANT_MANAGER_TOKEN");

    public PlantCredentials()
    {
        if (CryptographicOperations.FixedTimeEquals(submitter, manager))
            throw new InvalidOperationException("Choose independent operator and manager credentials.");
    }

    private static byte[] Read(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: >= 32 } value
        ? Encoding.UTF8.GetBytes("Bearer " + value) : throw new InvalidOperationException($"Set {variable} to a random token of at least 32 characters.");

    public string? Identify(string authorization)
    {
        var bytes = Encoding.UTF8.GetBytes(authorization);
        if (CryptographicOperations.FixedTimeEquals(bytes, submitter)) return "operator";
        return CryptographicOperations.FixedTimeEquals(bytes, manager) ? "manager" : null;
    }
}

internal sealed class PlantAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, PlantCredentials credentials) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = credentials.Identify(Request.Headers.Authorization.ToString());
        if (user == null) return Task.FromResult(AuthenticateResult.NoResult());
        var identity = new ClaimsIdentity(Scheme.Name);
        identity.AddClaim(new(ClaimTypes.NameIdentifier, user));
        string[] rights = user == "manager" ? ["read", "decide", "cancel"] : ["read", "check", "start"];
        foreach (var right in rights) identity.AddClaim(new("elsascript", right));
        return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
