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
    public async Task Values_that_the_first_turn_records_are_stored_with_the_start()
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(WithValueRecording(Endpoint("recorded", Respond("noted"))));

        Assert.Equal((HttpStatusCode.OK, "noted"), await fixture.Host.AskAsync("recorded"));

        await fixture.AssertFirstTurnSharedItsCommitAsync();
        Assert.NotEqual(0, await fixture.CountRecordedValuesAsync());
    }

    [SkippableFact]
    public async Task A_workflow_that_allows_one_run_at_a_time_is_admitted_before_its_first_turn()
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(WithActivationStrategy(Order(), "Singleton"));

        await fixture.Host.StartAsync("order", role: null);

        Assert.Equal(HttpStatusCode.Conflict, (await fixture.Host.AskAsync("order")).Status);
        await fixture.AssertFirstTurnSharedItsCommitAsync(runs: 1, shared: 0);
    }

    [SkippableFact]
    public async Task A_request_over_the_limit_is_told_when_to_try_again()
    {
        await using var fixture = await Fixture.StartAsync(startsPerSecond: 2);
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => fixture.Host.AskForRoomAsync("greeting")));

        Assert.Contains((HttpStatusCode.OK, false), answers);
        Assert.Contains((HttpStatusCode.TooManyRequests, true), answers);
        Assert.All(answers, answer => Assert.True(answer is (HttpStatusCode.OK, false) or (HttpStatusCode.TooManyRequests, true), $"{answer}"));
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_message_that_arrives_twice_starts_one_run(bool admittedFirst)
    {
        await using var fixture = await Fixture.StartAsync();
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(Order());

        // A caller that takes its answer before the commit always gets the ordinary way.
        var first = await fixture.Host.DeliverAsync("order", "message-1", beforeCommit: admittedFirst);
        var second = await fixture.Host.DeliverAsync("order", "message-1");

        Assert.Equal(EventReplyStatus.Accepted, first.Status);
        Assert.NotNull(first.RunId);
        Assert.Equal(first, second);
        await fixture.AssertFirstTurnSharedItsCommitAsync(runs: 1, shared: admittedFirst ? 0 : 1);
    }

    [SkippableFact]
    public async Task A_request_in_a_workload_class_gets_its_answer_from_the_workers_of_the_class()
    {
        await using var fixture = await Fixture.StartAsync(classOfRequests: "web");
        await fixture.Host.PublishAsync(Endpoint("greeting", Respond("hello")));
        await fixture.UntilAnOwnerTakesStartsAsync("greeting");
        await fixture.Host.PublishAsync(Endpoint("caller", SendHttp("send",
            [Literal("Url", fixture.Host.AddressOf("greeting"), "Uri"), Literal("Method", "POST", "String")]), Respond("called")));

        Assert.Equal((HttpStatusCode.OK, "called"), await fixture.Host.AskAsync("caller"));

        await fixture.AssertFirstTurnSharedItsCommitAsync(runs: 2);
        Assert.All(await fixture.PartitionsAsync(), partition => Assert.InRange(partition, 1024, 1087));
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

        internal static async Task<Fixture> StartAsync(int startsPerSecond = 1_000, string? classOfRequests = null)
        {
            ServerTestDatabase.RequirePostgreSql();
            var stores = await EngineTestStores.CreateSharedAsync(CancellationToken.None);
            return new(stores, await EngineHttpHost.StartAsync(stores, startsPerSecond: startsPerSecond, classOfRequests: classOfRequests));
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
        internal Task AssertFirstTurnSharedItsCommitAsync(int runs = 1) => AssertFirstTurnSharedItsCommitAsync(runs, runs);

        internal async Task AssertFirstTurnSharedItsCommitAsync(int runs, int shared) =>
            Assert.Equal((_before.Runs + runs, _before.Shared + shared), await CountAsync());

        internal async Task<int> CountRecordedValuesAsync()
        {
            await using var engine = ServerTestDatabase.OpenEngine(_stores.Runtime);
            return await engine.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "elsa_engine_recorded_value" """).SingleAsync();
        }

        internal async Task<int> CountFaultedAsync()
        {
            await using var engine = ServerTestDatabase.OpenEngine(_stores.Runtime);
            return await engine.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "elsa_engine_actor" WHERE "Status" = {(int)Elsa.Actors.Durable.InstanceStatus.Faulted}""").SingleAsync();
        }

        internal async Task<int[]> PartitionsAsync()
        {
            await using var engine = ServerTestDatabase.OpenEngine(_stores.Runtime);
            return await engine.RootBirthRows().Select(birth => birth.Partition).ToArrayAsync();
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
