using Elsa.Agent.Core.Sources;
using Elsa.Agent.Persistence.EntityFrameworkCore.DependencyInjection;
using Elsa.Persistence.Core;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Tests;

internal static class SourceRevisionNativeWitness
{
    private sealed class Access(string tenant) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(new PersistenceScope(tenant));
    }

    private static (IAgentSourceReader Reader, IAgentSourceWriter Writer) Agents(WorkflowsDesignDbContext db, Access access)
    {
        var services = new ServiceCollection()
            .AddSingleton(db)
            .AddSingleton<IPersistenceAccessContextAccessor>(access)
            .AddAgentSourceStore<WorkflowsDesignDbContext>()
            .BuildServiceProvider();
        return (services.GetRequiredService<IAgentSourceReader>(), services.GetRequiredService<IAgentSourceWriter>());
    }

    public static async Task RunAsync(WorkflowsDesignProviderFixture fixture, Func<string, WorkflowsDesignDbContext> create)
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "Native provider unavailable.");
        var tenant = "source-" + Guid.NewGuid().ToString("N");
        var access = new Access(tenant);
        var scope = new SourceScope("authoring", tenant, "agent", "agent-design");
        var serializer = new NativeProviderSerializer();
        var content = new AgentSourceContent("Write a headline", new("fixture", "connection", "model"), [], [], System.Text.Json.JsonSerializer.SerializeToElement(new { }), new(1, 10000), false);
        string snapshotId;
        await using (var db = create(fixture.ConnectionString))
        {
            await db.Database.EnsureCreatedAsync();
            var (reader, writer) = Agents(db, access);
            await writer.CreateAsync("writer", "draft", "Copywriter", content);
            await writer.CreateAsync("WRITER", "draft", "Other writer", content);
            await writer.CreateAsync("writer ", "draft", "Padded identity", content);
            Assert.Equal(2, (await reader.ListAsync("writer", 0, 1)).Total);
            Assert.Empty((await reader.ListAsync("writer", 9, 1)).Items);
            Assert.Equal(0, (await Agents(db, new Access(tenant + "-other")).Reader.ListAsync(null, 0, 10)).Total);
            Assert.Equal("identity-conflict", (await Assert.ThrowsAsync<SourceRevisionException>(() => writer.CreateAsync("writer", "other-draft", "Duplicate", content))).Code);
            var snapshot = await writer.CaptureAsync("writer", "draft", 0, "review");
            snapshotId = snapshot.Id;
            Assert.Null(await new EfSourceRevisions(db, scope).FindSnapshotAsync("writer", "draft", snapshotId + " "));
            await writer.SaveAsync("writer", "draft", 0, "Copywriter", content with { Instructions = "Edited" });
            Assert.Equal(snapshotId, (await writer.CaptureAsync("writer", "draft", 0, "review")).Id);
            Assert.Single(await reader.HistoryAsync("writer", "draft"));
            Assert.Equal("revision-conflict", (await Assert.ThrowsAsync<SourceRevisionException>(() => writer.CaptureAsync("writer", "draft", 0, "stale"))).Code);
            Assert.Equal("Write a headline", (await reader.HistoryAsync("writer", "draft"))[0].Content.Instructions);

            // A genuine Workflow source and the typed Agent adapter share the exact model and engine.
            db.Definitions.Add(new WorkflowDefinition { Id = "flow", TenantId = tenant, Name = "Flow" });
            db.Drafts.Add(new WorkflowDefinitionDraft { Id = "flow-draft", WorkflowDefinitionId = "flow", TenantId = tenant,
                StateSource = serializer.Serialize(new WorkflowDefinitionState([], null, [], [], null)) });
            await db.SaveChangesAsync();
            var workflows = new WorkflowSourceRevisions(db, access, serializer);
            await workflows.CaptureAsync("FLOW", "flow-draft", 0, "workflow-review");
            Assert.NotNull(await workflows.ReadAsync("FLOW", "flow-draft"));
            Assert.Single(await workflows.HistoryAsync("flow", "flow-draft"));
        }

        // Both authors read revision 1 before either commits; only the database CAS can reject the loser.
        await using (var left = create(fixture.ConnectionString))
        await using (var right = create(fixture.ConnectionString))
        {
            var key = EfSourceRevisions.CopyKey(scope, "writer", "draft");
            var a = await left.Set<SourceWorkingCopy>().SingleAsync(x => x.Key == key);
            var b = await right.Set<SourceWorkingCopy>().SingleAsync(x => x.Key == key);
            EfSourceRevisions.StageSave(left, a, scope, "writer", "draft", 1, "Copywriter", a.Profile, System.Text.Json.JsonSerializer.Serialize(content with { Instructions = "winner" }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
            EfSourceRevisions.StageSave(right, b, scope, "writer", "draft", 1, "Copywriter", b.Profile, System.Text.Json.JsonSerializer.Serialize(content with { Instructions = "local loser" }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
            await left.SaveChangesAsync();
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => right.SaveChangesAsync());
            Assert.Contains("local loser", b.Content);
        }

        // Competing retention and collection may conflict, but may never leave a dangling reference.
        await using (var db = create(fixture.ConnectionString))
        {
            var store = new EfSourceRevisions(db, scope);
            await store.CaptureAsync("writer", "draft", 2, "retained-history");
            await Agents(db, access).Writer.SaveAsync("writer", "draft", 2, "Copywriter", content with { Instructions = "edited after capture" });
            await store.DiscardAsync("writer", "draft", 3);
            await store.UnpinAsync("writer", "draft", snapshotId, "capture:review");
        }
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pin = Compete(true);
        var delete = Compete(false);
        gate.SetResult();
        await Task.WhenAll(pin, delete);
        Assert.True(pin.Result is null || delete.Result is null);
        await using (var check = create(fixture.ConnectionString))
        {
            var exists = await check.Set<SourceSnapshot>().AnyAsync(x => x.Key == snapshotId);
            var pinned = await check.Set<SourceSnapshotPin>().AnyAsync(x => x.SnapshotKey == snapshotId);
            Assert.False(pinned && !exists);
            if (pin.Result is null) { Assert.True(exists); Assert.True(pinned); Assert.NotNull(delete.Result); }
            if (delete.Result is null) { Assert.False(exists); Assert.False(pinned); Assert.NotNull(pin.Result); }
            var retainedCopy = await check.Set<SourceWorkingCopy>().SingleAsync(x => x.Key == EfSourceRevisions.CopyKey(scope, "writer", "draft"));
            Assert.True(retainedCopy.Discarded);
            Assert.Contains("edited after capture", retainedCopy.Content);
            var (reader, writer) = Agents(check, access);
            var directory = await reader.ListDefinitionsAsync(null, 0, 10);
            Assert.Equal(3, directory.Total);
            Assert.Equal(3, directory.Items.Count);
            Assert.Null(Assert.Single(directory.Items, x => x.AgentId == "writer").DraftId);
            Assert.Equal("draft", Assert.Single(directory.Items, x => x.AgentId == "WRITER").DraftId);
            Assert.Equal("draft", Assert.Single(directory.Items, x => x.AgentId == "writer ").DraftId);
            var historical = await reader.ListDefinitionsAsync("Copywriter", 0, 10);
            Assert.Equal(1, historical.Total);
            Assert.Equal("writer", Assert.Single(historical.Items).AgentId);
            Assert.Null(Assert.Single(historical.Items).DraftId);
            await writer.CreateAsync("writer", "new-draft", "Recreated writer", content);
            var matchedHistory = await reader.ListDefinitionsAsync("Copywriter", 0, 1);
            Assert.Equal(1, matchedHistory.Total);
            var current = Assert.Single(matchedHistory.Items);
            Assert.Equal("writer", current.AgentId);
            Assert.Equal("new-draft", current.DraftId);
            Assert.Equal("Recreated writer", current.Name);
            var beyond = await reader.ListDefinitionsAsync(null, 3, 1);
            Assert.Equal(3, beyond.Total); Assert.Empty(beyond.Items);
            var boundary = new string('x', 255);
            await writer.CreateAsync(boundary, "draft", "Boundary identity", content);
            await writer.CreateAsync(boundary + " ", "draft", "Boundary padded identity", content);
            var boundaryPage = await reader.ListDefinitionsAsync("Boundary", 0, 10);
            Assert.Equal(2, boundaryPage.Total);
            Assert.Contains(boundaryPage.Items, x => x.AgentId == boundary);
            Assert.Contains(boundaryPage.Items, x => x.AgentId == boundary + " ");
            var shared = new EfSourceRevisions(check, scope);
            var newRevision = await writer.CaptureAsync("writer", "new-draft", 0, "new-copy-review");
            var paddedRevision = await writer.CaptureAsync("writer ", "draft", 0, "padded-review");
            var history = await reader.SourceHistoryAsync("writer");
            Assert.Equal(history.Total, history.Items.Count);
            Assert.Contains(history.Items, x => x.Id == newRevision.Id && x.SourceCopyId == "new-draft");
            var original = Assert.Single(history.Items, x => x.OperationId == "retained-history");
            Assert.Equal("draft", original.SourceCopyId);
            Assert.Equal("winner", original.Content.Instructions);
            Assert.Equal("winner", (await reader.FindSourceRevisionAsync("writer", original.Id))!.Content.Instructions);
            Assert.Null(await reader.FindSourceRevisionAsync("writer", paddedRevision.Id));
            Assert.Null(await reader.FindSourceRevisionAsync("writer ", original.Id));
            Assert.Null(await shared.FindSourceSnapshotAsync("writer", original.Id + " "));
            var beyondHistory = await reader.SourceHistoryAsync("writer", history.Total, 1);
            Assert.Equal(history.Total, beyondHistory.Total); Assert.Empty(beyondHistory.Items);

            // Authority is deliberately outside ScopeHash; foreign ownership must be
            // excluded in SQL before counts/pages, including SQL Server padded equality.
            var foreign = new EfSourceRevisions(check, scope with { Authority = scope.Authority + " " });
            await foreign.CreateAsync("writer", "foreign-authority", "Private writer", "foreign/1", "private instructions");
            var foreignSnapshot = await foreign.CaptureAsync("writer", "foreign-authority", 0, "foreign-review");
            Assert.Null(await reader.FindSourceRevisionAsync("writer", foreignSnapshot.Key));
            Assert.Equal(history.Total, (await reader.SourceHistoryAsync("writer", 0, 1)).Total);
            Assert.Equal(history.Total, (await reader.SourceHistoryAsync("writer", history.Total, 1)).Total);
            var ownDirectory = await reader.ListDefinitionsAsync(null, 0, 10);
            Assert.Equal(5, ownDirectory.Total);
            Assert.DoesNotContain(ownDirectory.Items, x => x.Name == "Private writer");
            Assert.Equal(0, (await reader.ListDefinitionsAsync("Private writer", 0, 10)).Total);
        }

        async Task<SourceRevisionException?> Compete(bool retain)
        {
            await using var db = create(fixture.ConnectionString);
            var store = new EfSourceRevisions(db, scope);
            await gate.Task;
            try
            {
                if (retain) await store.PinAsync("writer", "draft", snapshotId, "publication");
                else await store.DeleteSnapshotAsync("writer", "draft", snapshotId);
                return null;
            }
            catch (SourceRevisionException e) { return e; }
        }
    }
}
