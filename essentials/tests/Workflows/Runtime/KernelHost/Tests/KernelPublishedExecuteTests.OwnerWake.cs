using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// A durably admitted start, event or command is a row another transaction wrote into the owner's inbox. Without a hint
// the owner finds the row at its next periodic poll, up to a second later. These tests show that the row is read
// promptly on one node. They do not show a hint that crosses nodes; the runtime cluster checks cover the signal
// between nodes.
public sealed partial class KernelPublishedExecuteTests
{
    // Told at once, the owner answers well within this bound. The tests ask on an idle store, one after the other, and
    // out of step with the poll. Six of eight must make it, so one stall of the test machine does not fail a test, and no
    // test that waited for the poll can pass.
    private static readonly TimeSpan PromptBound = TimeSpan.FromMilliseconds(250);

    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostgreSql_durable_start_runs_without_waiting_for_the_owners_poll(bool atomicAdmission)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var host = await OwnerWakeHost.StartAsync(atomicAdmission ? "durable_wake_atomic" : "durable_wake_leased", atomicAdmission,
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
                if (revision == OwnerWakeHost.Ended) return (firstTurn!.Value, elapsed);
                await Task.Delay(5, token);
            }
        }
    }

    // With four owners a publication and the run it reaches are usually in partitions of different owners.
    public enum WaitingRunStimulus { RequestEvent, PublishEvent, Cancel }

    [SkippableTheory]
    [InlineData(WaitingRunStimulus.RequestEvent)]
    [InlineData(WaitingRunStimulus.PublishEvent)]
    [InlineData(WaitingRunStimulus.Cancel)]
    public async Task PostgreSql_waiting_run_ends_without_waiting_for_the_owners_poll(WaitingRunStimulus stimulus)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var host = await OwnerWakeHost.StartAsync("wake_" + stimulus.ToString().ToLowerInvariant(), atomicAdmission: true,
            [ExecutableOf("wake", "wake", Sequence("sequence", Node("wait", Types.Event, [Literal("EventName", "Changed", "String")])))], token, owners: 4);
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

    // One node on an idle store, served over HTTP, and every partition owned: no stimulus waits for a partition to be
    // taken. It runs the last of the published workflows.
    private sealed class OwnerWakeHost(SharedPostgresDatabase database, WebApplication app, AsyncServiceScope stores, HttpClient http, string artifact)
        : IAsyncDisposable
    {
        internal const long Ended = -1;

        private readonly RuntimeDbContext _runtime = stores.ServiceProvider.GetRequiredService<RuntimeDbContext>();

        internal IWorkflowEvents Events { get; } = app.Services.GetRequiredService<IWorkflowEvents>();

        internal static async Task<OwnerWakeHost> StartAsync(string name, bool atomicAdmission, WorkflowExecutable[] executables,
            CancellationToken token, int owners = 1)
        {
            Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
            var database = await SharedPostgresDatabase.CreateAsync(name, token);
            var connection = database.ConnectionString;
            var app = await BuildAtomicHostAsync(connection, connection, null, token, atomicAdmission: atomicAdmission, firstTurn: owners > 1,
                owners: owners, configureServices: services => services.AddActivityKeys("event"));
            var shell = app.Services.GetRequiredService<KernelShellRuntime>();
            await shell.PrepareStoreAsync(token);
            var stores = await app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            var services = stores.ServiceProvider;
            await services.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
            foreach (var executable in executables)
            {
                var id = executable.Identity;
                await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
                var now = DateTimeOffset.UtcNow;
                var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                    id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
                var activated = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                    new(executable, source, "default", "publish-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
                Assert.True(activated.Succeeded, activated.Diagnostic);
            }

            await shell.StartAsync(token);
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            var host = new OwnerWakeHost(database, app, stores, new HttpClient { BaseAddress = new(address) }, executables[^1].Identity.ArtifactId);
            while (await host._runtime.Database.SqlQuery<int>($"""SELECT count(*)::integer AS "Value" FROM "Partitions" WHERE "Owner" IS NULL""").SingleAsync(token) != 0)
                await Task.Delay(50, token);
            return host;
        }

        internal async Task<string> StartRunAsync(CancellationToken token) =>
            Assert.IsType<string>((await ExecuteAsync(token)).WorkflowExecutionId);

        internal async Task<WorkflowExecutionStartDispatchView> ExecuteAsync(CancellationToken token)
        {
            using var response = await PostAsync($"/runtime/workflows/executables/{artifact}/execute", token);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
        }

        internal async Task CancelAsync(string reference, CancellationToken token)
        {
            using var response = await PostAsync($"/runtime/workflows/instances/{reference}/cancel", token);
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
        }

        internal Task<bool> IsWaitingAsync(CancellationToken token) =>
            _runtime.Database.SqlQuery<bool>($"""SELECT EXISTS (SELECT 1 FROM "Subscriptions") AS "Value" """).SingleAsync(token);

        internal async Task WaitForEndAsync(string reference, CancellationToken token)
        {
            while (await ReadRevisionAsync(reference, token) != Ended) await Task.Delay(5, token);
        }

        /// <summary>Null before the run's first turn and <see cref="Ended"/> after its last one.</summary>
        internal Task<long?> ReadRevisionAsync(string reference, CancellationToken token) => _runtime.Database.SqlQuery<long?>($"""
            SELECT (SELECT CASE WHEN instance."FoundationTerminalRevision" IS NULL THEN instance."Revision" ELSE -1 END
                FROM "Instances" instance JOIN "FoundationRootBirths" birth
                    ON birth."Actor" = instance."Id" AND birth."Partition" = instance."Partition"
                WHERE birth."Reference" = {reference}) AS "Value"
            """).SingleAsync(token);

        private async Task<HttpResponseMessage> PostAsync(string path, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new { }) };
            request.Headers.Add("X-Fixture-Subject", "accepted");
            request.Headers.Add("X-Fixture-Tenant", Scope.Value);
            request.Headers.Add("X-Fixture-Manage", "yes");
            return await http.SendAsync(request, token);
        }

        public async ValueTask DisposeAsync()
        {
            http.Dispose();
            await app.Services.GetRequiredService<KernelShellRuntime>().StopAsync(CancellationToken.None);
            await stores.DisposeAsync();
            await app.DisposeAsync();
            await database.DisposeAsync();
        }
    }
}
