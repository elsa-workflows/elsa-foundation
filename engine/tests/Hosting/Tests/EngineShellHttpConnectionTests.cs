using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Serving;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Http.Sending;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Activities.Http;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Workflows;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Secrets;
using Elsa.Secrets.Core.Management;
using Elsa.Testing;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EngineShellHttpConnectionTests
{
    [Theory]
    [InlineData(HttpAuthSchemes.ApiKey, HttpConnectionSecretFields.ApiKey, false, false)]
    [InlineData(HttpAuthSchemes.Basic, HttpConnectionSecretFields.Password, false, false)]
    [InlineData(HttpAuthSchemes.Bearer, HttpConnectionSecretFields.Token, false, false)]
    [InlineData(HttpAuthSchemes.ApiKey, HttpConnectionSecretFields.ApiKey, true, false)]
    [InlineData(HttpAuthSchemes.ApiKey, HttpConnectionSecretFields.ApiKey, false, true)]
    public async Task Sqlite_actor_sends_bound_credentials_and_masks_the_retained_response(string scheme, string secretField,
        bool duplicateProperties, bool replaceIdempotencyKey)
    {
        const string duplicateJson = """{"ordinary":"first","ordinary":"second"}""";
        var credential = scheme == HttpAuthSchemes.Bearer ? "fixture-token+prefixed" : "fixture-token+ö";
        const string username = "fixture-user";
        const string authoredKey = "fixture-partner-idempotency-key";
        var selectsKey = scheme == HttpAuthSchemes.Basic || replaceIdempotencyKey;
        var stored = scheme == HttpAuthSchemes.Bearer ? "Bearer " + credential : credential;
        var echoed = scheme == HttpAuthSchemes.Basic ? Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + credential)) : credential;
        const string workflowPath = "actor-bound-send";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var calls = new ConcurrentQueue<(string Credential, string Authorization, string Cookie, string IdempotencyKey)>();
        var redirects = 0;
        var receiverBuilder = WebApplication.CreateSlimBuilder();
        receiverBuilder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        receiverBuilder.Logging.ClearProviders();
        await using var receiver = receiverBuilder.Build();
        receiver.MapGet("/original", (HttpContext context) =>
        {
            var authorization = context.Request.Headers.Authorization.ToString();
            var key = scheme == HttpAuthSchemes.ApiKey
                ? context.Request.Query["key"].ToString()
                : System.Net.Http.Headers.AuthenticationHeaderValue.Parse(authorization).Parameter!;
            calls.Enqueue((key, authorization, context.Request.Headers.Cookie.ToString(),
                context.Request.Headers["Idempotency-Key"].ToString()));
            context.Response.Headers.Location = "/redirected?echo=" + Uri.EscapeDataString(key);
            context.Response.Headers.SetCookie = "never-replay=fixture; Path=/";
            context.Response.Headers["x-echo"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(key));
            context.Response.StatusCode = 302;
            if (duplicateProperties)
            {
                context.Response.ContentType = "application/json";
                return context.Response.WriteAsync(duplicateJson, context.RequestAborted);
            }

            return context.Response.WriteAsJsonAsync(new Dictionary<string, object?>
            {
                ["visible"] = new object?[] { key, "ordinary value" },
                [key] = "field name contains the credential"
            }, context.RequestAborted);
        });
        receiver.MapGet("/redirected", () =>
        {
            Interlocked.Increment(ref redirects);
            return Results.NoContent();
        });
        await receiver.StartAsync(token);

        var directory = Directory.CreateTempSubdirectory("engine-actor-http-connection");
        try
        {
            var tenant = new PersistenceScope(PersistenceScope.DefaultValue);
            var scope = EmbeddedActorTenant.Bind(tenant.Value);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Elsa:Secrets:EncryptionKey"] = "engine-http-connection-testing-key"
            }).Build();
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(config);
            services.AddLogging();
            services.AddScoped<ISecretCaller, ConnectionSetupCaller>();
            services.AddSecrets(config);
            // Exercise the parameterless registration outside Elsa.Connections, where ASP.NET Core also offers AddConnections.
            services.AddElsaConnections();
            new HttpConnectionsFeature().ConfigureServices(services);
            ShellHttp.Add(services, TimeSpan.FromSeconds(10));
            var runtime = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(directory.FullName, "runtime.db"), Pooling = false
            }.ToString();
            EngineRuntimeFixture.Add(services, "Sqlite", runtime);
            new WorkflowsRuntimeHostingFeature { Provider = "Sqlite", SqlitePath = Path.Combine(directory.FullName, "foundation.db") }
                .ConfigureServices(services);
            new WorkflowsEngineFeature().ConfigureServices(services);
            Compiled.InstallActivities(services);
            new WorkflowsEngineFeature().PostConfigureServices(services);
            await using var host = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            await using (var setup = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(tenant))
            {
                await setup.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                var settings = new Dictionary<string, string>
                {
                    [HttpConnectionSettingKeys.AllowedHosts] = IPAddress.Loopback.ToString(),
                    [HttpConnectionSettingKeys.AllowInsecureHttp] = "true"
                };
                if (replaceIdempotencyKey)
                {
                    settings[HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Header;
                    settings[HttpConnectionSettingKeys.ApiKeyHeaderName] = "Idempotency-Key";
                }
                else if (scheme == HttpAuthSchemes.ApiKey)
                {
                    settings[HttpConnectionSettingKeys.ApiKeyPlacement] = ApiKeyPlacements.Query;
                    settings[HttpConnectionSettingKeys.ApiKeyQueryName] = "key";
                }
                if (scheme == HttpAuthSchemes.Basic)
                    settings[HttpConnectionSettingKeys.Username] = username;
                var manager = ConnectionSetupCaller.ForTenant(setup.ServiceProvider, tenant.Value);
                await manager.CreateAsync(tenant.Value, new()
                {
                    Name = "loopback-partner",
                    AuthScheme = scheme,
                    Settings = settings,
                    SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
                    {
                        [secretField] = new() { Value = stored }
                    }
                }, token);
            }

            var shell = host.GetRequiredService<EngineShellRuntime>();
            await shell.StartAsync(token);
            try
            {
                var address = receiver.Urls.Single() + "/original";
                var inputs = new List<Elsa.Workflows.Runtime.Core.Models.RuntimeInputBinding>
                {
                    Compiled.Literal("Url", address, "Uri"),
                    Compiled.Literal("Connection", new { connection = "loopback-partner", type = "http" })
                };
                if (selectsKey)
                    inputs.Add(Compiled.Literal("RequestHeaders", new Dictionary<string, string> { ["Idempotency-Key"] = authoredKey }));
                await using var publishing = await host.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(tenant);
                await ShellHttp.PublishAsync(publishing.ServiceProvider, Compiled.ExecutableOf("bound-send@1", "bound-send", Compiled.Flowchart("steps",
                    [
                        Compiled.Node("start", Compiled.Types.HttpEndpoint, [Compiled.Literal("Path", workflowPath), Compiled.Literal("SupportedMethods", new[] { "POST" }),
                            Compiled.Literal("CanStartWorkflow", true, "Boolean")]),
                        Compiled.SendHttp("send", [.. inputs]),
                        Compiled.Node("answer", Compiled.Types.WriteHttpResponse, [Compiled.Result("Body", "send", "$result"), Compiled.Literal("ContentType", "application/json")])
                    ],
                    ("start", "Done", "send"), ("send", HttpActivityOutcomes.Failed, "answer"))), token);

                for (var run = 0; run < 2; run++)
                {
                    var response = await ShellHttp.PostAsync(host, workflowPath, token);
                    if (replaceIdempotencyKey)
                    {
                        Assert.Equal(500, response.StatusCode);
                        Assert.Empty(calls);
                        return;
                    }

                    Assert.Equal(200, response.StatusCode);
                    using var result = JsonDocument.Parse(response.Body);
                    var data = result.RootElement;
                    Assert.Equal(302, data.GetProperty("statusCode").GetInt32());
                    var raw = data.GetProperty("responseBody").GetString();
                    if (duplicateProperties)
                        Assert.Equal(duplicateJson, raw);
                    else
                    {
                        using var decoded = JsonDocument.Parse(raw!);
                        Assert.False(decoded.RootElement.TryGetProperty(echoed, out _));
                        Assert.Contains("[secret:", decoded.RootElement.GetProperty("visible")[0].GetString());
                        Assert.Equal("ordinary value", decoded.RootElement.GetProperty("visible")[1].GetString());
                    }
                    var headers = data.GetProperty("responseHeaders").EnumerateObject()
                        .ToDictionary(header => header.Name, header => header.Value, StringComparer.OrdinalIgnoreCase);
                    Assert.Contains("[secret:", headers["location"][0].GetString());
                    Assert.Contains("[secret:", headers["x-echo"][0].GetString());
                    Assert.False(headers.ContainsKey("set-cookie"));
                    Assert.DoesNotContain(echoed, raw!);

                    var actor = new Elsa.Actors.Core.ActorRef(Assert.Single(response.Headers[ShippedHttp.WorkflowInstanceIdHeader])!);
                    var reads = await shell.ReadAsync(token);
                    var journal = await reads.TailAsync(scope, actor, cancellationToken: token);
                    var persisted = JsonSerializer.Serialize(journal);
                    Assert.DoesNotContain("fixture-token", persisted);
                    Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(echoed)), persisted);
                }

                var expectedHeader = scheme switch
                {
                    HttpAuthSchemes.Basic => "Basic " + echoed,
                    HttpAuthSchemes.Bearer => "Bearer " + echoed,
                    _ => string.Empty
                };
                Assert.Equal(2, calls.Count);
                Assert.All(calls, call =>
                {
                    Assert.Equal((echoed, expectedHeader, ""), (call.Credential, call.Authorization, call.Cookie));
                    if (selectsKey) Assert.Equal(authoredKey, call.IdempotencyKey);
                    else Assert.NotEmpty(call.IdempotencyKey);
                });
                Assert.Equal(0, Volatile.Read(ref redirects));
            }
            finally
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await shell.StopAsync(stop.Token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
