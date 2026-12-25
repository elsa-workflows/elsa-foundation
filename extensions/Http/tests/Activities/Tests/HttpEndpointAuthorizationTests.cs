using System.Text;
using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Routing;
using Elsa.Api.AspNetCore;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Activities.Http.Tests.HttpEndpointAuthorizationFixture;

namespace Elsa.Activities.Http.Tests;

/// <summary>Who gets through to a workflow at a protected HTTP Endpoint, over the ASP.NET Core authentication pipeline.</summary>
public sealed class HttpEndpointAuthorizationTests
{
    [Theory]
    [InlineData(false, null, null, 202)]
    [InlineData(false, " ", null, 202)]
    [InlineData(true, null, null, 401)]
    [InlineData(true, null, "guest", 202)]
    [InlineData(true, ClerksPolicy, null, 401)]
    [InlineData(true, ClerksPolicy, "guest", 403)]
    [InlineData(true, ClerksPolicy, "clerk", 202)]
    [InlineData(false, ClerksPolicy, null, 401)]
    [InlineData(false, ClerksPolicy, "guest", 403)]
    [InlineData(true, "anyone", null, 401)]
    [InlineData(true, "unregistered", "clerk", 500)]
    [InlineData(false, "unregistered", "clerk", 500)]
    [InlineData(true, UnknownSchemePolicy, "clerk", 500)]
    public async Task Only_a_permitted_caller_reaches_the_workflow(bool authorize, string? policy, string? role, int status)
    {
        foreach (var starts in new[] { true, false })
        {
            var edge = new Edge();
            await edge.ServeAsync(starts, authorize, policy);

            var body = new ReadRecorder();
            var response = await edge.PostAsync(role, body);

            Assert.Equal(status, response.StatusCode);
            Assert.Equal(status == 202 ? 1 : 0, edge.Events.Keys.Count);
            Assert.Equal(status == 202, body.WasRead);
        }
    }

    [Theory]
    [InlineData(null, 401)]
    [InlineData("guest", 403)]
    [InlineData("clerk", 202)]
    public async Task A_browser_with_a_sign_in_cookie_gets_an_answer_and_not_a_redirect(string? role, int status)
    {
        var edge = new Edge();
        await edge.ServeAsync(starts: true, authorize: true, CookieClerksPolicy);

        var response = await edge.PostAsync(role: null, cookie: role is null ? null : await edge.SignInAsync(role));

        Assert.Equal(status, response.StatusCode);
    }

    [Fact]
    public async Task A_policy_that_disappeared_from_the_host_is_named_in_the_log_and_not_in_the_response()
    {
        var edge = new Edge();
        await edge.ServeAsync(starts: true, authorize: true, "unregistered");

        var response = await edge.PostAsync("clerk");

        Assert.Contains(edge.Log.Errors, message => message.Contains("'unregistered'", StringComparison.Ordinal));
        Assert.DoesNotContain("unregistered", Encoding.UTF8.GetString(((MemoryStream)response.Body).ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "default authorization policy")]
    [InlineData(ClerksPolicy, "'clerks'")]
    public async Task A_host_without_sign_in_says_which_policy_it_cannot_enforce(string? policy, string named)
    {
        var refusal = await new Edge(canSignIn: false).Index.AdmitAsync([Edge.Endpoint(starts: true, authorize: true, policy)]);

        Assert.Contains(named, refusal?.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, null, true, null)]
    [InlineData(true, ClerksPolicy, true, null)]
    [InlineData(false, null, false, null)]
    [InlineData(true, null, false, "http.route.sign-in-unavailable")]
    [InlineData(false, ClerksPolicy, false, "http.route.sign-in-unavailable")]
    [InlineData(true, UnknownSchemePolicy, true, "http.route.sign-in-unavailable")]
    [InlineData(true, "unregistered", true, "http.route.unknown-policy")]
    [InlineData(false, "unregistered", true, "http.route.unknown-policy")]
    public async Task Publication_is_refused_when_the_host_cannot_protect_the_endpoint(bool authorize, string? policy, bool canSignIn, string? code)
    {
        var edge = new Edge(canSignIn);

        Assert.Equal(code, (await edge.Index.AdmitAsync([Edge.Endpoint(starts: false, authorize, policy)]))?.Code);
    }

    private sealed class Edge
    {
        private readonly ServiceProvider _services;
        private readonly RequestDelegate _pipeline;
        internal readonly Recorder Events = new();
        internal readonly ErrorLog Log = new();
        internal readonly HttpWorkflowTriggerIndex Index;

        internal Edge(bool canSignIn = true)
        {
            var services = Services(canSignIn);
            services.AddSingleton<ILoggerProvider>(Log);
            _services = services.BuildServiceProvider();
            var authorization = _services.GetRequiredService<HttpEndpointAuthorization>();
            Index = new(new RuntimeTriggerCapabilities(true) { ServedRequestStarts = true, ServedRequestWaits = true }, authorization);
            var handler = new HttpWorkflowRequestHandler(Index, new HttpWorkflowDelivery(Events, Index), authorization,
                new WorkflowHttpEndpointSettings("/workflows", TimeSpan.FromSeconds(30), 1024, (_, _, _) => ValueTask.CompletedTask));
            var app = new ApplicationBuilder(_services);
            app.UseAuthentication();
            app.Run(context => handler.HandleAsync(context, "/workflows"));
            _pipeline = app.Build();
        }

        internal static ServedTrigger Endpoint(bool starts, bool authorize, string? policy)
        {
            var inputs = new Dictionary<string, JsonElement>
            {
                [nameof(HttpEndpoint.Path)] = JsonSerializer.SerializeToElement("orders"),
                [nameof(HttpEndpoint.SupportedMethods)] = JsonSerializer.SerializeToElement(new[] { "POST" }),
                [nameof(HttpEndpoint.CanStartWorkflow)] = JsonSerializer.SerializeToElement(starts),
                [nameof(HttpEndpoint.Authorize)] = JsonSerializer.SerializeToElement(authorize),
                [nameof(HttpEndpoint.Policy)] = JsonSerializer.SerializeToElement(policy)
            };
            return new("definition", "workflow", "endpoint", HttpEndpoint.ActivityType, inputs, inputs.Keys.ToHashSet(), starts);
        }

        internal async Task ServeAsync(bool starts, bool authorize, string? policy)
        {
            var endpoint = Endpoint(starts, authorize, policy);
            var check = Index.Check([endpoint], []);
            Assert.Empty(check.Refusals);
            await Index.ApplyAsync([starts ? endpoint with { Start = check.Starts["endpoint"], ServedStart = "served" } : endpoint], 1);
        }

        /// <summary>Signs in and returns the cookie that the browser sends from then on.</summary>
        internal async Task<string> SignInAsync(string role)
        {
            await using var scope = _services.CreateAsyncScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            await context.SignInAsync(CookieScheme, Caller(role, CookieScheme));
            return context.Response.Headers.SetCookie.ToString().Split(';')[0];
        }

        internal async Task<HttpResponse> PostAsync(string? role, Stream? body = null, string? cookie = null)
        {
            await using var scope = _services.CreateAsyncScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = "POST";
            context.Request.Path = "/workflows/orders";
            context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = "/workflows/orders";
            context.Request.ContentType = "text/plain";
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
            context.Request.Body = body ?? new MemoryStream();
            context.Response.Body = new MemoryStream();
            if (role is not null) context.Request.Headers[RoleHeader] = role;
            if (cookie is not null) context.Request.Headers.Cookie = cookie;
            await _pipeline(context);
            return context.Response;
        }
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class ReadRecorder() : MemoryStream("body"u8.ToArray())
    {
        internal bool WasRead { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WasRead = true;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class Recorder : IWorkflowEvents
    {
        internal List<string> Keys { get; } = [];

        public ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options, CancellationToken cancellationToken = default)
        {
            Keys.Add(key);
            return ValueTask.FromResult(new EventReply(EventReplyStatus.Accepted, RunId: "run"));
        }
    }

    private sealed class ErrorLog : ILoggerProvider, ILogger
    {
        internal List<string> Errors { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Error;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Errors.Add(formatter(state, exception));
        }

        public void Dispose() { }
    }
}
