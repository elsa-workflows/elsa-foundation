using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

// A durably admitted start, event or command is a row another transaction wrote into the owner's inbox. Without a hint
// the owner finds the row at its next periodic poll, up to a second later. These tests show that the row is read
// promptly on one node. They do not show a hint that crosses nodes; the runtime cluster checks cover the signal
// between nodes.
public sealed partial class EnginePublishedExecuteTests
{
    // Told at once, the owner answers well within this bound. The tests ask on an idle store, one after the other, and
    // out of step with the poll. Six of eight must make it, so one stall of the test machine does not fail a test, and no
    // test that waited for the poll can pass.
    private static readonly TimeSpan PromptBound = TimeSpan.FromMilliseconds(250);

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostgreSql_durable_start_runs_without_waiting_for_the_owners_poll(bool atomicAdmission)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync(atomicAdmission ? "durable_wake_atomic" : "durable_wake_leased", atomicAdmission,
            [ExecutableOf("wake", "wake", Sequence("sequence", Node("delay", Types.Delay, [Literal("Duration", "00:00:00.100", "TimeSpan")])))], token);
        // Two runs to the end first: every path is warm.
        for (var warm = 0; warm < 2; warm++) await RunAsync();

        // The run ends about 100 ms after its first turn, when its timer fires from memory.
        List<(TimeSpan FirstTurn, TimeSpan Finished)> runs = [];
        for (var index = 0; index < 8; index++)
        {
            runs.Add(await RunAsync());
            await Task.Delay(170, token);
        }
        var report = string.Join(", ", runs.Select(run => $"{run.FirstTurn.TotalMilliseconds:F0}/{run.Finished.TotalMilliseconds:F0}"));
        Assert.True(runs.Count(run => run.FirstTurn < PromptBound) >= 6, "First turn after (ms first turn/finished): " + report);
        Assert.True(runs.Count(run => run.Finished < TimeSpan.FromMilliseconds(100) + PromptBound) >= 6, "Finished after (ms first turn/finished): " + report);

        async Task<(TimeSpan FirstTurn, TimeSpan Finished)> RunAsync()
        {
            var asked = Stopwatch.GetTimestamp();
            var receipt = await host.ExecuteAsync(token);
            // Durable admission: the receipt carries no outcome of a turn.
            Assert.Null(receipt.PersistenceOutcome);
            var reference = Assert.IsType<string>(receipt.WorkflowExecutionId);
            TimeSpan? firstTurn = null;
            while (true)
            {
                var revision = await host.ReadRevisionAsync(reference, token);
                var elapsed = Stopwatch.GetElapsedTime(asked);
                if (revision is not null) firstTurn ??= elapsed;
                if (revision == OneNodeHost.Ended) return (firstTurn!.Value, elapsed);
                await Task.Delay(5, token);
            }
        }
    }

    // With four owners a publication and the run it reaches are usually in partitions of different owners.
    public enum WaitingRunStimulus { RequestEvent, PublishEvent, Cancel }

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(WaitingRunStimulus.RequestEvent)]
    [InlineData(WaitingRunStimulus.PublishEvent)]
    [InlineData(WaitingRunStimulus.Cancel)]
    public async Task PostgreSql_waiting_run_ends_without_waiting_for_the_owners_poll(WaitingRunStimulus stimulus)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("wake_" + stimulus.ToString().ToLowerInvariant(), atomicAdmission: true,
            [ExecutableOf("wake", "wake", Sequence("sequence", Node("wait", Types.Event, [Literal("EventName", "Changed", "String"), Literal("CanStartWorkflow", false, "Boolean")])))], token, owners: 4);
        for (var warm = 0; warm < 2; warm++) await EndAsync();

        List<TimeSpan> ended = [];
        for (var index = 0; index < 8; index++) ended.Add(await EndAsync());
        AssertPrompt(ended);

        async Task<TimeSpan> EndAsync()
        {
            var reference = await host.StartRunAsync(token);
            while (!await host.IsWaitingAsync(token)) await Task.Delay(5, token);
            await Task.Delay(170, token);
            var asked = Stopwatch.GetTimestamp();
            await SendAsync(reference);
            await host.WaitForEndAsync(reference, token);
            return Stopwatch.GetElapsedTime(asked);
        }

        async Task SendAsync(string reference)
        {
            const string key = "event:Changed";
            var id = Guid.NewGuid().ToString("N");
            var payload = JsonSerializer.SerializeToElement("changed");
            switch (stimulus)
            {
                case WaitingRunStimulus.RequestEvent:
                    var reply = await host.Events.RequestAsync(key, payload, new(id, DateTimeOffset.UtcNow.AddSeconds(20)), token);
                    Assert.Equal(EventReplyStatus.Ended, reply.Status);
                    break;
                case WaitingRunStimulus.PublishEvent:
                    await host.Events.PublishAsync(key, payload, new(id), token);
                    break;
                default:
                    await host.CancelAsync(reference, token);
                    break;
            }
        }
    }

    private static void AssertPrompt(List<TimeSpan> ended) => Assert.True(ended.Count(elapsed => elapsed < PromptBound) >= 6,
        "Ended after (ms): " + string.Join(", ", ended.Select(elapsed => $"{elapsed.TotalMilliseconds:F0}")));
}
