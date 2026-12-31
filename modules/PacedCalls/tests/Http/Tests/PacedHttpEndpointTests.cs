using System.Net;
using System.Net.Sockets;
using System.Text;
using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.PacedCalls.Http.Tests;

/// <summary>Calls over a real connection, to a server that each test tells what to do.</summary>
public sealed class PacedHttpEndpointTests : IAsyncLifetime
{
    private readonly List<(string Method, string Url, IHeaderDictionary Headers, string Body)> _received = [];
    private WebApplication _server = null!;
    private Uri _address = null!;
    private Func<HttpContext, Task> _answer = context => context.Response.WriteAsync("done");

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _server = builder.Build();
        _server.Run(async context =>
        {
            var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
            _received.Add((context.Request.Method, $"{context.Request.Path}{context.Request.QueryString}", new HeaderDictionary(context.Request.Headers.ToDictionary()), body));
            await _answer(context);
        });
        await _server.StartAsync();
        _address = new Uri(_server.Urls.Single() + "/v1/");
    }

    public async Task DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task A_call_goes_below_the_base_address_with_its_id()
    {
        var result = await SendAsync("""{ "path": "orders?notify=true", "body": { "amount": 5 } }""");

        Assert.Equal(CallResult.Accepted("done"), result);
        var (method, url, headers, body) = Assert.Single(_received);
        Assert.Equal(("POST", "/v1/orders?notify=true", """{ "amount": 5 }"""), (method, url, body));
        Assert.Equal("call-1", headers["Idempotency-Key"]);
        Assert.Equal("application/json; charset=utf-8", headers.ContentType);
    }

    [Fact]
    public async Task Text_is_sent_as_it_is()
    {
        await SendAsync("""{ "method": "PUT", "path": "orders/1", "body": "<order name=\"é\"/>", "contentType": "application/xml" }""");

        var (method, _, headers, body) = Assert.Single(_received);
        Assert.Equal(("PUT", "<order name=\"é\"/>"), (method, body));
        Assert.Equal("application/xml; charset=utf-8", headers.ContentType);
    }

    [Theory]
    [InlineData("""{ "body": 1 }""")]
    [InlineData("""{ "path": "orders", "headers": { "Authorization": "Bearer x" } }""")]
    [InlineData("""{ "path": "https://elsewhere.example/orders" }""")]
    [InlineData("""{ "path": "//elsewhere.example/orders" }""")]
    [InlineData("""{ "path": "/orders" }""")]
    [InlineData("""{ "path": "../v2/orders" }""")]
    [InlineData("""{ "path": "%2e%2e/v2/orders" }""")]
    [InlineData("""{ "path": "..\\v2/orders" }""")]
    [InlineData("""{ "path": "orders/..%2f..%2fadmin" }""")]
    [InlineData("""{ "path": "..%5cadmin" }""")]
    [InlineData("""{ "path": "..;x/admin" }""")]
    [InlineData("""{ "path": "orders", "method": "NOT VALID" }""")]
    [InlineData("""{ "path": "orders", "method": "CONNECT" }""")]
    [InlineData("""{ "path": "orders", "body": "\ud800" }""")]
    [InlineData("""{ "path": "orders", "body": "x", "contentType": "nonsense" }""")]
    [InlineData("null")]
    public async Task A_request_that_cannot_be_right_is_not_sent(string request)
    {
        var result = await SendAsync(request);

        Assert.Equal(CallResultKind.Invalid, result.Kind);
        Assert.Empty(_received);
    }

    [Fact]
    public async Task A_refused_connection_means_that_nothing_arrived()
    {
        using var unused = new TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        var address = new Uri($"http://{unused.LocalEndpoint}/");
        unused.Stop();

        Assert.Equal(CallResultKind.Unavailable, (await SendAsync("""{ "path": "orders" }""", new() { BaseAddress = address })).Kind);
    }

    [Fact]
    public async Task A_connection_that_never_opens_means_that_nothing_arrived()
    {
        var result = await SendAsync("""{ "path": "orders" }""", callTimeout: TimeSpan.FromSeconds(1.5), configure: client => client
            .ConfigurePrimaryHttpMessageHandler((handler, _) => ((SocketsHttpHandler)handler).ConnectCallback = async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return Stream.Null;
            }));

        Assert.Equal(CallResultKind.Unavailable, result.Kind);
    }

    [Fact]
    public async Task A_connection_lost_halfway_leaves_the_result_unknown()
    {
        _answer = context =>
        {
            context.Abort();
            return Task.CompletedTask;
        };

        // The module turns an exception into an unknown result.
        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync("""{ "path": "orders" }"""));
        Assert.Single(_received);
    }

    // .NET sends a request without content again when the server closes the connection, and reports only the last attempt.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_without_a_body_leaves_once_when_the_server_closes_the_connection(bool serverGoesDown)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var settings = new PacedHttpSettings { BaseAddress = new Uri($"http://{server.LocalEndpoint}/") };
        var received = 0;
        var serving = Task.Run(async () =>
        {
            while (true)
            {
                using var connection = await server.AcceptTcpClientAsync();
                await connection.GetStream().ReadAtLeastAsync(new byte[4096], 1);
                received++;
                if (serverGoesDown) server.Stop();
            }
        });

        await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync("""{ "path": "orders/1/cancel" }""", settings));

        server.Stop();
        await Assert.ThrowsAnyAsync<Exception>(() => serving);
        Assert.Equal(1, received);
    }

    [Fact]
    public async Task A_redirect_is_not_followed()
    {
        _answer = context =>
        {
            context.Response.Redirect("/v1/elsewhere");
            return Task.CompletedTask;
        };

        Assert.Equal(CallResultKind.Unknown, (await SendAsync("""{ "path": "orders" }""")).Kind);
        Assert.Single(_received);
    }

    [Fact]
    public async Task Handlers_that_the_host_gives_every_client_do_not_repeat_a_call()
    {
        _answer = context =>
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return Task.CompletedTask;
        };

        await SendAsync("""{ "path": "orders" }""", add: services =>
            services.ConfigureHttpClientDefaults(client => client.AddHttpMessageHandler(() => new SendsTwice())));

        Assert.Single(_received);
    }

    [Theory]
    [InlineData("text/plain", 'x', 300 * 1024)]
    [InlineData("text/plain; charset=no-such-charset", 'x', 1)]
    [InlineData("text/plain; charset=utf-7", 'x', 1)]
    // A database can refuse this character in a text.
    [InlineData("application/pdf", '\0', 1)]
    public async Task An_answer_that_cannot_be_kept_is_left_out(string contentType, char character, int length)
    {
        _answer = context =>
        {
            context.Response.ContentType = contentType;
            return context.Response.Body.WriteAsync(Encoding.ASCII.GetBytes(new string(character, length))).AsTask();
        };

        var result = await SendAsync("""{ "path": "orders" }""");

        Assert.Equal((CallResultKind.Accepted, null), (result.Kind, result.Response));
    }

    [Fact]
    public async Task An_endpoint_can_give_its_answers_a_meaning_of_its_own()
    {
        _answer = context =>
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            return context.Response.WriteAsync("order 7 exists");
        };

        var result = await SendAsync("""{ "path": "orders" }""", new()
        {
            BaseAddress = _address,
            Interpret = answer => answer.Status == HttpStatusCode.Conflict ? CallResult.Accepted(answer.Body) : answer.ToResult()
        });

        Assert.Equal(CallResult.Accepted("order 7 exists"), result);
    }

    [Fact]
    public async Task A_connection_adds_credentials_that_never_come_back()
    {
        _answer = context => context.Response.WriteAsync($"you sent {context.Request.Headers.Authorization}");

        var result = await SendAsync("""{ "path": "orders" }""", new() { BaseAddress = _address, Connection = "orders-api" },
            services => services.AddSingleton<IWorkflowHttpConnectionApplier>(new Connections()).AddSingleton<IRuntimeSecretMask>(new SecretMask()));

        Assert.Equal("Bearer s3cret", _received.Single().Headers.Authorization);
        Assert.Equal(CallResult.Accepted("you sent Bearer ***"), result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_its_credentials_a_call_waits(bool hasConnections)
    {
        var result = await SendAsync("""{ "path": "orders" }""", new() { BaseAddress = _address, Connection = "removed" },
            services =>
            {
                if (hasConnections) services.AddSingleton<IWorkflowHttpConnectionApplier>(new Connections()).AddSingleton<IRuntimeSecretMask>(new SecretMask());
            });

        Assert.Equal(CallResultKind.Unavailable, result.Kind);
        Assert.Contains("removed", result.Reason);
        if (hasConnections) Assert.Contains("ConnectionMissing", result.Reason);
        Assert.Empty(_received);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(404, false)]
    [InlineData(503, false)]
    public async Task A_health_check_gets_its_own_path(int status, bool isUp)
    {
        _answer = context =>
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        };
        await using var host = CreateHost(new() { BaseAddress = _address, HealthCheckPath = "health" });
        await using var scope = host.CreateAsyncScope();
        var (endpoint, handler) = host.GetRequiredService<PacedEndpointRegistration>();

        Assert.True(endpoint.HasHealthCheck);
        Assert.Equal(isUp, await ((IPacedHealthCheck)scope.ServiceProvider.GetRequiredService(handler)).IsUpAsync(endpoint, default));
        Assert.Equal(("GET", "/v1/health"), (_received.Single().Method, _received.Single().Url));
    }

    [Fact]
    public void Without_a_health_check_path_there_is_no_health_check()
    {
        using var host = CreateHost(new() { BaseAddress = _address });

        Assert.False(host.GetRequiredService<PacedEndpointRegistration>().Endpoint.HasHealthCheck);
    }

    [Theory]
    [InlineData("https://api.example.com/v1", "Idempotency-Key", null)]
    [InlineData("https://api.example.com/v1/?key=1", "Idempotency-Key", null)]
    [InlineData("https://user:password@api.example.com/", "Idempotency-Key", null)]
    [InlineData("ftp://api.example.com/", "Idempotency-Key", null)]
    [InlineData("/v1/", "Idempotency-Key", null)]
    [InlineData("https://api.example.com/v1/", "not valid", null)]
    [InlineData("https://api.example.com/v1/", "Idempotency-Key", "/health")]
    public void Settings_that_cannot_work_are_refused(string address, string idHeader, string? healthCheckPath) =>
        Assert.Throws<ArgumentException>(() => CreateHost(new()
        {
            BaseAddress = new Uri(address, UriKind.RelativeOrAbsolute), IdHeader = idHeader, HealthCheckPath = healthCheckPath
        }));

    private async Task<CallResult> SendAsync(string request, PacedHttpSettings? settings = null, Action<IServiceCollection>? add = null,
        Action<IHttpClientBuilder>? configure = null, TimeSpan? callTimeout = null)
    {
        await using var host = CreateHost(settings ?? new() { BaseAddress = _address }, add, configure, callTimeout);
        await using var scope = host.CreateAsyncScope();
        var (endpoint, handler) = host.GetRequiredService<PacedEndpointRegistration>();
        using var timeout = new CancellationTokenSource(endpoint.CallTimeout);
        var now = DateTimeOffset.UtcNow;
        return await ((IPacedCallHandler)scope.ServiceProvider.GetRequiredService(handler)).SendAsync(new()
        {
            Id = "call-1", Endpoint = endpoint.Name, RunId = "run", WaitId = "wait", Request = request, CreatedAt = now, ExpiresAt = now, DueAt = now
        }, timeout.Token);
    }

    private static ServiceProvider CreateHost(PacedHttpSettings settings, Action<IServiceCollection>? add = null,
        Action<IHttpClientBuilder>? configure = null, TimeSpan? callTimeout = null)
    {
        var services = new ServiceCollection().AddPersistenceCore("tenant-a");
        var client = services.AddPacedHttpEndpoint(new() { Name = "orders", CallTimeout = callTimeout ?? TimeSpan.FromSeconds(30) }, settings);
        configure?.Invoke(client);
        add?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class SendsTwice : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            (await base.SendAsync(request, cancellationToken)).Dispose();
            return await base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class NoConnection() : Exception("a part of s3cret"), IRuntimeFaultClassification
    {
        public bool IsRetryable => false;
        public string FailureCode => "ConnectionMissing";
    }

    private sealed class Connections : IWorkflowHttpConnectionApplier
    {
        public ValueTask ApplyAsync(HttpRequestMessage request, string name, string tenantId, IRuntimeSecretMask mask, string executionId,
            CancellationToken cancellationToken)
        {
            if ((name, tenantId) != ("orders-api", "tenant-a")) throw new NoConnection();
            mask.Register(executionId, name, "s3cret");
            request.Headers.Authorization = new("Bearer", "s3cret");
            return default;
        }
    }

    private sealed class SecretMask : IRuntimeSecretMask
    {
        private readonly Dictionary<string, string> _values = [];

        public void Register(string activityExecutionId, string referenceName, string value) => _values.Add(activityExecutionId, value);
        public bool HasRegistrations(string activityExecutionId) => _values.ContainsKey(activityExecutionId);
        string IRuntimeSecretMask.Mask(string activityExecutionId, string text) =>
            _values.TryGetValue(activityExecutionId, out var value) ? text.Replace(value, "***") : text;
        public void Release(string activityExecutionId) => _values.Remove(activityExecutionId);
    }
}
