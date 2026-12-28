using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Activities.Http.Routing;
using Elsa.Api.AspNetCore;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static Elsa.Activities.Http.Tests.HttpEndpointAuthorizationFixture;

namespace Elsa.Activities.Http.Tests;

/// <summary>The route of one HTTP Endpoint, over the ASP.NET Core pipeline, and the workflow messages that come through it.</summary>
internal sealed class HttpWorkflowEdge
{
    private readonly ServiceProvider _services;
    private readonly RequestDelegate _pipeline;
    internal readonly Recorder Events = new();
    internal readonly ErrorLog Log = new();
    internal readonly HttpWorkflowTriggerIndex Index;

    internal HttpWorkflowEdge(bool canSignIn = true, long maxRequestBodyBytes = 1024)
    {
        var services = Services(canSignIn);
        services.AddSingleton<ILoggerProvider>(Log);
        _services = services.BuildServiceProvider();
        var authorization = _services.GetRequiredService<HttpEndpointAuthorization>();
        Index = new(new RuntimeTriggerCapabilities(true) { ServedRequestStarts = true, ServedRequestWaits = true }, authorization);
        var handler = new HttpWorkflowRequestHandler(Index, new HttpWorkflowDelivery(Events, Index), authorization,
            new WorkflowHttpEndpointSettings("/workflows", TimeSpan.FromSeconds(30), maxRequestBodyBytes, (_, _, _) => ValueTask.CompletedTask));
        var app = new ApplicationBuilder(_services);
        app.UseAuthentication();
        app.Run(context => handler.HandleAsync(context, "/workflows"));
        _pipeline = app.Build();
    }

    internal static ServedTrigger Endpoint(bool starts, bool authorize = false, string? policy = null, long? requestSizeLimit = null)
    {
        var inputs = new Dictionary<string, JsonElement>
        {
            [nameof(HttpEndpoint.Path)] = JsonSerializer.SerializeToElement("orders"),
            [nameof(HttpEndpoint.SupportedMethods)] = JsonSerializer.SerializeToElement(new[] { "POST" }),
            [nameof(HttpEndpoint.CanStartWorkflow)] = JsonSerializer.SerializeToElement(starts),
            [nameof(HttpEndpoint.Authorize)] = JsonSerializer.SerializeToElement(authorize),
            [nameof(HttpEndpoint.Policy)] = JsonSerializer.SerializeToElement(policy),
            [nameof(HttpEndpoint.RequestSizeLimit)] = JsonSerializer.SerializeToElement(requestSizeLimit)
        };
        return new("definition", "workflow", "endpoint", HttpEndpoint.ActivityType, inputs, inputs.Keys.ToHashSet(), starts);
    }

    internal async Task ServeAsync(ServedTrigger endpoint)
    {
        var check = Index.Check([endpoint], []);
        Assert.Empty(check.Refusals);
        await Index.ApplyAsync([endpoint.StartsRun ? endpoint with { Start = check.Starts["endpoint"], ServedStart = "served" } : endpoint], 1);
    }

    internal async Task<HttpResponse> PostAsync(Stream body, Action<HttpRequest>? configure = null)
    {
        await using var scope = _services.CreateAsyncScope();
        var context = Post("/workflows/orders", body, configure);
        context.RequestServices = scope.ServiceProvider;
        await _pipeline(context);
        return context.Response;
    }

    internal static DefaultHttpContext Post(string path, Stream body, Action<HttpRequest>? configure)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = path;
        context.Features.GetRequiredFeature<IHttpRequestFeature>().RawTarget = path;
        context.Request.ContentType = "text/plain";
        context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        context.Request.Body = body;
        context.Response.Body = new MemoryStream();
        configure?.Invoke(context.Request);
        return context;
    }

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    internal sealed class Recorder : IWorkflowEvents
    {
        internal List<string> Keys { get; } = [];
        internal JsonElement? Payload { get; private set; }

        public ValueTask PublishAsync(string key, JsonElement? payload, PublishOptions options, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<EventReply> RequestAsync(string key, JsonElement? payload, RequestOptions options, CancellationToken cancellationToken = default)
        {
            Keys.Add(key);
            Payload = payload;
            return ValueTask.FromResult(new EventReply(EventReplyStatus.Accepted, RunId: "run"));
        }
    }

    internal sealed class ErrorLog : ILoggerProvider, ILogger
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
