using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using CShells;
using Elsa.ActorFoundation.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing.Api.Authorization;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.DependencyInjection;
using Kernel.Foundation.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelPublishedExecuteTests
{
    /// <summary>
    /// A before/after record, not a check: the history reads of a fixed workload on the shipped PostgreSQL profile, written
    /// to the file KERNEL_HISTORY_SNAPSHOT names, so two builds can be compared line by line (#6350, history projection
    /// moving from triggers into the writer). Each shape runs once: flat, nested three deep, a delay inside a nested
    /// sequence, a parallel of nested branches, and a script that throws. For each run it records the sequenced journal
    /// page, the whole Playback window, and every activity's own and descendant Playback windows. Clock values and run
    /// identities are replaced by placeholders.
    /// </summary>
    [SkippableFact]
    public async Task PostgreSql_history_reads_snapshot()
    {
        var file = Environment.GetEnvironmentVariable("KERNEL_HISTORY_SNAPSHOT");
        Skip.If(string.IsNullOrWhiteSpace(file), "Set KERNEL_HISTORY_SNAPSHOT to a file to record the history reads.");
        var maintenance = Environment.GetEnvironmentVariable(SharedDatabase);
        Skip.If(string.IsNullOrWhiteSpace(maintenance), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = deadline.Token;
        await using var database = await SharedPostgresDatabase.CreateAsync("history_snapshot", token);
        await using var app = await BuildAtomicHostAsync(database.ConnectionString, database.ConnectionString, null, token, firstTurn: true);
        WorkflowExecutable[] shapes =
        [
            ExecutableOf("snap-flat", "snap-flat", Sequence("root",
                WriteLine("a", Literal("text", "a")), WriteLine("b", Literal("text", "b")), WriteLine("c", Literal("text", "c")))),
            ExecutableOf("snap-nested", "snap-nested", Sequence("root",
                Sequence("outer", Sequence("inner", WriteLine("x", Literal("text", "x"))), WriteLine("y", Literal("text", "y"))),
                WriteLine("z", Literal("text", "z")))),
            ExecutableOf("snap-delayed", "snap-delayed", Sequence("root", WriteLine("before", Literal("text", "before")),
                Sequence("wait", Node("delay", Types.Delay, [Literal("Duration", "00:00:00.050", "TimeSpan")]),
                    WriteLine("mid", Literal("text", "mid"))), WriteLine("after", Literal("text", "after")))),
            ExecutableOf("snap-parallel", "snap-parallel", Node("fork", Types.Parallel,
                structure: Structure("elsa.parallel.structure", new
                {
                    branches = new[] { new { name = "left", activity = "ls" }, new { name = "right", activity = "rs" } }
                }),
                slots: [Slot("Parallel.Branch[left]", Sequence("ls", WriteLine("l1", Literal("text", "l1")), WriteLine("l2", Literal("text", "l2")))),
                    Slot("Parallel.Branch[right]", Sequence("rs", WriteLine("r1", Literal("text", "r1"))))])),
            ExecutableOf("snap-fault", "snap-fault", Sequence("root", WriteLine("first", Literal("text", "first")),
                Node("boom", Types.RunJavaScript, [Literal("Script", "throw new Error('boom');", "String")])))
        ];
        await Kernel.Foundation.Postgres.PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(
            new DbContextOptionsBuilder<Kernel.EntityFramework.KernelDb>().UseNpgsql(database.ConnectionString).Options,
            Kernel.WorkflowActor.WorkflowActor.ActorType, protectsStarts: true, publisherScope: null, sharedDatabase: false, token);
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        foreach (var executable in shapes)
        {
            await stores.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var id = executable.Identity;
            var now = DateTimeOffset.UtcNow;
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var activated = await stores.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                new(executable, source, "default", "publish-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), token);
            Assert.True(activated.Succeeded, activated.Diagnostic);
        }

        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.StartAsync(token);
        var report = new StringBuilder();
        try
        {
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };
            var bound = EmbeddedTenant.Bind(Scope.Value);
            var reads = await shell.ReadAsync(token);
            var journal = Assert.IsAssignableFrom<Contract.IActorSequencedJournalReads>(reads);
            var playback = Assert.IsAssignableFrom<Contract.IActorPlaybackReads>(reads);
            foreach (var executable in shapes)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute")
                    { Content = JsonContent.Create(new { }) };
                request.Headers.Add("X-Fixture-Subject", "accepted");
                using var response = await http.SendAsync(request, token);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
                var actor = new Contract.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
                Contract.ActorView? view;
                while ((view = await reads.GetAsync(bound, actor, token)) is null or { Header.Status: Contract.ActorStatus.Running })
                    await Task.Delay(10, token);
                report.AppendLine($"## {executable.Identity.ArtifactId}: {view.Header.Status}");
                report.AppendLine("view " + Normal(JsonSerializer.Serialize(view)));
                var page = await journal.ReadSequencedJournalAsync(bound, actor, 0, null, 500, token);
                report.AppendLine("journal " + Normal(page is null ? "null" : JsonSerializer.Serialize(new
                {
                    page.RetainedFromSequence, page.UpperSequence, page.ScannedThroughSequence, page.CapturedFromStart,
                    Items = page.Items.Select(item => new { item.Sequence, item.Revision, item.CommitOrdinal, item.Entry })
                })));
                var whole = await playback.ReadPlaybackAsync(bound, actor, new(100, 0, null, null), token);
                report.AppendLine("playback " + Window(whole));
                IEnumerable<string> activities = whole is null ? [] : whole.Items
                    .Select(item => JsonDocument.Parse(item.Observation).RootElement.GetProperty("Frame").GetString()!)
                    .Distinct().Order(StringComparer.Ordinal);
                foreach (var activity in activities)
                {
                    report.AppendLine($"  own {activity} " + Window(await playback.ReadPlaybackAsync(bound, actor, new(100, 0, null, activity), token)));
                    report.AppendLine($"  descendants {activity} " + Window(await playback.ReadPlaybackAsync(bound, actor,
                        new(100, 0, null, activity) { IncludeDescendants = true }, token)));
                }
            }
        }
        finally { await shell.StopAsync(CancellationToken.None); }

        // The actor list and workflow history rows of the runs (#6350 moves their projection into the writer), by their labels.
        await using (var connection = new Npgsql.NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync(token);
            await using var rows = new Npgsql.NpgsqlCommand("""
                SELECT row_to_json(r)::text FROM (
                    SELECT l."Status", l."EndedAt" IS NOT NULL AS "Ended", l."TerminalRevision", l."Header", l."Type"::text AS "Type",
                        l."Labels"::text AS "Labels", l."ParkAt", l."ParkFault", h."Revision" AS "HistoryRevision",
                        h."UpdatedAt" IS NOT NULL AS "HistoryUpdated", h."UpdatedAt" = l."EndedAt" AS "HistoryAtEnd"
                    FROM "FoundationActorList" l LEFT JOIN "FoundationWorkflowHistory" h USING ("Tenant", "Reference")
                    ORDER BY l."Labels"::text, l."Status") r
                """, connection);
            await using var reader = await rows.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) report.AppendLine("list " + Normal(reader.GetString(0)));
        }
        await File.WriteAllTextAsync(file!, report.ToString(), token);

        static string Window(Contract.ActorPlaybackPage? page) => Normal(page is null ? "null" : JsonSerializer.Serialize(new
        {
            page.Availability, page.Reason, page.LatestSequence, page.UpperSequence, page.RetainedAfterSequence, page.Count, page.SelectedPosition,
            Items = page.Items.Select(item => new { item.Position, item.Sequence, item.Revision, item.CommitOrdinal, item.Observation,
                item.PreviousActivity, item.NextActivity })
        }));

        // Clock values (13-digit milliseconds), identities (GUID-like or long hexadecimal), source digests (64 hexadecimal
        // characters, also right after an escaped quote) and selection tokens differ from run to run.
        static string Normal(string text) => Regex.Replace(Regex.Replace(Regex.Replace(Regex.Replace(text, @"\b1[0-9]{12}\b", "<time>"),
            @"\b[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}\b|\b[0-9a-fA-F]{24,}\b", "<id>"),
            @"u0022[0-9A-F]{64}", "u0022<digest>"), "\"Selection\":\"[^\"]*\"", "\"Selection\":\"<token>\"");
    }
}
