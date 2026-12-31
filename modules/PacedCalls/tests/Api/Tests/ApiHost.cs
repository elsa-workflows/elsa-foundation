using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.Extensions;
using Elsa.PacedCalls.Core;
using Elsa.PacedCalls.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.PacedCalls.Api.Tests;

/// <summary>A server with the API and a real store in SQLite. The permissions of a caller are in a header.</summary>
internal sealed class ApiHost : IAsyncDisposable
{
    public static readonly PacedEndpoint Orders = new() { Name = "orders", MaxParallelCalls = 10 };

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"paced-calls-api-{Guid.NewGuid():N}.db");
    private readonly WebApplication _app;

    private ApiHost()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(HeaderAuthentication.Scheme).AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.Scheme, null);
        builder.Services.AddAuthorization();
        builder.Services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string> { HeaderAuthentication.Scheme });
        builder.Services.AddPacedCallsEntityFrameworkCore("Sqlite", $"Data Source={_database};Pooling=False");
        builder.Services.AddSingleton<IAuditEventSink>(Audit);
        var feature = new PacedCallsApiFeature();
        feature.ConfigureServices(builder.Services);
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        feature.MapEndpoints(_app, _app.Environment);
    }

    public AuditLog Audit { get; } = new();

    public static async Task<ApiHost> StartAsync(int calls)
    {
        var host = new ApiHost();
        await using (var scope = host._app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<PacedCallsDbContext>().Database.MigrateAsync();
        await host._app.StartAsync();
        for (var index = 0; index < calls; index++)
            await host.WithStoreAsync(store => store.AddAsync(new($"call-{index}", $"run-{index}", "wait", """{"secret":"in the request"}"""), Orders));
        return host;
    }

    public async Task<T> WithStoreAsync<T>(Func<IPacedCallStore, Task<T>> step)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await step(scope.ServiceProvider.GetRequiredService<IPacedCallStore>());
    }

    /// <summary>Leaves an empty database, without the tables.</summary>
    public void LoseDatabase() => File.Delete(_database);

    public HttpClient Client(string permissions = "paced-calls:read,paced-calls:manage")
    {
        var client = _app.GetTestClient();
        client.BaseAddress = new Uri(client.BaseAddress!, "paced-calls/");
        client.DefaultRequestHeaders.Add(HeaderAuthentication.Permissions, permissions);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        File.Delete(_database);
    }

    public sealed class AuditLog : IAuditEventSink
    {
        public ConcurrentQueue<AuditEvent> Events { get; } = new();

        public ValueTask EmitAsync(AuditEvent auditEvent)
        {
            Events.Enqueue(auditEvent);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public new const string Scheme = "test";
        public const string Permissions = "X-Permissions";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            Claim[] claims =
            [
                new(IdentityClaimTypes.Normalized, "v1"), new(IdentityClaimTypes.Provider, Scheme), new(IdentityClaimTypes.TenantId, "tenant"),
                new(ClaimTypes.NameIdentifier, "operator"),
                .. Request.Headers[Permissions].ToString().Split(',').Select(permission => new Claim(IdentityClaimTypes.Permission, permission))
            ];
            return Task.FromResult(AuthenticateResult.Success(new(new(new ClaimsIdentity(claims, Scheme)), Scheme)));
        }
    }
}
