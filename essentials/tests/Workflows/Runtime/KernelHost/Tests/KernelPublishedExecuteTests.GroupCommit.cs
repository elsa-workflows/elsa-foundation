using System.Net;
using CShells;
using Elsa.ActorFoundation.Hosting;
using System.Net.Http.Json;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Kernel.Foundation.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

// Group commit of the local owners' first turns (#6350 item 3). The fixture holds the two commits in flight (the group's
// default places) at the Runtime slot lock, so the starts that follow queue for the next group and the grouping is exact,
// not a matter of timing. Four owners, at most, leave two to queue.
public sealed partial class KernelPublishedExecuteTests
{
    // Two starts on the two other owners queue while two commits are in flight, and go in one transaction, also when
    // they start different publications. Then the same
    // with two attempts of one idempotency key: the merged write cannot take both receipts, so the group does not land
    // and every step commits on its own. One attempt runs and the other is answered with the same run.
    [SkippableFact]
    public async Task PostgreSql_owners_group_commit_and_isolate_a_failing_step()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("group_commit", token);
        var shared = database.ConnectionString;
        var edge = new SlotLockEdge();
        await using var app = await BuildAtomicHostAsync(shared, shared, edge, token, firstTurn: true, owners: 4);
        var simple = await PublishGroupCommitWorkflowAsync(app, shared, "group-simple", timer: false, token);
        var other = await PublishGroupCommitWorkflowAsync(app, shared, "group-other", timer: false, token);
        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            using var http = HttpFor(app);
            await WarmOwnersAsync(shell, http, simple, token);
            await WarmOwnersAsync(shell, http, other, token);
            var before = shell.GroupCommitCounts;

            // The two waiting steps start two publications; they go in one transaction all the same.
            var grouped = await HeldGroupAsync(app, shell, edge, simple, [null, null], token, last: other);
            Assert.All(grouped, start => Assert.Equal("Committed", start.Receipt!.PersistenceOutcome));
            Assert.Equal(4, grouped.Select(start => start.Receipt!.WorkflowExecutionId).Distinct().Count());
            var afterGroup = shell.GroupCommitCounts;
            Assert.Equal((1L, 2L, 2L), (afterGroup.Groups - before.Groups, afterGroup.GroupedSteps - before.GroupedSteps,
                afterGroup.AloneSteps - before.AloneSteps));

            var isolated = await HeldGroupAsync(app, shell, edge, simple, ["group-key", "group-key"], token);
            var afterIsolation = shell.GroupCommitCounts;
            Assert.Equal((0L, 0L, 4L), (afterIsolation.Groups - afterGroup.Groups, afterIsolation.GroupedSteps - afterGroup.GroupedSteps,
                afterIsolation.AloneSteps - afterGroup.AloneSteps));
            Assert.All(isolated, start => Assert.Equal(HttpStatusCode.OK, start.Status));
            Assert.Equal(isolated[2].Receipt!.WorkflowExecutionId, isolated[3].Receipt!.WorkflowExecutionId);
            Assert.Equal(3, isolated.Select(start => start.Receipt!.WorkflowExecutionId).Distinct().Count());
            // Exactly one run per answered id: the key's second attempt created nothing.
            await using var runtime = new KernelDbFor(shared).Open();
            var ids = isolated.Select(start => start.Receipt!.WorkflowExecutionId!).Distinct().ToArray();
            Assert.Equal(3, await runtime.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM "FoundationRootBirths" WHERE "Reference" = ANY({ids})
                """).SingleAsync(token));
        }
        finally { await shell.StopAsync(CancellationToken.None); }

    }

    // The COMMIT of a group lands and its acknowledgement is lost. The protection cannot settle the outcome (the group's
    // fences have moved, so a second attempt writes nothing), so every member hears Unknown and its owner recovers from
    // the store. Each member then has exactly one run: a retry with the same key is answered with that run, which ends
    // once, and the owners take new starts again.
    [SkippableFact]
    public async Task PostgreSql_owners_group_commit_with_a_lost_commit_acknowledgement_recovers_every_member_once()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("group_lost", token);
        var shared = database.ConnectionString;
        var edge = new SlotLockEdge();
        await using var app = await BuildAtomicHostAsync(shared, shared, edge, token, firstTurn: true, owners: 4);
        var simple = await PublishGroupCommitWorkflowAsync(app, shared, "lost-simple", timer: false, token);
        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            using var http = HttpFor(app);
            var reads = await shell.ReadAsync(token);
            var bound = EmbeddedTenant.Bind(Scope.Value);
            await WarmOwnersAsync(shell, http, simple, token);
            await using var runtime = new KernelDbFor(shared).Open();
            var birthsBefore = await BirthsAsync();
            var before = shell.GroupCommitCounts;

            edge.LoseNextGroupCommit = true;
            var answers = await HeldGroupAsync(app, shell, edge, simple, ["lost-a", "lost-b"], token);
            Assert.False(edge.LoseNextGroupCommit);
            Assert.True(edge.LostGroupCommit, "No group commit was written.");
            Assert.Equal(1L, shell.GroupCommitCounts.Groups - before.Groups);
            Assert.All(answers[..2], start => Assert.Equal("Committed", start.Receipt?.PersistenceOutcome));
            // The members were not told Committed: their outcome is unknown to them.
            Assert.All(answers[2..], start => Assert.NotEqual("Committed", start.Receipt?.PersistenceOutcome));

            // The owners recover; a retry of each key is answered with its run.
            var runs = new List<string>();
            foreach (var key in new[] { "lost-a", "lost-b" })
            {
                var retried = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    var (status, receipt) = await GroupCommitStartAsync(http, simple, key, token);
                    if (status == HttpStatusCode.OK && receipt?.WorkflowExecutionId is { } id)
                    {
                        runs.Add(id);
                        break;
                    }
                    Assert.True(retried.Elapsed < TimeSpan.FromSeconds(30), $"The retry of {key} was not answered: {status}.");
                    await Task.Delay(100, token);
                }
            }
            Assert.Equal(2, runs.Distinct().Count());
            foreach (var reference in runs)
                while (await reads.GetAsync(bound, new(reference), token) is not { Header.Status: Contract.ActorStatus.Finished })
                    await Task.Delay(50, token);
            // Four births: the two held starts and one per member. No retry created a run, and each member's run wrote
            // its history once.
            Assert.Equal(birthsBefore + 4, await BirthsAsync());
            Assert.Equal(2, await runtime.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM "Journal" history JOIN "FoundationRootBirths" birth
                    ON birth."Actor" = history."Instance" AND birth."Partition" = history."Partition"
                WHERE birth."Reference" = ANY({runs.ToArray()})
                """).SingleAsync(token));
            // And the owners take new starts inline again.
            await WarmOwnersAsync(shell, http, simple, token);

            Task<int> BirthsAsync() => runtime.Database.SqlQuery<int>($"""SELECT count(*)::int AS "Value" FROM "FoundationRootBirths" """)
                .SingleAsync(token);
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    // Under concurrent load, starts that end in their first turn and starts that wait on a timer are grouped, and every
    // run ends once: each timer run has its two history rows and no timer left. With group commit off nothing is grouped.
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostgreSql_owners_group_commit_under_load_ends_every_run_once(bool groupCommit)
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("group_load", token);
        var shared = database.ConnectionString;
        await using var app = await BuildAtomicHostAsync(shared, shared, null, token, firstTurn: true, owners: 4, groupCommit: groupCommit);
        var simple = await PublishGroupCommitWorkflowAsync(app, shared, "load-simple", timer: false, token);
        var waiting = await PublishGroupCommitWorkflowAsync(app, shared, "load-timer", timer: true, token);
        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            using var http = HttpFor(app);
            var reads = await shell.ReadAsync(token);
            var bound = EmbeddedTenant.Bind(Scope.Value);
            await WarmOwnersAsync(shell, http, simple, token);
            await WarmOwnersAsync(shell, http, waiting, token);
            const int callers = 24, each = 12;
            var answers = await Task.WhenAll(Enumerable.Range(0, callers).Select(async caller =>
            {
                var references = new List<(string Reference, bool Timer)>();
                for (var i = 0; i < each; i++)
                {
                    var timer = (caller + i) % 2 == 0;
                    var (status, receipt) = await GroupCommitStartAsync(http, timer ? waiting : simple, null, token);
                    Assert.Equal(HttpStatusCode.OK, status);
                    Assert.Equal("Committed", receipt!.PersistenceOutcome);
                    references.Add((Assert.IsType<string>(receipt.WorkflowExecutionId), timer));
                }
                return references;
            }));
            var all = answers.SelectMany(list => list).ToArray();
            Assert.Equal(callers * each, all.Select(run => run.Reference).Distinct().Count());
            var pending = all.Select(run => run.Reference).ToHashSet(StringComparer.Ordinal);
            while (pending.Count > 0)
            {
                foreach (var reference in pending.ToArray())
                    if (await reads.GetAsync(bound, new(reference), token) is { Header.Status: Contract.ActorStatus.Finished })
                        pending.Remove(reference);
                if (pending.Count > 0) await Task.Delay(50, token);
            }
            await using var runtime = new KernelDbFor(shared).Open();
            var timers = all.Where(run => run.Timer).Select(run => run.Reference).ToArray();
            var simples = all.Where(run => !run.Timer).Select(run => run.Reference).ToArray();
            // Revision 2 and two history rows per timer run, one history row per simple run, and no timer row left.
            Assert.Equal($"{timers.Length},{timers.Length * 2 + simples.Length},0", await runtime.Database.SqlQuery<string>($"""
                SELECT (SELECT count(*) FROM "Instances" instance JOIN "FoundationRootBirths" birth
                        ON birth."Actor" = instance."Id" AND birth."Partition" = instance."Partition"
                        WHERE birth."Reference" = ANY({timers}) AND instance."Revision" = 2)::text
                    || ',' || (SELECT count(*) FROM "Journal" history JOIN "FoundationRootBirths" birth
                        ON birth."Actor" = history."Instance" AND birth."Partition" = history."Partition"
                        WHERE birth."Reference" = ANY({all.Select(run => run.Reference).ToArray()}))::text
                    || ',' || (SELECT count(*) FROM "Messages" timer JOIN "FoundationRootBirths" birth
                        ON birth."Actor" = timer."Target" AND birth."Partition" = timer."Partition"
                        WHERE birth."Reference" = ANY({timers}))::text AS "Value"
                """).SingleAsync(token));
            var counts = shell.GroupCommitCounts;
            if (groupCommit) Assert.True(counts.Groups > 0 && counts.GroupedSteps > counts.Groups, $"no group commit under load: {counts}");
            else Assert.True(counts.Groups == 0 && counts.AloneSteps > 0, $"grouped with group commit off: {counts}");
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }

    // The local owners take their partitions over time; an owner without one takes no start. Then each owner reads the
    // publication on its first start, which takes durable admission, so eight first turns in a row mean all are warm.
    private static async Task WarmOwnersAsync(KernelShellRuntime shell, HttpClient http, WorkflowExecutable executable, CancellationToken token)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (shell.OwnersHoldingPartitions < 4)
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(60), $"Only {shell.OwnersHoldingPartitions} local owners hold a partition.");
            await Task.Delay(50, token);
        }
        for (var inline = 0; inline < 8;)
            inline = (await GroupCommitStartAsync(http, executable, null, token)).Receipt?.PersistenceOutcome == "Committed" ? inline + 1 : 0;
    }

    private static HttpClient HttpFor(Microsoft.AspNetCore.Builder.WebApplication app) =>
        new() { BaseAddress = new(Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses)) };

    private static async Task<WorkflowExecutable> PublishGroupCommitWorkflowAsync(Microsoft.AspNetCore.Builder.WebApplication app,
        string shared, string name, bool timer, CancellationToken token)
    {
        var executable = ExecutableOf(name, name, timer
            ? Sequence("sequence", WriteLine("before", Literal("text", "before")),
                Node("delay", Types.Delay, [Literal("Duration", "00:00:00.050", "TimeSpan")]), WriteLine("after", Literal("text", "after")))
            : Sequence("sequence", WriteLine("one", Literal("text", "one")), WriteLine("two", Literal("text", "two"))));
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(shared).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        await stores.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
        var id = executable.Identity;
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
            id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
        var activated = await stores.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
            new(executable, source, "default", "publish-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
        Assert.True(activated.Succeeded, activated.Diagnostic);
        return executable;
    }

    // An Execute call; the receipt is read only from an OK answer.
    private static async Task<(HttpStatusCode Status, WorkflowExecutionStartDispatchView? Receipt)> GroupCommitStartAsync(HttpClient http,
        WorkflowExecutable executable, string? key, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
            { Content = JsonContent.Create(key is null ? (object)new { } : new { idempotencyKey = key }) };
        request.Headers.Add("X-Fixture-Subject", "accepted");
        using var response = await http.SendAsync(request, token);
        return (response.StatusCode, response.StatusCode == HttpStatusCode.OK
            ? Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token))
            : null);
    }

    // Two starts are held at the slot lock of their commits, one after the other, so both places of the group are taken
    // (CommitGroup.DefaultInFlight). The keyed starts are sent once both are held, and released once all of them wait
    // for the next group. Starts rotate over the owners, so with four owners the four starts use four owners.
    private static async Task<(HttpStatusCode Status, WorkflowExecutionStartDispatchView? Receipt)[]> HeldGroupAsync(
        Microsoft.AspNetCore.Builder.WebApplication app, KernelShellRuntime shell, SlotLockEdge edge, WorkflowExecutable simple,
        string?[] keys, CancellationToken token, WorkflowExecutable? last = null)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<Task<(HttpStatusCode, WorkflowExecutionStartDispatchView?)>> held = [];
        for (var place = 0; place < 2; place++)
        {
            var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            edge.BeforeSlotLock = () =>
            {
                holding.TrySetResult();
                return release.Task;
            };
            held.Add(GroupCommitStartAsync(HttpFor(app), simple, null, token));
            await holding.Task.WaitAsync(token);
        }
        var rest = keys.Select((key, i) => GroupCommitStartAsync(HttpFor(app), i == keys.Length - 1 && last is not null ? last : simple, key, token))
            .ToArray();
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (shell.GroupCommitWaiting < keys.Length)
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(4), $"The starts did not queue for the group: {shell.GroupCommitWaiting} waiting, " +
                $"counts {shell.GroupCommitCounts}, {shell.OwnersHoldingPartitions} owners holding a partition.");
            await Task.Delay(10, token);
        }
        release.SetResult();
        return await Task.WhenAll([.. held, .. rest]);
    }

    private sealed class KernelDbFor(string connection)
    {
        internal Kernel.EntityFramework.KernelDb Open() =>
            new(new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(connection).Options);
    }
}
