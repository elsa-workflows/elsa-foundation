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

var ownership = Environment.GetEnvironmentVariable("PLANT_OWNERSHIP") ?? "server";
if (ownership is not ("server" or "application")) throw new ArgumentException("Choose server or application ownership.");
var marker = Path.Join(state, "ownership");
if (!File.Exists(marker)) File.WriteAllText(marker, ownership);
if (File.ReadAllText(marker) != ownership) throw new InvalidOperationException("Keep ownership stable for this store.");
var managed = new HashSet<string>();
if (ownership == "server") managed.Add("plant.fulfil");
var drafts = Path.Join(state, "drafts");

void Configure(IServiceCollection services, string directory)
{
    module.Configure(services, directory);
    services.AddApprovalRoute();
    services.AddHttpContextAccessor();
    services.AddScoped<Elsa.Workflows.Runtime.Core.UserTasks.IUserTaskAccess, PlantAccess>();
    services.AddSingleton(new LocalTaskInbox("all"));
    services.UseElsaScript(host => host.AddExtension<Resilience>()
        .ExposeActivities(a => a.Type is "Plant.StockOnHand" or "Plant.PlaceOrder" or CreateUserTask.ActivityType)
        .ExposeWorkflows("default", id => id is "plant.fulfil" or "plant.sourcing"));
}

await LocalElsa.RunAsync(state, services => Configure(services, state), async factory =>
{
    // Always own the C# policy. Seed a server-managed script only once.
    await LocalElsa.InScope(factory, async provider =>
    {
        var scripts = provider.GetRequiredService<ScriptDirectory>();
        foreach (var policy in module.Publications) await scripts.PublishAsync(policy);
        await scripts.LoadWorkflowsAsync();
        if (managed.Contains("plant.fulfil") && scripts.Contracts.Any(c => c.Id == "plant.fulfil")) return false;
        var source = await File.ReadAllTextAsync(Path.Join(AppContext.BaseDirectory, "Workflows", "FulfilOrder.elsa"));
        var order = scripts.Compile(source, "FulfilOrder");
        await scripts.PublishAsync(order);
        return true;
    });

    if (Environment.GetEnvironmentVariable("PLANT_DRAFTS") == "1")
        await LocalElsa.RunAsync(drafts, services => Configure(services, drafts),
            isolated => ServeAsync(factory, isolated), features: features);
    else await ServeAsync(factory, null);
}, features: features);
return 0;

async Task ServeAsync(IServiceScopeFactory factory, IServiceScopeFactory? isolated)
{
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
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton(credentials);
    builder.Services.AddAuthentication("Plant").AddScheme<AuthenticationSchemeOptions, PlantAuthentication>("Plant", _ => { });
    builder.Services.AddAuthorization();

    await using var app = builder.Build();
    app.UseAuthentication();
    app.UseAuthorization();
    app.MapElsaScript(factory, Path.Join(state, "starts.db"), new HashSet<string> { "plant.fulfil" },
        new Dictionary<string,string> { ["Manufacturer.Activities"] = "1.1.0-innovation",
            ["Manufacturer.Sourcing"] = "1.0.0-innovation", ["Example.Resilience"] = "1.0.1-innovation" },
        new Dictionary<string,JsonObject> { ["Plant.Inventory"] = new() { ["motors"] = motors }, ["Plant.Purchasing"] = new() },
        new AuthoringOptions(Path.Join(state, "proposals.db"), managed, isolated));
    await app.StartAsync();
    Console.WriteLine(JsonSerializer.Serialize(new { url = app.Urls.Single() }));
    await app.WaitForShutdownAsync();
}

// Local sample only. A real application supplies its existing authentication scheme and maps claims.
internal sealed class PlantCredentials
{
    private readonly Dictionary<string, byte[]> tokens = new();

    public PlantCredentials()
    {
        foreach (var name in new[] { "operator", "manager", "finance", "author", "publisher" })
        {
            var key = $"PLANT_{name.ToUpperInvariant()}_TOKEN";
            var token = Environment.GetEnvironmentVariable(key);
            if (string.IsNullOrEmpty(token) && name is not ("operator" or "manager")) continue;
            if (token is not { Length: >= 32 } || token.Any(char.IsWhiteSpace))
                throw new InvalidOperationException($"Set {key} to a random token of at least 32 characters.");
            var bytes = Encoding.UTF8.GetBytes("Bearer " + token);
            if (tokens.Values.Any(value => CryptographicOperations.FixedTimeEquals(value, bytes)))
                throw new InvalidOperationException("Use separate credentials for each role.");
            tokens.Add(name, bytes);
        }
    }

    public string? Identify(string authorization)
    {
        var bytes = Encoding.UTF8.GetBytes(authorization);
        return tokens.FirstOrDefault(pair => CryptographicOperations.FixedTimeEquals(bytes, pair.Value)).Key;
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
        string[] rights = user switch
        {
            "manager" => ["read", "decide", "cancel", "draft-read"],
            "finance" => ["read", "decide", "draft-read"],
            "author" => ["read", "check", "author", "draft", "draft-read"],
            "publisher" => ["read", "publish", "draft-read"],
            "operator" => ["read", "check", "start"],
            _ => []
        };
        foreach (var right in rights) identity.AddClaim(new("elsascript", right));
        return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
