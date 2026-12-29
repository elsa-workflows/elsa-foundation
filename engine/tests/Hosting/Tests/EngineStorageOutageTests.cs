using Elsa.Actors.Hosting;
using Elsa.Workflows.Engine.Serving;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Api.Capabilities;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Recovery;
using Elsa.Workflows.Runtime.Services.Values;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>What the run API answers while its database is away for a moment.</summary>
public sealed class EngineStorageOutageTests
{
    private const string Tenant = "default";
    private const string Run = "/runtime/workflows/instances/run";

    [Theory]
    [InlineData("GET", "/runtime/workflows/instances/page")]
    [InlineData("GET", "/runtime/workflows/instances")]
    [InlineData("GET", Run)]
    [InlineData("GET", Run + "/activity-executions")]
    [InlineData("GET", Run + "/activity-executions/f1")]
    [InlineData("GET", Run + "/history")]
    [InlineData("GET", Run + "/history/occurrences")]
    [InlineData("GET", Run + "/history/live")]
    [InlineData("GET", Run + "/park")]
    [InlineData("GET", Run + "/recovery")]
    [InlineData("POST", Run + "/recovery")]
    [InlineData("POST", Run + "/cancel")]
    [InlineData("DELETE", Run)]
    [InlineData("GET", Run + "/activity-executions/f1/value-evidence/1-0/payload")]
    [InlineData("DELETE", Run + "/activity-executions/f1/value-evidence/1-0/payload")]
    public async Task A_short_outage_asks_the_caller_to_try_again(string method, string path)
    {
        var lost = new LostConnection();
        // Entity Framework wraps what PostgreSQL calls temporary in an InvalidOperationException.
        foreach (var failure in new Exception[] { lost, new InvalidOperationException("Likely due to a transient failure.", lost), new TimeoutException() })
        {
            var log = new Warnings();
            using var response = await SendAsync(new FailingReads(_ => throw failure), method, path, log: log);
            AssertTryAgain(response);
            Assert.True(log.Count > 0, "an operator can find the outage in the log");
        }
    }

    [Theory]
    [InlineData("GET", Run + "/history/live")]
    [InlineData("GET", Run + "/park")]
    [InlineData("GET", Run + "/recovery")]
    [InlineData("POST", Run + "/recovery")]
    [InlineData("POST", Run + "/cancel")]
    [InlineData("DELETE", Run)]
    public async Task A_database_that_does_not_answer_in_time_is_away_too(string method, string path)
    {
        using var response = await SendAsync(new FailingReads(token => Task.Delay(Timeout.Infinite, token)), method, path, new HurriedClock());
        AssertTryAgain(response);
    }

    // A POST can have been carried out before the connection was lost, so its answer doesn't invite an automatic retry.
    private static void AssertTryAgain(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(response.RequestMessage!.Method == HttpMethod.Post ? null : TimeSpan.FromSeconds(1), response.Headers.RetryAfter?.Delta);
    }

    [Theory]
    [InlineData(Run)]
    [InlineData(Run + "/history")]
    [InlineData(Run + "/park")]
    public async Task A_defect_is_not_an_outage(string path)
    {
        using var response = await SendAsync(new FailingReads(_ => throw new InvalidOperationException("A bug.")), "GET", path);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    private static async Task<HttpResponseMessage> SendAsync(FailingReads reads, string method, string path,
        TimeProvider? clock = null, Warnings? log = null)
    {
        const string scheme = "EngineExecuteFixture";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        if (log is not null) builder.Logging.AddProvider(log);
        builder.Services.AddSingleton(clock ?? TimeProvider.System);
        builder.Services.AddAuthentication(scheme)
            .AddScheme<AuthenticationSchemeOptions, EnginePublishedExecuteTests.FixtureAuthentication>(scheme, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddFoundationIdentityAbstractions(options => options.NormalizedAuthenticationTypes = new HashSet<string> { scheme });
        new ApiCapabilitiesFeature().ConfigureServices(builder.Services);
        builder.Services.AddPersistenceCore();
        builder.Services.AddSingleton<IRuntimeRecoveryContinuationCodec, HmacRuntimeRecoveryContinuationCodec>();
        builder.Services.AddSingleton<IWorkflowExecutableStore, InMemoryWorkflowExecutableStore>();
        builder.Services.AddSingleton<IRuntimeDurableValueStorageDriverRegistry>(new RuntimeDurableValueStorageDriverRegistry([]));
        builder.Services.AddSingleton<IWorkflowExecutableSourceReferenceStore, InMemoryWorkflowExecutableSourceReferenceStore>();
        builder.Services.AddSingleton(new EngineRuns(EmbeddedActorTenant.Bind(Tenant), _ => ValueTask.FromResult<IActorReads>(reads)));
        builder.Services.AddSingleton(new EngineOperatorIngress((_, _) => throw new NotSupportedException(), _ => throw new NotSupportedException()));
        var feature = new WorkflowsRuntimeApiFeature();
        feature.ConfigureServices(builder.Services);
        feature.PostConfigureServices(builder.Services);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        feature.MapEndpoints(app, app.Environment);
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new(Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses)) };
        using var request = new HttpRequestMessage(new(method), path);
        if (request.Method == HttpMethod.Post) request.Content = JsonContent.Create(new { token = "selected" });
        request.Headers.Add("X-Fixture-Subject", "caller");
        request.Headers.Add("X-Fixture-Tenant", Tenant);
        foreach (var grant in new[] { "Read", "Manage", "Inspect", "Resolve-Payload" }) request.Headers.Add("X-Fixture-" + grant, "yes");
        return await client.SendAsync(request);
    }

    private sealed class LostConnection : DbException
    {
        public override bool IsTransient => true;
    }

    /// <summary>Lets every deadline pass almost at once.</summary>
    private sealed class HurriedClock : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime > TimeSpan.Zero ? TimeSpan.FromMilliseconds(50) : dueTime, period);
    }

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        private int _count;

        internal int Count => Volatile.Read(ref _count);

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning && exception is not null) Interlocked.Increment(ref _count);
        }

        public void Dispose() { }
    }

    private sealed class FailingReads(Func<CancellationToken, Task> fail) : IActorReads
    {
        public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            FailAsync<ActorView?>(cancellationToken);

        public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null,
            CancellationToken cancellationToken = default) => FailAsync<Page<ActorView>>(cancellationToken);

        public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
            CancellationToken cancellationToken = default) => FailAsync<Page<JournalEntry>>(cancellationToken);

        public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
            CancellationToken cancellationToken = default) => FailAsync<Page<DeliveryView>>(cancellationToken);

        private async ValueTask<T> FailAsync<T>(CancellationToken cancellationToken)
        {
            await fail(cancellationToken);
            throw new InvalidOperationException("The read did not fail.");
        }
    }
}
