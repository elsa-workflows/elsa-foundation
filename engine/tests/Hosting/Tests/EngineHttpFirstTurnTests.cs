using System.Net;
using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A request that starts a workflow stores the run and its first turn in one transaction.</summary>
[Trait("Database", "Server")]
public sealed class EngineHttpFirstTurnTests
{
    [SkippableFact]
    public async Task A_run_that_answers_in_its_first_turn_is_stored_once()
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");

        Assert.Equal((HttpStatusCode.OK, "hello"), await fixture.Host.AskAsync("greeting"));

        await fixture.AssertFirstTurnSharedItsCommitAsync();
    }

    [SkippableFact]
    public async Task A_run_that_calls_out_stores_its_job_with_its_start_and_answers_later()
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(Endpoint("caller", SendHttp("send",
            [Literal("Url", fixture.Host.AddressOf("greeting"), "Uri"), Literal("Method", "POST", "String")]), Respond("called")));

        Assert.Equal((HttpStatusCode.OK, "called"), await fixture.Host.AskAsync("caller"));

        await fixture.AssertFirstTurnSharedItsCommitAsync(runs: 2);
    }

    [SkippableFact]
    public async Task A_run_that_waits_stores_its_wait_with_its_start()
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(Order());

        await fixture.Host.StartAsync("order", role: null);

        await fixture.AssertFirstTurnSharedItsCommitAsync();
    }

    [SkippableFact]
    public async Task A_run_that_fails_in_its_first_turn_is_stored_as_faulted()
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(Endpoint("broken", Node("fault", Types.Fault, [Literal("Message", "Out of stock.", "String")])));

        var (status, _) = await fixture.Host.AskAsync("broken");

        Assert.Equal(HttpStatusCode.InternalServerError, status);
        await fixture.AssertFirstTurnSharedItsCommitAsync();
        Assert.Equal(1, await fixture.CountFaultedAsync());
    }

    [SkippableFact]
    public async Task A_message_that_arrives_twice_starts_one_run()
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(Order());

        var first = await fixture.Host.DeliverAsync("order", "message-1");
        var second = await fixture.Host.DeliverAsync("order", "message-1");

        Assert.Equal(EventReplyStatus.Accepted, first.Status);
        Assert.NotNull(first.RunId);
        Assert.Equal(first, second);
        await fixture.AssertFirstTurnSharedItsCommitAsync();
    }

    private static WorkflowExecutable Order() => ExecutableOf("order", "order", Sequence("sequence", Start("order", "Async"),
        Node("approve", Types.HttpEndpoint, [Literal("Path", "approvals"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", false, "Boolean")])));

    private static WorkflowExecutable Endpoint(string path, params ExecutableNode[] steps) =>
        ExecutableOf(path, path, Sequence("sequence", [Start(path, "Sync"), .. steps]));

    private static ExecutableNode Start(string path, string mode) => Node("start", Types.HttpEndpoint,
        [Literal("Path", path), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true, "Boolean"), Literal("ResponseMode", mode, "String")]);

    private static ExecutableNode Respond(string body) => Node("respond", Types.WriteHttpResponse, [Literal("Body", body, "String")]);

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly EngineTestStores _stores;
        private (int Runs, int Shared) _before;

        private Fixture(EngineTestStores stores, EngineHttpHost host) => (_stores, Host) = (stores, host);

        internal EngineHttpHost Host { get; }

        internal static async Task<Fixture> StartAsync()
        {
            ServerTestDatabase.RequirePostgreSql();
            var stores = await EngineTestStores.CreateSharedAsync(CancellationToken.None);
            return new(stores, await EngineHttpHost.StartAsync(stores));
        }

        /// <summary>An owner that holds no partition yet leaves the start to the ordinary way, so the tests begin after the first one that it took.</summary>
        internal async Task UntilAnOwnerTakesStartsAsync(string path)
        {
            for (var attempt = 0; ; attempt++)
            {
                await Host.AskAsync(path);
                _before = await CountAsync();
                if (_before.Shared > 0) return;
                Assert.True(attempt < 200, "No owner took a start.");
                await Task.Delay(100);
            }
        }

        /// <summary>Asserts that exactly <paramref name="runs"/> runs were added since, each in one transaction with what its first turn left.</summary>
        internal async Task AssertFirstTurnSharedItsCommitAsync(int runs = 1) =>
            Assert.Equal((_before.Runs + runs, _before.Shared + runs), await CountAsync());

        internal async Task<int> CountFaultedAsync()
        {
            await using var engine = ServerTestDatabase.OpenEngine(_stores.Runtime);
            return await engine.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "elsa_engine_actor" WHERE "Status" = {(int)Elsa.Actors.Durable.InstanceStatus.Faulted}""").SingleAsync();
        }

        private async Task<(int Runs, int Shared)> CountAsync()
        {
            await using var engine = ServerTestDatabase.OpenEngine(_stores.Runtime);
            var shared = await engine.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM "elsa_engine_root" birth
                WHERE EXISTS (SELECT 1 FROM "elsa_engine_journal" entry WHERE entry."Actor" = birth."Actor" AND entry.xmin = birth.xmin)
                """).SingleAsync();
            return (await engine.RootBirthRows().CountAsync(), shared);
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await _stores.DisposeAsync();
        }
    }
}
