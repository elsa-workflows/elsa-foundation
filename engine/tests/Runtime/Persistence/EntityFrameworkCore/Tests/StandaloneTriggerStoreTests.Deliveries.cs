using System.Text.Json;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed partial class StandaloneTriggerStoreTests
{
    private static readonly TimeSpan Visibility = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task A_deliverer_that_outlives_its_claim_can_neither_renew_nor_complete_it()
    {
        await using var database = await Database.CreateAsync();
        await AcceptAsync(database, "request");
        await using var slow = database.Open();
        await using var peer = database.Open();
        var slowOutbox = Outbox(slow);
        var lapsed = Assert.Single(await slowOutbox.ClaimAsync(new("slow", Now, Visibility, 10)));
        Assert.Empty(await Outbox(peer).ClaimAsync(new("peer", Now, Visibility, 10)));

        var taken = Assert.Single(await Outbox(peer).ClaimAsync(new("peer", Now + Visibility, Visibility, 10)));

        Assert.Null(await slowOutbox.RenewClaimAsync(lapsed, Now + Visibility, Visibility));
        await Assert.ThrowsAsync<RuntimePostCommitOutboxStaleClaimException>(() => slowOutbox.CompleteClaimAsync(lapsed, Delivered()).AsTask());
        var renewed = Assert.IsType<RuntimePostCommitOutboxClaim>(await Outbox(peer).RenewClaimAsync(taken, Now + 2 * Visibility, Visibility));
        await Outbox(peer).CompleteClaimAsync(renewed, Delivered());
        Assert.Equal(RuntimePostCommitOutboxStatus.Delivered, await StatusAsync(database));
    }

    [Fact]
    public async Task A_completion_that_commits_without_its_acknowledgement_counts()
    {
        await using var database = await Database.CreateAsync();
        await AcceptAsync(database, "request");
        var lost = new LoseAcknowledgement();
        await using var fixture = database.Open(null, lost);
        var claim = Assert.Single(await Outbox(fixture).ClaimAsync(new("owner", Now, Visibility, 10)));

        lost.Armed = true;
        await Outbox(fixture).CompleteClaimAsync(claim, Delivered());

        Assert.False(lost.Armed);
        Assert.Equal(RuntimePostCommitOutboxStatus.Delivered, await StatusAsync(database));
    }

    [Fact]
    public async Task A_corrupt_request_leaves_no_claim_on_the_requests_before_it()
    {
        await using var database = await Database.CreateAsync();
        await AcceptAsync(database, "first");
        await AcceptAsync(database, "second");
        await using (var editor = database.Open())
        {
            var last = await editor.Context.RuntimePostCommitOutbox.OrderBy(row => row.Id).LastAsync();
            last.ContentJson = "{}";
            await editor.Context.SaveChangesAsync();
        }

        await using var fixture = database.Open();
        await Assert.ThrowsAnyAsync<Exception>(() => Outbox(fixture).ClaimAsync(new("owner", Now, Visibility, 10)).AsTask());

        await using var reader = database.Open();
        Assert.All(await reader.Context.RuntimePostCommitOutbox.ToListAsync(), row => Assert.Equal((int)RuntimePostCommitOutboxStatus.Pending, row.Status));
    }

    [Fact]
    public async Task A_named_request_is_claimed_while_an_older_one_waits()
    {
        await using var database = await Database.CreateAsync();
        await AcceptAsync(database, "older", Now - Visibility);
        var named = await AcceptAsync(database, "named");
        await using var fixture = database.Open();
        var request = new RuntimePostCommitOutboxClaimRequest("owner", Now, Visibility, 1) { OutboxItemId = named };

        Assert.Equal(named, Assert.Single(await Outbox(fixture).ClaimAsync(request)).OutboxItemId);

        // It is not due again while its claim holds, and the older request is no substitute.
        Assert.Empty(await Outbox(fixture).ClaimAsync(request));
    }

    private static EfRuntimePostCommitOutboxStore Outbox(Fixture fixture) => new(fixture.Context, new Access(Scope));

    private static RuntimePostCommitOutboxDeliveryResult Delivered() => new(RuntimePostCommitOutboxStatus.Delivered, Now + Visibility);

    private static async Task<RuntimePostCommitOutboxStatus> StatusAsync(Database database)
    {
        await using var reader = database.Open();
        return (RuntimePostCommitOutboxStatus)(await reader.Context.RuntimePostCommitOutbox.SingleAsync()).Status;
    }

    private static async Task<string> AcceptAsync(Database database, string occurrence, DateTimeOffset? acceptedAt = null)
    {
        var actor = new WorkflowExecutionAuthoritySnapshot("tests", "trigger");
        var schema = new ValueTypeDescriptor(TypeKey, schemaVersion: 1);
        var empty = JsonSerializer.SerializeToElement(new { });
        var fingerprint = RuntimeStandaloneIngressSource.ComputeRequestFingerprint(Scope.Persistence, Scope.TenantId, "http", "http", occurrence,
            schema, RuntimeIngressAdmission.ComputeSubmittedIntent(empty, empty), actor);
        var source = new RuntimeStandaloneIngressSource(1, acceptedAt ?? Now, Scope.Persistence, Scope.TenantId, new(Scope.Persistence.Value), "http", 1, 1, "http",
            occurrence, fingerprint, schema, empty, RuntimeIngressAdmissionPolicy.Independent, actor);
        var item = RuntimePostCommitOutboxItem.CreateStandaloneIngress(source,
            new(1, source.OutboxItemId, source.Fingerprint, Scope.Persistence, [], [], []));
        await using var fixture = database.Open();
        fixture.Context.Add(RuntimePostCommitOutboxRow.ToEntity(item, Scope.Persistence.Value,
            RuntimePostCommitOutboxRow.RowId(Scope.Persistence.Value, item.OutboxItemId), 1, RuntimeSchemaWriteVersion.Outbox(fixture.Context)));
        await fixture.Context.SaveChangesAsync();
        return item.OutboxItemId;
    }

    private sealed class LoseAcknowledgement : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (!Armed) return ValueTask.FromResult(result);
            Armed = false;
            throw new IOException("The connection closed after the commit.");
        }
    }
}
