using System.Net;
using System.Text.Json.Nodes;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Nodes;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Contract = Elsa.Workflows.Engine.Contracts;
using LiveRequest = Elsa.Workflows.Engine.Durable.Request;
using LiveWorkflowActor = Elsa.Workflows.Engine.Model.WorkflowActors.WorkflowActor;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class PostgresLiveRemoteHttpChecks
{
    internal static async Task<int> RunAsync()
    {
        var frames = new PostgresReplyFrames(new byte[32]);
        var channel = frames.Channel("wire-limit");
        var fits = new Reply("accepted", "answer", LiveRequest.Response, new string('π', 682 * 4_096));
        var wideName = new JsonObject { [new string('n', 6 * 1024 * 1024)] = true };
        Check(frames.Encode(channel, fits).Length > 3_000 && frames.Encode(channel, fits with { Item = wideName }).Length > 1_000,
            "wire-legal Unicode text and long JSON names fit within the byte limit");
        JsonNode? deep = null;
        for (var depth = 0; depth < 64; depth++) deep = new JsonArray(deep);
        var refusedDepth = false;
        try { frames.Encode(channel, fits with { Item = deep }); }
        catch (System.Text.Json.JsonException error) when (error.InnerException is InvalidOperationException) { refusedDepth = true; }
        Check(refusedDepth, "the producer refuses a nested reply that cannot pass the receiver's wire depth");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var stop = timeout.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Supply a fresh PostgreSQL database.");
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open() => PostgresPreviewHosting.CreateShippedContext(options, LiveWorkflowActor.ActorType);
        var ownerConnection = new NpgsqlConnectionStringBuilder(connection)
        {
            ApplicationName = "elsa-live-reply-owner",
            MaxPoolSize = 1,
            Timeout = 3
        };
        var ownerOptions = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(ownerConnection.ConnectionString).Options;
        await using var db = Open();
        Check(await PostgresFixtureDatabase.IsEmptyAsync(db, stop), "the PostgreSQL database is empty");
        var store = new EfStore(Open, postgres: true);
        await ProductStore.PrepareAsync(Open, stop);

        const string owner = "a-workflow-owner";
        const string caller = "z-http-caller";
        var scope = ContractScopes.Bind("postgres-live-replies");
        var body = new string('π', 96 * 1024);
        var http = new ShippedHttp(new(Schedules: false, Children: false, RequestWaits: false), TimeSpan.FromSeconds(10));
        var serving = http.Serving;
        await ServeAsync("reply", Sequence("main", Endpoint("reply"), Respond(202, body)));
        await ServeAsync("end-only", Sequence("main", Endpoint("end-only")));
        await ServeAsync("mapped-http", Node("flow", Types.Flowchart, structure: Structure("elsa.flowchart.structure", new
        {
            startNodeId = "open",
            connections = new[] { new { source = new { nodeId = "open", port = "Done" }, target = new { nodeId = "answer" } } }
        }), slots: [Slot("Flowchart.Activities", Endpoint("flowchart"), Respond(201, "mapped flowchart"))]));
        var model = new LiveWorkflowActor([new NativeExecutionModel(serving.Registry, new FixtureNativeOptions { RunRegisteredLeaf = TestActivity.RunAsync })]);
        var loops = new LoopOptions { BalanceEvery = TimeSpan.FromMilliseconds(125), PollInterval = TimeSpan.FromMilliseconds(25) };
        var edge = PostgresPreviewHosting.CreateRequests(Open, caller, model.Type);
        var ownerEdge = PostgresPreviewHosting.CreateRequests(Open, owner, model.Type);
        var foundation = await PostgresPreviewHosting.OpenFoundationAsync(Open, model.Type, edge, cancellationToken: stop);
        void Escalate(string message) => throw new InvalidOperationException(message);
        var refusedWire = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushTimedOut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var first = await PostgresPreviewHosting.StartAsync(Open, owner, model, Escalate, loops, stop,
            onFault: error =>
            {
                if (error is InvalidDataException) refusedWire.TrySetResult();
                if (error is TimeoutException) flushTimedOut.TrySetResult();
            }, requests: ownerEdge);
        while (await db.Partitions.AsNoTracking().Where(row => row.Id == 0).Select(row => row.Owner).SingleAsync(stop) != owner)
            await Task.Delay(25, stop);
        await using var second = await PostgresPreviewHosting.StartAsync(Open, caller, model, Escalate, loops, stop,
            onFault: error => Console.WriteLine($"receiver: {error.GetType().Name}: {error.Message}"), requests: edge);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.Sources.Clear();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        await using var application = builder.Build();
        http.Map(application, scope, foundation);
        await application.StartAsync(stop);
        using var client = new HttpClient { BaseAddress = new Uri(application.Urls.Single()) };
        using var delivered = await client.PostAsync(ShippedHttp.BasePath + "/reply", new StringContent(""), stop);
        var received = await delivered.Content.ReadAsStringAsync(stop);
        Check(delivered.StatusCode == HttpStatusCode.Accepted && received == body,
            $"the live HTTP response reconstructs all notification frames in order (HTTP {(int)delivered.StatusCode}, {received.Length} characters)");
        var run = new Contract.ActorRef(delivered.Headers.GetValues(ShippedHttp.WorkflowInstanceIdHeader).Single());
        var actor = await foundation.GetAsync(scope, run, stop);
        var checkpoint = await store.ReadFirstRootAsync(scope.Tenant, run.Id, stop);
        if (checkpoint is not { Revision: 1, TerminalRevision: 1, Status: InstanceStatus.Finished })
            throw new InvalidOperationException("The remote response must have one committed terminal checkpoint.");
        Check(actor is { Header.Status: Contract.ActorStatus.Finished } &&
            await db.Partitions.AsNoTracking().Where(row => row.Id == 0).Select(row => row.Owner).SingleAsync(stop) == owner &&
            !await db.Messages.AsNoTracking().AnyAsync(row => row.Target == checkpoint.Actor.Id && row.ReplyTo != null, stop),
            "the remote owner committed once and cleared the live route before delivery");

        using var mapped = await client.PostAsync(ShippedHttp.BasePath + "/flowchart", new StringContent(""), stop);
        Check(mapped.StatusCode == HttpStatusCode.Created && await mapped.Content.ReadAsStringAsync(stop) == "mapped flowchart" &&
            mapped.Headers.GetValues(ShippedHttp.WorkflowInstanceIdHeader).Single() is { } mappedId &&
            await store.ReadFirstRootAsync(scope.Tenant, mappedId, stop) is { Status: InstanceStatus.Finished, TerminalRevision: 1 } &&
            await db.Partitions.AsNoTracking().Where(row => row.Id == 0).Select(row => row.Owner).SingleAsync(stop) == owner,
            "the mapped Flowchart answers through the actual carrier after its remote owner commits");
        using var endOnly = await client.PostAsync(ShippedHttp.BasePath + "/end-only", new StringContent(""), stop);
        Check(endOnly.StatusCode == HttpStatusCode.NoContent && endOnly.Headers.Contains(ShippedHttp.WorkflowInstanceIdHeader),
            "an actor that ends without emitting still answers with its committed terminal status");

        var deadline = await edge.ReadClockAsync(stop) + 10_000;
        var remoteWait = edge.Pending.OpenBound("remote-handoff", deadline, scope.Tenant, ambient: null);
        var localWait = edge.Pending.OpenBound("local-reset", deadline, scope.Tenant, ambient: null);
        Reply Lose(LiveRequest request) => new(request.Registration, "lost", null, null, Error: "lost") { Tenant = scope.Tenant };
        var ownerTransport = (IReplyTransport)ownerEdge;
        ownerTransport.Send(caller, Lose(remoteWait));
        ownerTransport.Send(caller, new(remoteWait.Registration, "answer", LiveRequest.Response, "successor") { Tenant = scope.Tenant });
        ((IReplyTransport)edge).Send(caller, Lose(localWait));
        Check((await edge.Pending.CompletionOf(remoteWait).WaitAsync(stop)).Item is "successor" &&
              (await edge.Pending.CompletionOf(localWait).WaitAsync(stop)).Error == "lost",
            "remote handoff keeps the receiving wait open and local reset ends it");

        // A run's own state is at most as large as a reply, so only the carrier itself can be given one over its limit.
        var oversizedWait = edge.Pending.OpenBound("oversized", deadline, scope.Tenant, ambient: null);
        ownerTransport.Send(caller, new(oversizedWait.Registration, "oversized", LiveRequest.Response, new string('π', 3 * 1024 * 1024)) { Tenant = scope.Tenant });
        await refusedWire.Task.WaitAsync(stop);
        ownerTransport.Send(caller, new(oversizedWait.Registration, "answer", LiveRequest.Response, "after") { Tenant = scope.Tenant });
        Check((await edge.Pending.CompletionOf(oversizedWait).WaitAsync(stop)).Item is "after",
            "a reply over the carrier's byte limit is refused and reported, and the next one still arrives");

        using (var narrowStop = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            var narrow = await PostgresReplyRelay.OpenAsync(OpenOwner, "single-connection-relay", _ => { }, onFault: null, stop);
            var listening = narrow.RunAsync(narrowStop.Token);
            try
            {
                await narrow.ReadyAsync(stop);
                var pending = edge.Pending.OpenBound("single-pool", deadline, scope.Tenant, ambient: null);
                narrow.Send(caller, new(pending.Registration, "answer", LiveRequest.Response, "one connection") { Tenant = scope.Tenant });
                Check((await edge.Pending.CompletionOf(pending).WaitAsync(TimeSpan.FromSeconds(5), stop)).Item is "one connection",
                    "the listener and publisher share a pool of one when the context opens its own connection");
            }
            finally
            {
                await narrowStop.CancelAsync();
                await listening;
            }
        }

        var stall = new StalledValue();
        ownerTransport.Send(caller, new("detached", "stalled", LiveRequest.Response, stall) { Tenant = scope.Tenant });
        try
        {
            await stall.Entered.Task.WaitAsync(stop);
            await first.StopAsync(stop).AsTask().WaitAsync(TimeSpan.FromSeconds(6), stop);
            Check(flushTimedOut.Task.IsCompletedSuccessfully && await db.Partitions.AsNoTracking().Where(row => row.Id == 0)
                .Select(row => row.Owner).SingleAsync(stop) != owner,
                "a stalled reply publisher cannot hold shutdown after durable ownership is released");
        }
        finally { stall.Release.TrySetResult(); }

        await application.StopAsync(stop);
        return 0;

        KernelDb OpenOwner()
        {
            var context = KernelDb.ForRoots(ownerOptions);
            try
            {
                context.Database.OpenConnection();
                return context;
            }
            catch
            {
                context.Dispose();
                throw;
            }
        }

        ValueTask ServeAsync(string workflow, ExecutableNode root) =>
            http.ServeAsync(ExecutableOf(workflow, workflow, root), stop);

        static ExecutableNode Endpoint(string path) => Node("open", Types.HttpEndpoint,
            [Literal("Path", path), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true, "Boolean")]);

        static ExecutableNode Respond(int status, string text) => Node("answer", Types.WriteHttpResponse,
            [Literal("StatusCode", status, "Int32"), Literal("Body", text)]);
    }

    private sealed class StalledValue
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Value
        {
            get
            {
                Entered.TrySetResult();
                Release.Task.GetAwaiter().GetResult();
                return "released";
            }
        }
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
