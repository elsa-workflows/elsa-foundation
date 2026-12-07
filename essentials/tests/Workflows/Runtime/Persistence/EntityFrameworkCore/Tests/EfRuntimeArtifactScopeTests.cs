using Elsa.Activities.Runtime.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Exceptions;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Recovery;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using static Elsa.Persistence.EntityFramework.Tests.ProviderFailures;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed partial class EfRuntimeArtifactScopeTests
{
    [Theory]
    [InlineData("valid")] [InlineData("expired")] [InlineData("released")] [InlineData("token")]
    [InlineData("replaced")] [InlineData("guard")] [InlineData("incarnation")]
    [InlineData("live-grant-under-guard")]
    [InlineData("stale-tracked-lease")] [InlineData("stale-tracked-coordination")]
    [InlineData("after-coordination-lock")] [InlineData("after-lease-lock")]
    [InlineData("no-transaction")] [InlineData("cancelled")]
    public async Task Actual_EF_root_commit_fence_validates_current_grants_after_locks_and_rolls_back_refusals(string scenario)
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var delay = new RootFenceDelay(clock, scenario);
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a", delay);
        await fixture.Executable.SaveBatchAsync([Executable("a"), Executable("b")]);
        var now = clock.GetUtcNow();
        var first = (await fixture.Executable.TryAcquireRootWriteLeaseAsync("a", "writer", now.AddMinutes(1), now))!;
        var last = (await fixture.Executable.TryAcquireRootWriteLeaseAsync("b", "writer", now.AddMinutes(1), now))!;
        if (scenario is "released" or "replaced" or "guard") await fixture.Executable.ReleaseRootWriteLeaseAsync(last);
        if (scenario == "replaced") Assert.NotNull(await fixture.Executable.TryAcquireRootWriteLeaseAsync("b", "writer", now.AddMinutes(2), now));
        if (scenario == "guard") Assert.NotNull(await fixture.Executable.TryBeginDeletionAsync("b", "gc", now.AddMinutes(2), now));
        if (scenario == "live-grant-under-guard")
        {
            var current = await fixture.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().SingleAsync(row => row.ArtifactId == EfRelationalIdentity.Encode("b"));
            await fixture.Executable.ReleaseRootWriteLeaseAsync(last);
            Assert.NotNull(await fixture.Executable.TryBeginDeletionAsync("b", "gc", now.AddMinutes(2), now));
            // Construct contradictory persisted authority deliberately: a matching grant must never defeat a deletion guard.
            fixture.Context.WorkflowExecutableRootWriteLeases.Add(current); await fixture.Context.SaveChangesAsync(); fixture.Context.ChangeTracker.Clear();
        }
        if (scenario == "token") last = last with { ConcurrencyToken = "forged" };
        if (scenario == "incarnation")
        {
            var old = await fixture.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().SingleAsync(row => row.ArtifactId == EfRelationalIdentity.Encode("b"));
            Assert.True(await fixture.Executable.DeleteAsync("b")); await fixture.Executable.SaveAsync(Executable("b"));
            fixture.Context.WorkflowExecutableRootWriteLeases.Add(old); await fixture.Context.SaveChangesAsync(); fixture.Context.ChangeTracker.Clear();
        }
        if (scenario == "stale-tracked-lease")
        {
            _ = await fixture.Context.WorkflowExecutableRootWriteLeases.SingleAsync(row => row.ArtifactId == EfRelationalIdentity.Encode("b"));
            Assert.True(await fixture.Executable.RenewRootWriteLeaseAsync(first, now.AddMinutes(3), now));
            Assert.True(await fixture.Executable.RenewRootWriteLeaseAsync(last, now.AddMinutes(3), now));
            clock.Advance(TimeSpan.FromMinutes(2)); // The tracked deadline has lapsed; actual grants remain live.
        }
        if (scenario == "stale-tracked-coordination")
        {
            _ = await fixture.Context.WorkflowExecutableCoordinations.SingleAsync(row => row.ArtifactId == EfRelationalIdentity.Encode("b"));
            await using var peer = database.Open("tenant-a");
            await peer.Context.WorkflowExecutableCoordinations.Where(row => row.ArtifactId == EfRelationalIdentity.Encode("b"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Revision, row => row.Revision + 1));
        }
        if (scenario == "expired") clock.Advance(TimeSpan.FromMinutes(1));
        var before = await fixture.Context.WorkflowExecutableCoordinations.AsNoTracking().OrderBy(row => row.Id).Select(row => row.Revision).ToArrayAsync();
        var published = false;
        var shouldPublish = scenario is "valid" or "stale-tracked-lease" or "stale-tracked-coordination";
        await using (var transaction = scenario == "no-transaction" ? null : await fixture.Context.Database.BeginTransactionAsync())
        {
            delay.Armed = true;
            var token = new CancellationToken(scenario == "cancelled");
            async Task Publish()
            {
                await fixture.Executable.FenceRootWriteLeasesAsync(new[] { first, last }, clock, token);
                await fixture.Store.StageCreateOrAdoptAsync(Reference("accepted-root", "b"), token);
                await fixture.Context.SaveChangesAsync(token); await transaction!.CommitAsync(token); published = true;
            }
            if (shouldPublish) await Publish();
            else if (scenario == "no-transaction") await Assert.ThrowsAsync<InvalidOperationException>(Publish);
            else if (scenario == "cancelled") await Assert.ThrowsAnyAsync<OperationCanceledException>(Publish);
            else await Assert.ThrowsAsync<Elsa.Workflows.Runtime.Core.Exceptions.WorkflowExecutableRootWriteLeaseLostException>(Publish);
            if (!published && transaction is not null) await transaction.RollbackAsync();
        }
        delay.Armed = false; fixture.Context.ChangeTracker.Clear();
        Assert.Equal(shouldPublish, published);
        Assert.Equal(shouldPublish, await fixture.Store.FindAsync("accepted-root") is not null);
        var after = await fixture.Context.WorkflowExecutableCoordinations.AsNoTracking().OrderBy(row => row.Id).Select(row => row.Revision).ToArrayAsync();
        Assert.Equal(shouldPublish ? before.Select(revision => revision + 1) : before, after);
        if (scenario is "after-coordination-lock" or "after-lease-lock") Assert.Equal(1, delay.Delays);
    }

    private sealed class RootFenceDelay(Microsoft.Extensions.Time.Testing.FakeTimeProvider clock, string scenario) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int Delays { get; private set; }
        private int matchedUpdates;
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            var table = scenario == "after-coordination-lock" ? RuntimeArtifactEfModule.WorkflowExecutableCoordinationTableName :
                scenario == "after-lease-lock" ? RuntimeArtifactEfModule.WorkflowExecutableRootWriteLeaseTableName : null;
            if (Armed && Delays == 0 && table is not null && command.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains(table, StringComparison.Ordinal) && ++matchedUpdates == 2)
            { Delays++; clock.Advance(TimeSpan.FromMinutes(1)); }
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData(false, "valid")] [InlineData(true, "valid")]
    [InlineData(false, "wrong-token")] [InlineData(true, "wrong-token")]
    [InlineData(false, "replaced")] [InlineData(true, "replaced")]
    [InlineData(false, "expired-with-lease")] [InlineData(true, "expired-with-lease")]
    [InlineData(false, "restored-reference")] [InlineData(true, "restored-reference")]
    [InlineData(false, "retired-again")] [InlineData(true, "retired-again")]
    public async Task Guarded_reference_cleanup_is_fenced_with_actual_artifact_coordination(bool ef, string scenario)
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        IWorkflowExecutableStore artifacts = ef ? fixture.Executable : new InMemoryWorkflowExecutableStore();
        IWorkflowExecutableSourceReferenceStore references = ef ? fixture.Store : new InMemoryWorkflowExecutableSourceReferenceStore(artifacts);
        var now = DateTimeOffset.UtcNow;
        await artifacts.SaveAsync(Executable("artifact"));
        var live = Reference("selected", "artifact"); await references.SaveAsync(live);
        Assert.True(await references.RetireAsync("selected", now));
        var retired = (await references.FindAsync("selected"))!;
        var guard = (await artifacts.TryBeginDeletionAsync("artifact", "cleanup", now.AddSeconds(1), now))!;
        Assert.NotNull(guard);
        if (scenario == "wrong-token") guard = new(guard.ArtifactId, guard.OperationId, "wrong");
        if (scenario == "replaced")
        {
            Assert.True(await artifacts.CancelDeletionAsync(guard));
            Assert.NotNull(await artifacts.TryBeginDeletionAsync("artifact", "replacement", now.AddMinutes(2), now));
        }
        if (scenario == "expired-with-lease")
        {
            Assert.NotNull(await artifacts.TryAcquireRootWriteLeaseAsync("artifact", "acceptance", now.AddMinutes(2), now.AddSeconds(2)));
            now = now.AddSeconds(2);
        }
        if (scenario is "restored-reference" or "retired-again")
        {
            Assert.True(await references.TryRestoreAsync(retired, retired with { DeletedAt = null, DeletedReason = null }));
            if (scenario == "retired-again") Assert.True(await references.RetireAsync("selected", now.AddSeconds(1), "retired later"));
        }
        Assert.Equal(scenario == "valid", await references.TryDeleteDoomedAsync(retired, now, guard));
        Assert.Equal(scenario == "valid", await references.FindAsync("selected") is null);
        Assert.NotNull(await artifacts.FindAsync("artifact"));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Guarded_reference_cleanup_contextualizes_provider_failure_and_requested_cancellation(bool unrequestedCancellation)
    {
        Exception cause = unrequestedCancellation ? new OperationCanceledException("provider cancellation") : new IOException("provider unavailable");
        var fault = new GuardedReferenceReadFailure(cause);
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a", fault);
        var now = DateTimeOffset.UtcNow;
        await fixture.Executable.SaveAsync(Executable("artifact")); await fixture.Store.SaveAsync(Reference("selected", "artifact"));
        await fixture.Store.RetireAsync("selected", now);
        var retired = (await fixture.Store.FindAsync("selected"))!;
        var guard = (await fixture.Executable.TryBeginDeletionAsync("artifact", "cleanup", now.AddMinutes(1), now))!;
        fault.Armed = true;
        var failure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
            fixture.Store.TryDeleteDoomedAsync(retired, now, guard).AsTask());
        Assert.Same(cause, failure.InnerException); Assert.Equal("selected", failure.Identity);
        fault.Armed = false; Assert.NotNull(await fixture.Store.FindAsync("selected"));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Store.TryDeleteDoomedAsync(retired, now, guard, cancellation.Token).AsTask());
        Assert.True(await fixture.Store.TryDeleteDoomedAsync(retired, now, guard));
    }

    private sealed class GuardedReferenceReadFailure(Exception cause) : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Armed) throw cause;
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Guarded_reference_delete_rolls_back_physical_mutation_when_coordination_revision_changes()
    {
        var conflict = new AfterGuardedReferenceDelete();
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a", conflict);
        var now = DateTimeOffset.UtcNow;
        await fixture.Executable.SaveAsync(Executable("artifact")); await fixture.Store.SaveAsync(Reference("selected", "artifact"));
        await fixture.Store.RetireAsync("selected", now);
        var retired = (await fixture.Store.FindAsync("selected"))!;
        var guard = (await fixture.Executable.TryBeginDeletionAsync("artifact", "cleanup", now.AddMinutes(1), now))!;
        conflict.Armed = true;
        Assert.True(await fixture.Store.TryDeleteDoomedAsync(retired, now, guard));
        Assert.Equal(2, conflict.Deletes); Assert.True(conflict.SawRestoredReferenceBeforeRetry);
        Assert.Null(await fixture.Store.FindAsync("selected"));
    }

    // Constructed same-transaction row conflict: SQLite's write transaction excludes a peer write at this point.
    // Proves rollback of the physical reference mutation and retry; it is not a claim of cross-provider peer races.
    private sealed class AfterGuardedReferenceDelete : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int Deletes { get; private set; }
        public bool SawRestoredReferenceBeforeRetry { get; private set; }
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && IsReferenceDelete(command) && Deletes == 1)
            {
                await using var read = command.Connection!.CreateCommand(); read.Transaction = command.Transaction;
                read.CommandText = $"SELECT COUNT(*) FROM \"{RuntimeArtifactEfModule.SourceReferenceTableName}\"";
                SawRestoredReferenceBeforeRetry = Convert.ToInt32(await read.ExecuteScalarAsync(cancellationToken)) == 1;
            }
            return result;
        }
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (Armed && IsReferenceDelete(command) && ++Deletes == 1)
            {
                await using var change = command.Connection!.CreateCommand(); change.Transaction = command.Transaction;
                change.CommandText = $"UPDATE \"{RuntimeArtifactEfModule.WorkflowExecutableCoordinationTableName}\" SET \"Revision\" = \"Revision\" + 1";
                await change.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
        private static bool IsReferenceDelete(DbCommand command) => command.CommandText.TrimStart().StartsWith("DELETE", StringComparison.OrdinalIgnoreCase) &&
            command.CommandText.Contains(RuntimeArtifactEfModule.SourceReferenceTableName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malformed_utf16_artifact_identities_round_trip_through_json_and_sqlite_projections()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var malformed = "identity-" + '\uD800';

        await fixture.Executable.SaveAsync(Executable(malformed, "safe-artifact-hash"));
        await fixture.Template.SaveAsync(Template(malformed, "template-hash"));
        await fixture.Store.SaveAsync(new WorkflowExecutableSourceReference(
            malformed, malformed, "WorkflowDefinition", malformed, "1", malformed, malformed, "1",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, WorkflowExecutableReferenceScope.Published));

        Assert.Equal(malformed, (await fixture.Executable.FindAsync(malformed))!.Identity.ArtifactId);
        Assert.Equal(malformed, (await fixture.Template.FindAsync(malformed))!.TemplateId);
        var reference = await fixture.Store.FindAsync(malformed);
        Assert.Equal(malformed, reference!.SourceReferenceId);
        Assert.Equal(malformed, reference.ArtifactId);
        Assert.Equal(malformed, reference.DefinitionId);
        Assert.Equal(malformed, reference.DefinitionVersionId);

        var executableRow = await fixture.Context.WorkflowExecutables.SingleAsync();
        var templateRow = await fixture.Context.ExecutableActivityTemplates.SingleAsync();
        var referenceRow = await fixture.Context.WorkflowExecutableSourceReferences.SingleAsync();
        Assert.Equal(Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode(malformed), executableRow.ArtifactId);
        Assert.Equal(Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode(malformed), templateRow.TemplateId);
        Assert.Equal(Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode(malformed), referenceRow.SourceReferenceId);
        Assert.DoesNotContain('\uD800', executableRow.ContentJson);
        Assert.DoesNotContain('\uD800', templateRow.ContentJson);
        Assert.DoesNotContain('\uD800', referenceRow.ContentJson);
    }

    [Fact]
    public async Task Malformed_utf16_dictionary_keys_round_trip_through_runtime_artifact_json()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var malformedKey = "metadata-" + '\uD800';

        await fixture.Executable.SaveAsync(Executable(
            "malformed-metadata-key",
            compatibilityMetadata: new Dictionary<string, string> { [malformedKey] = "value" }));

        var roundTrip = await fixture.Executable.FindAsync("malformed-metadata-key");

        Assert.NotNull(roundTrip);
        Assert.Equal("value", roundTrip!.CompatibilityMetadata[malformedKey]);
    }

    [Fact]
    public async Task Source_reference_ids_are_isolated_when_tenants_reuse_the_same_id()
    {
        await using var database = await Database.CreateAsync();
        await using var tenantA = database.Open("tenant-a");
        await using var tenantB = database.Open("tenant-b");

        await tenantA.Store.SaveAsync(Reference("same-ref", "artifact-a"));
        await tenantB.Store.SaveAsync(Reference("same-ref", "artifact-b"));

        Assert.Equal("artifact-a", (await tenantA.Store.FindAsync("same-ref"))!.ArtifactId);
        Assert.Equal("artifact-b", (await tenantB.Store.FindAsync("same-ref"))!.ArtifactId);
    }

    [Fact]
    public async Task Executables_and_templates_isolate_same_logical_ids_and_allow_privileged_scoped_access()
    {
        await using var database = await Database.CreateAsync();
        await using var tenantA = database.Open("tenant-a");
        await using var tenantB = database.Open("tenant-b");
        await tenantA.Executable.SaveAsync(Executable("same-artifact"));
        await tenantB.Executable.SaveAsync(Executable("same-artifact"));
        await tenantA.Store.SaveAsync(Reference("same-ref", "artifact-a"));
        await tenantB.Store.SaveAsync(Reference("same-ref", "artifact-b"));
        await tenantA.Template.SaveAsync(Template("same-template", "hash-a"));
        await tenantB.Template.SaveAsync(Template("same-template", "hash-b"));
        Assert.Equal("same-artifact", (await tenantA.Executable.FindAsync("same-artifact"))!.Identity.ArtifactId);
        Assert.Null(await tenantA.Template.FindByHashAsync("hash-b"));
        Assert.Equal("hash-b", (await tenantB.Template.FindByHashAsync("hash-b"))!.TemplateHash);

        await using var privileged = database.Open(PersistenceAccessContext.PrivilegedScoped(new PersistenceScope("tenant-a"), new PersistenceAccessPurpose("maintenance")));
        Assert.NotNull(await privileged.Executable.FindAsync("same-artifact"));
        Assert.NotNull(await privileged.Template.FindAsync("same-template"));
        Assert.NotNull(await privileged.Store.FindAsync("same-ref"));
    }

    [Fact]
    public async Task Global_and_across_scope_access_are_rejected_before_querying()
    {
        await using var database = await Database.CreateAsync();
        await using var global = database.Open(PersistenceAccessContext.Global);
        await Assert.ThrowsAsync<InvalidOperationException>(() => global.Store.FindAsync("ref").AsTask());

        await using var across = database.Open(PersistenceAccessContext.PrivilegedAcrossScopes(new PersistenceAccessPurpose("gc")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => across.Store.ListUnreferencedArtifactIdsAsync(new(["artifact"]), DateTimeOffset.UtcNow).AsTask());
    }

    [Fact]
    public async Task Unreferenced_lookup_requires_exact_artifact_value_after_hash_projection_collision()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Store.SaveAsync(Reference("ref-b", "artifact-b"));

        var row = await fixture.Context.WorkflowExecutableSourceReferences.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("artifact-b"));
        row.ArtifactIdHash = Elsa.Persistence.EntityFramework.EfRelationalIdentity.Hash("artifact-a");
        await fixture.Context.SaveChangesAsync();

        var unreferenced = await fixture.Store.ListUnreferencedArtifactIdsAsync(new(["artifact-a", "artifact-b"]), DateTimeOffset.UtcNow);
        Assert.Equal(["artifact-a", "artifact-b"], unreferenced);
    }

    [Fact]
    public async Task Unreferenced_lookup_is_bounded_to_the_finite_candidate_set()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Store.SaveAsync(Reference("ref-live", "artifact-live"));
        await fixture.Store.SaveAsync(Reference("ref-other", "artifact-other"));

        var unreferenced = await fixture.Store.ListUnreferencedArtifactIdsAsync(new(["artifact-live", "artifact-missing"]), DateTimeOffset.UtcNow);

        Assert.Equal(["artifact-missing"], unreferenced);
    }

    [Fact]
    public async Task Permanent_and_explicit_max_expiry_references_remain_distinct_at_max_value()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var now = DateTimeOffset.MaxValue;
        var permanent = Reference("permanent-reference", "permanent-artifact");
        var explicitMax = Reference("explicit-max-reference", "explicit-max-artifact") with { ExpiresAt = now };

        await fixture.Store.SaveAsync(permanent);
        await fixture.Store.SaveAsync(explicitMax);

        var live = await fixture.Store.ListPageAsync(new(null, true, now, 10));
        Assert.Equal(["permanent-reference"], live.Items.Select(x => x.SourceReferenceId));

        var unreferenced = await fixture.Store.ListUnreferencedArtifactIdsAsync(
            new(["permanent-artifact", "explicit-max-artifact"]),
            now);
        Assert.Equal(["explicit-max-artifact"], unreferenced);

        var deleted = await fixture.Store.DeleteExpiredOrRetiredAsync(new(10), now);
        Assert.Equal(["explicit-max-reference"], deleted);
        Assert.NotNull(await fixture.Store.FindAsync("permanent-reference"));
        Assert.Null(await fixture.Store.FindAsync("explicit-max-reference"));
    }

    [Fact]
    public async Task Source_reference_expiry_projection_is_nullable_and_indexed()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var entity = fixture.Context.Model.FindEntityType(typeof(WorkflowExecutableSourceReferenceEntity))!;
        var expiry = entity.FindProperty(nameof(WorkflowExecutableSourceReferenceEntity.ExpiresAtUtcTicks))!;

        Assert.Equal(typeof(long?), expiry.ClrType);
        Assert.True(expiry.IsNullable);
        Assert.Equal("INTEGER", expiry.GetColumnType());
        Assert.Contains(
            entity.GetIndexes(),
            index => index.Properties.Select(property => property.Name).SequenceEqual(
                [
                    nameof(WorkflowExecutableSourceReferenceEntity.ScopeKeyHash),
                    nameof(WorkflowExecutableSourceReferenceEntity.IsRetired),
                    nameof(WorkflowExecutableSourceReferenceEntity.ExpiresAtUtcTicks)
                ]));
    }

    [Fact]
    public async Task Unreferenced_lookup_uses_exact_bounded_existence_queries_per_candidate()
    {
        await using var database = await Database.CreateAsync();
        var interceptor = new ReaderCommandInterceptor();
        await using var fixture = database.Open("tenant-a", interceptor);
        await fixture.Store.SaveAsync(Reference("ref-live", "artifact-live"));
        await fixture.Store.SaveAsync(Reference("ref-other", "artifact-other"));
        interceptor.Commands.Clear();

        var unreferenced = await fixture.Store.ListUnreferencedArtifactIdsAsync(
            new(["artifact-live", "artifact-missing"]),
            DateTimeOffset.UtcNow);

        Assert.Equal(["artifact-missing"], unreferenced);
        Assert.Equal(2, interceptor.Commands.Count);
        Assert.All(interceptor.Commands, command => Assert.Contains("LIMIT", command, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Constrained_artifact_and_source_reference_inputs_are_rejected_before_database_access()
    {
        await using var database = await Database.CreateAsync();
        var interceptor = new ReaderCommandInterceptor();
        await using var fixture = database.Open("tenant-a", interceptor);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.Executable.SaveAsync(
            Executable("artifact", new string('h', RuntimeArtifactEfModule.HashMaximumLength + 1))).AsTask());

        var reference = Reference("reference", "artifact");
        var invalidReferences = new[]
        {
            reference with { SourceReferenceId = new string('s', RuntimeArtifactEfModule.IdentityMaximumLength + 1) },
            reference with { ArtifactId = new string('a', RuntimeArtifactEfModule.IdentityMaximumLength + 1) },
            reference with { DefinitionId = new string('d', RuntimeArtifactEfModule.IdentityMaximumLength + 1) },
            reference with { DefinitionVersionId = new string('v', RuntimeArtifactEfModule.IdentityMaximumLength + 1) }
        };
        foreach (var invalid in invalidReferences)
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.Store.SaveAsync(invalid).AsTask());

        Assert.Empty(interceptor.Commands);
    }

    [Fact]
    public async Task Cleanup_does_not_delete_a_successor_recreated_after_selection()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        var expired = Reference("cleanup-recreated-ref", "artifact-a") with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        await seed.Store.SaveAsync(expired);
        await seed.DisposeAsync();

        await using var current = database.Open("tenant-a");
        var interleaving = new RecreateAfterClaimReadInterceptor(async () =>
        {
            await DeleteAllReferencesAsync(current);
            await current.Store.SaveAsync(expired with { ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
        }, triggerAfterReaders: 1);
        await using var stale = database.Open("tenant-a", interleaving);

        var deleted = await stale.Store.DeleteExpiredOrRetiredAsync(new(1), DateTimeOffset.UtcNow);

        Assert.Empty(deleted);
        Assert.NotNull(await current.Store.FindAsync(expired.SourceReferenceId));
    }

    [Fact]
    public async Task Template_save_uses_content_comparison_and_authenticated_bound_cursor()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Template.SaveAsync(Template("template-a", "hash-a"));
        await fixture.Template.SaveAsync(Template("template-a", "hash-a"));
        await fixture.Template.SaveAsync(Template("template-b", "hash-b"));

        var first = await fixture.Template.ListPageAsync(new RuntimeStorePageRequest(1));
        Assert.Single(first.Items);
        Assert.NotNull(first.NextContinuationToken);
        var second = await fixture.Template.ListPageAsync(new RuntimeStorePageRequest(1, first.NextContinuationToken));
        Assert.Single(second.Items);
        Assert.Equal("template-b", second.Items[0].TemplateId);

        var row = await fixture.Context.ExecutableActivityTemplates.SingleAsync(x => x.TemplateId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("template-a"));
        row.ContentJson = "{}";
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Template.FindAsync("template-a").AsTask());
    }

    [Fact]
    public async Task Template_idempotent_save_rejects_mismatched_existing_incarnations()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var template = Template("template-incarnation", "template-incarnation-hash");
        await fixture.Template.SaveAsync(template);

        var claim = await fixture.Context.ExecutableActivityTemplateHashClaims.SingleAsync();
        claim.IncarnationId = "different-incarnation";
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Template.SaveAsync(template).AsTask());
    }

    [Fact]
    public async Task Template_create_reconciliation_rejects_a_mismatched_winner_pair()
    {
        await using var database = await Database.CreateAsync();
        var template = Template("template-reconciliation", "template-reconciliation-hash");
        await using var winner = database.Open("tenant-a");
        await winner.Template.SaveAsync(template);
        var claim = await winner.Context.ExecutableActivityTemplateHashClaims.SingleAsync();
        claim.IncarnationId = "different-incarnation";
        await winner.Context.SaveChangesAsync();
        winner.Context.ChangeTracker.Clear();

        await using var contender = database.Open(
            "tenant-a",
            new HideTemplateLookupInterceptor(9),
            new AlwaysUniqueTemplateSaveInterceptor());

        await Assert.ThrowsAsync<InvalidDataException>(() => contender.Template.SaveAsync(template).AsTask());
    }

    [Fact]
    public async Task Template_hash_claims_reject_collisions_and_corrupt_owners()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Template.SaveAsync(Template("template-a", "shared-hash"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Template.SaveAsync(Template("template-b", "shared-hash")).AsTask());

        var claim = await fixture.Context.ExecutableActivityTemplateHashClaims.SingleAsync();
        claim.ContentJson = "{\"templateHash\":\"shared-hash\",\"templateId\":\"other\"}";
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Template.FindByHashAsync("shared-hash").AsTask());
    }

    [Fact]
    public async Task Template_hash_lookup_rejects_a_row_projection_that_disagrees_with_its_claim()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Template.SaveAsync(Template("template-hash-projection", "hash-projection"));

        var row = await fixture.Context.ExecutableActivityTemplates.SingleAsync();
        row.TemplateHash = "different-hash";
        row.TemplateHashHash = Elsa.Persistence.EntityFramework.EfRelationalIdentity.Hash("different-hash");
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Template.FindByHashAsync("hash-projection").AsTask());
    }

    [Fact]
    public async Task Template_delete_rejects_a_row_hash_that_no_longer_matches_its_claim()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Template.SaveAsync(Template("template-delete-hash", "hash-before"));

        var row = await fixture.Context.ExecutableActivityTemplates.SingleAsync();
        var envelope = JsonNode.Parse(row.ContentJson)!.AsObject();
        envelope["templateHash"] = Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("hash-after");
        envelope["template"]!.AsObject()["templateHash"] = "hash-after";
        row.TemplateHash = "hash-after";
        row.TemplateHashHash = Elsa.Persistence.EntityFramework.EfRelationalIdentity.Hash("hash-after");
        row.ContentJson = envelope.ToJsonString();
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Template.DeleteAsync("template-delete-hash").AsTask());
    }

    [Fact]
    public async Task Source_reference_definition_projection_and_cursor_shape_are_verified()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Store.SaveAsync(Reference("ref-a", "artifact-a"));
        var first = await fixture.Store.ListByArtifactPageAsync(new("artifact-a", 1));
        Assert.Single(first.Items);
        Assert.Null(first.NextContinuationToken);

        var row = await fixture.Context.WorkflowExecutableSourceReferences.SingleAsync();
        row.DefinitionId = "different-definition";
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Store.FindAsync("ref-a").AsTask());
    }

    [Fact]
    public async Task Source_reference_page_cursor_is_authenticated_and_query_bound()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Store.SaveAsync(Reference("ref-a", "artifact-a"));
        await fixture.Store.SaveAsync(Reference("ref-b", "artifact-b"));
        var first = await fixture.Store.ListPageAsync(new(null, false, null, 1));
        Assert.NotNull(first.NextContinuationToken);
        var token = first.NextContinuationToken!;
        var payloadStart = token.IndexOf('.') + 1;
        var tampered = token[..payloadStart] + (token[payloadStart] == 'A' ? 'B' : 'A') + token[(payloadStart + 1)..];
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Store.ListPageAsync(new(null, false, null, 1, tampered)).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => fixture.Store.ListPageAsync(new(WorkflowExecutableReferenceScope.Published, false, null, 1, token)).AsTask());
    }

    [Fact]
    public async Task Source_reference_pages_narrow_to_one_definition_within_the_scope_and_bind_the_cursor_to_it()
    {
        // Spec 1255: a run-time dispatch asks for the live publications of the one definition its target names.
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await using var other = database.Open("tenant-b");
        var now = DateTimeOffset.UtcNow.AddMinutes(1);
        await fixture.Store.SaveAsync(Reference("ref-a1", "artifact-a1", "acme-orders"));
        await fixture.Store.SaveAsync(Reference("ref-a2", "artifact-a2", "acme-orders"));
        await fixture.Store.SaveAsync(Reference("ref-a3", "artifact-a3", "acme-orders"));
        await fixture.Store.SaveAsync(Reference("ref-b1", "artifact-b1", "acme-invoices"));
        await other.Store.SaveAsync(Reference("ref-other", "artifact-other", "acme-orders"));
        Assert.True(await fixture.Store.RetireAsync("ref-a3", now, "activation-replaced"));

        var live = await fixture.Store.ListAllByDefinitionAsync(
            "acme-orders", WorkflowExecutableReferenceScope.Published, liveOnly: true, now: now);
        Assert.Equal(["ref-a1", "ref-a2"], live.Select(x => x.SourceReferenceId).Order(StringComparer.Ordinal));
        Assert.Empty(await fixture.Store.ListAllByDefinitionAsync("acme-absent"));

        var first = await fixture.Store.ListPageAsync(new(null, false, null, 2) { DefinitionId = "acme-orders" });
        Assert.Equal(2, first.Items.Count);
        var token = Assert.IsType<string>(first.NextContinuationToken);
        var second = await fixture.Store.ListPageAsync(new(null, false, null, 2, token) { DefinitionId = "acme-orders" });
        Assert.Single(second.Items);
        Assert.Null(second.NextContinuationToken);
        Assert.All(first.Items.Concat(second.Items), x => Assert.Equal("acme-orders", x.DefinitionId));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fixture.Store.ListPageAsync(new(null, false, null, 2, token) { DefinitionId = "acme-invoices" }).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fixture.Store.ListPageAsync(new(null, false, null, 2, token)).AsTask());
    }

    [Fact]
    public async Task Definition_version_pages_allow_only_authorized_across_scope_reads_with_collision_safe_ordering()
    {
        await using var database = await Database.CreateAsync();
        await using var tenantA = database.Open("tenant-a");
        await using var tenantB = database.Open("tenant-b");
        var version = "shared-definition-version";
        await tenantA.Store.SaveAsync(Reference("same-ref", "artifact-a") with { DefinitionVersionId = version, TenantId = "tenant-a" });
        await tenantB.Store.SaveAsync(Reference("same-ref", "artifact-b") with { DefinitionVersionId = version, TenantId = "tenant-b" });

        var ordinary = await tenantA.Store.ListByDefinitionVersionPageAsync(new(version, 10));
        Assert.Equal(["tenant-a"], ordinary.Items.Select(item => item.TenantId));

        await using var across = database.Open(PersistenceAccessContext.PrivilegedAcrossScopes(new PersistenceAccessPurpose("definition-export")));
        var first = await across.Store.ListByDefinitionVersionPageAsync(new(version, 1));
        Assert.Single(first.Items);
        Assert.NotNull(first.NextContinuationToken);
        var second = await across.Store.ListByDefinitionVersionPageAsync(new(version, 1, first.NextContinuationToken));
        Assert.Single(second.Items);
        Assert.Null(second.NextContinuationToken);
        Assert.Equal(["tenant-a", "tenant-b"], new[] { first.Items[0].TenantId, second.Items[0].TenantId }.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Definition_version_pages_order_scopes_beyond_artifact_bound_with_supplementary_unicode()
    {
        await using var database = await Database.CreateAsync();
        var firstScope = "scope-" + new string('a', 200);
        var secondScope = "scope-" + string.Concat(Enumerable.Repeat("😀", 100));
        await using var first = database.Open(firstScope);
        await using var second = database.Open(secondScope);
        await first.Store.SaveAsync(Reference("same-ref", "artifact-a") with { DefinitionVersionId = "shared-version", TenantId = firstScope });
        await second.Store.SaveAsync(Reference("same-ref", "artifact-b") with { DefinitionVersionId = "shared-version", TenantId = secondScope });

        await using var across = database.Open(PersistenceAccessContext.PrivilegedAcrossScopes(new PersistenceAccessPurpose("definition-export")));
        var page = await across.Store.ListByDefinitionVersionPageAsync(new("shared-version", 10));

        Assert.Equal([firstScope, secondScope], page.Items.Select(item => item.TenantId!).ToArray());
    }

    [Fact]
    public async Task Definition_version_pages_reject_global_access_and_cross_shape_continuations()
    {
        await using var database = await Database.CreateAsync();
        await using var tenant = database.Open("tenant-a");
        await tenant.Store.SaveAsync(Reference("ref-a", "artifact-a"));
        var scoped = await tenant.Store.ListByDefinitionVersionPageAsync(new("definition-version", 1));
        Assert.Null(scoped.NextContinuationToken);

        await using var global = database.Open(PersistenceAccessContext.Global);
        await Assert.ThrowsAsync<InvalidOperationException>(() => global.Store.ListByDefinitionVersionPageAsync(new("definition", 1)).AsTask());

        await tenant.Store.SaveAsync(Reference("ref-b", "artifact-b") with { DefinitionVersionId = "definition-version" });
        scoped = await tenant.Store.ListByDefinitionVersionPageAsync(new("definition-version", 1));
        Assert.NotNull(scoped.NextContinuationToken);
        await using var across = database.Open(PersistenceAccessContext.PrivilegedAcrossScopes(new PersistenceAccessPurpose("definition-export")));
        await Assert.ThrowsAsync<ArgumentException>(() => across.Store.ListByDefinitionVersionPageAsync(new("definition-version", 1, scoped.NextContinuationToken)).AsTask());
    }

    [Fact]
    public async Task Doomed_delete_does_not_remove_a_reference_restored_after_its_snapshot()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        var retired = Reference("doomed-restored-ref", "artifact-a").Retire(DateTimeOffset.UtcNow.AddMinutes(-1), "replaced");
        await seed.Store.SaveAsync(retired);
        await seed.DisposeAsync();

        await using var collector = database.Open("tenant-a");
        await using var activation = database.Open("tenant-a");
        var snapshot = await collector.Store.FindAsync(retired.SourceReferenceId);
        Assert.True(await activation.Store.TryRestoreAsync(snapshot!, snapshot! with { DeletedAt = null, DeletedReason = null }));

        Assert.False(await collector.Store.TryDeleteDoomedAsync(snapshot!, DateTimeOffset.UtcNow));

        Assert.Null((await activation.Store.FindAsync(retired.SourceReferenceId))!.DeletedAt);
    }

    [Fact]
    public async Task Doomed_delete_loses_to_a_restore_committed_between_its_read_and_its_delete()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        var retired = Reference("doomed-race-ref", "artifact-a").Retire(DateTimeOffset.UtcNow.AddMinutes(-1), "replaced");
        await seed.Store.SaveAsync(retired);
        await seed.DisposeAsync();

        await using var activation = database.Open("tenant-a");
        await using var collector = database.Open("tenant-a", RestoreBeforeDelete(activation, retired));
        var snapshot = await collector.Store.FindAsync(retired.SourceReferenceId);

        Assert.False(await collector.Store.TryDeleteDoomedAsync(snapshot!, DateTimeOffset.UtcNow));

        Assert.Empty(collector.Context.ChangeTracker.Entries());
        Assert.Null((await activation.Store.FindAsync(retired.SourceReferenceId))!.DeletedAt);
    }

    [Fact]
    public async Task Doomed_delete_loses_to_a_reference_recreated_between_its_read_and_its_delete()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        var retired = Reference("doomed-recreated-ref", "artifact-a").Retire(DateTimeOffset.UtcNow.AddMinutes(-1), "replaced");
        await seed.Store.SaveAsync(retired);
        await seed.DisposeAsync();

        // The successor is identical to the snapshot (same id, still retired, same revision), so only the incarnation tells them apart.
        await using var activation = database.Open("tenant-a");
        await using var collector = database.Open("tenant-a", new RecreateBeforeTransactionInterceptor(async () =>
        {
            await DeleteAllReferencesAsync(activation);
            await activation.Store.SaveAsync(retired);
        }));
        var snapshot = await collector.Store.FindAsync(retired.SourceReferenceId);
        var originalIncarnation = await IncarnationOfAsync(activation);

        Assert.False(await collector.Store.TryDeleteDoomedAsync(snapshot!, DateTimeOffset.UtcNow));

        Assert.Empty(collector.Context.ChangeTracker.Entries());
        Assert.NotNull(await activation.Store.FindAsync(retired.SourceReferenceId));
        Assert.NotEqual(originalIncarnation, await IncarnationOfAsync(activation));
    }

    [Fact]
    public async Task Sweep_keeps_a_reference_restored_after_the_collector_read_it()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        var retired = Reference("sweep-race-ref", "artifact-a").Retire(DateTimeOffset.UtcNow.AddMinutes(-1), "replaced");
        await seed.Store.SaveAsync(retired);
        await seed.DisposeAsync();

        await using var activation = database.Open("tenant-a");
        await using var collector = database.Open("tenant-a", RestoreBeforeDelete(activation, retired));
        var garbageCollector = new WorkflowExecutableReferenceGarbageCollector(
            collector.Executable, collector.Store, TimeProvider.System, NullLogger<WorkflowExecutableReferenceGarbageCollector>.Instance);

        var result = await garbageCollector.SweepAsync();

        Assert.Equal(0, result.DeletedReferenceCount);
        Assert.Null((await activation.Store.FindAsync(retired.SourceReferenceId))!.DeletedAt);
    }

    [Fact]
    public async Task Doomed_delete_removes_a_reference_that_is_still_retired_or_expired()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var now = DateTimeOffset.UtcNow;
        var retired = Reference("doomed-retired-ref", "artifact-a").Retire(now.AddMinutes(-1), "replaced");
        var expired = Reference("doomed-expired-ref", "artifact-a") with { ExpiresAt = now.AddMinutes(-1) };
        var live = Reference("doomed-live-ref", "artifact-a");
        await fixture.Store.SaveAsync(retired);
        await fixture.Store.SaveAsync(expired);
        await fixture.Store.SaveAsync(live);

        Assert.True(await fixture.Store.TryDeleteDoomedAsync(retired, now));
        Assert.True(await fixture.Store.TryDeleteDoomedAsync(expired, now));
        Assert.False(await fixture.Store.TryDeleteDoomedAsync(live, now));

        Assert.Null(await fixture.Store.FindAsync(retired.SourceReferenceId));
        Assert.Null(await fixture.Store.FindAsync(expired.SourceReferenceId));
        Assert.NotNull(await fixture.Store.FindAsync(live.SourceReferenceId));
    }

    [Fact]
    public async Task Source_reference_stale_conditional_update_cannot_touch_a_recreated_successor()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        var original = Reference("recreated-ref", "artifact-a");
        await seed.Store.SaveAsync(original);
        await seed.DisposeAsync();

        await using var current = database.Open("tenant-a");
        var interleaving = new RecreateBeforeSaveInterceptor(async () =>
        {
            await DeleteAllReferencesAsync(current);
            await current.Store.SaveAsync(original);
        });
        await using var fixture = database.Open("tenant-a", interleaving);
        var stale = await fixture.Store.FindAsync(original.SourceReferenceId);

        var result = await fixture.Store.TryRetireAsync(stale!, stale!.Retire(DateTimeOffset.UtcNow, "stale"));

        Assert.False(result);
        Assert.Empty(fixture.Context.ChangeTracker.Entries());
        Assert.Null((await fixture.Store.FindAsync(original.SourceReferenceId))!.DeletedAt);
    }

    [Fact]
    public async Task Source_reference_stale_conditional_restore_cannot_touch_a_recreated_successor()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        var retired = Reference("recreated-retired-ref", "artifact-a").Retire(DateTimeOffset.UtcNow, "retired");
        await seed.Store.SaveAsync(retired);
        await seed.DisposeAsync();

        await using var current = database.Open("tenant-a");
        var interleaving = new RecreateBeforeSaveInterceptor(async () =>
        {
            await DeleteAllReferencesAsync(current);
            await current.Store.SaveAsync(retired with { DeletedAt = null, DeletedReason = null });
        });
        await using var fixture = database.Open("tenant-a", interleaving);
        var stale = await fixture.Store.FindAsync(retired.SourceReferenceId);

        var result = await fixture.Store.TryRestoreAsync(stale!, stale! with { DeletedAt = null, DeletedReason = null });

        Assert.False(result);
        Assert.Null((await fixture.Store.FindAsync(retired.SourceReferenceId))!.DeletedAt);
    }

    [Fact]
    public async Task Workflow_executable_stale_pair_delete_cannot_touch_a_recreated_successor()
    {
        await using var database = await Database.CreateAsync();
        await using var stale = database.Open("tenant-a");
        await using var current = database.Open("tenant-a");
        await current.Executable.SaveAsync(Executable("recreated-artifact"));
        var staleArtifact = await stale.Context.WorkflowExecutables.SingleAsync();
        var staleCoordination = await stale.Context.WorkflowExecutableCoordinations.SingleAsync();

        Assert.True(await current.Executable.DeleteAsync("recreated-artifact"));
        await current.Executable.SaveAsync(Executable("recreated-artifact"));
        stale.Context.RemoveRange(staleArtifact, staleCoordination);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.Context.SaveChangesAsync());
        Assert.NotNull(await current.Executable.FindAsync("recreated-artifact"));
    }

    [Fact]
    public async Task Template_stale_pair_delete_cannot_touch_a_recreated_successor()
    {
        await using var database = await Database.CreateAsync();
        await using var stale = database.Open("tenant-a");
        await using var current = database.Open("tenant-a");
        await current.Template.SaveAsync(Template("recreated-template", "recreated-hash"));
        var staleTemplate = await stale.Context.ExecutableActivityTemplates.SingleAsync();
        var staleClaim = await stale.Context.ExecutableActivityTemplateHashClaims.SingleAsync();

        Assert.True(await current.Template.DeleteAsync("recreated-template"));
        await current.Template.SaveAsync(Template("recreated-template", "recreated-hash"));
        stale.Context.RemoveRange(staleTemplate, staleClaim);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => stale.Context.SaveChangesAsync());
        Assert.NotNull(await current.Template.FindAsync("recreated-template"));
    }

    [Fact]
    public async Task Template_delete_returns_false_when_same_id_is_recreated_with_a_different_hash()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Template.SaveAsync(Template("recreated-template-different-hash", "old-hash"));
        await seed.DisposeAsync();

        await using var current = database.Open("tenant-a");
        var interleaving = new RecreateAfterClaimReadInterceptor(async () =>
        {
            Assert.True(await current.Template.DeleteAsync("recreated-template-different-hash"));
            await current.Template.SaveAsync(Template("recreated-template-different-hash", "new-hash"));
        });
        await using var stale = database.Open("tenant-a", interleaving);

        Assert.False(await stale.Template.DeleteAsync("recreated-template-different-hash"));
        Assert.Empty(stale.Context.ChangeTracker.Entries());
        Assert.Equal("new-hash", (await current.Template.FindAsync("recreated-template-different-hash"))!.TemplateHash);
    }

    [Fact]
    public async Task Executable_save_is_idempotent_and_batch_failure_rolls_back_new_rows()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");

        await fixture.Executable.SaveAsync(Executable("same-artifact"));
        await fixture.Executable.SaveAsync(Executable("same-artifact"));
        Assert.NotNull(await fixture.Executable.FindAsync("same-artifact"));

        await fixture.Executable.SaveAsync(Executable("incomplete"));
        var coordination = await fixture.Context.WorkflowExecutableCoordinations
            .SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("incomplete"));
        fixture.Context.WorkflowExecutableCoordinations.Remove(coordination);
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable.SaveBatchAsync(
            [Executable("new-artifact"), Executable("incomplete")]).AsTask());
        Assert.Null(await fixture.Executable.FindAsync("new-artifact"));
    }

    [Fact]
    public async Task Executable_idempotent_save_preserves_the_first_pinned_side_effect_profile()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var original = Executable(
            "profile-artifact",
            "profile-hash",
            activityContract: PinnedContract(SideEffectProfile.External));
        var candidate = Executable(
            "profile-artifact",
            "profile-hash",
            activityContract: PinnedContract(SideEffectProfile.ReplaySafe));

        await fixture.Executable.SaveAsync(original);
        // Same identity/hash is an immutable no-op; the candidate profile must not overwrite the first row.
        await fixture.Executable.SaveAsync(candidate);

        var persisted = await fixture.Executable.FindAsync(original.Identity.ArtifactId);
        Assert.NotNull(persisted);
        Assert.Equal(SideEffectProfile.External, persisted!.RootActivity.ActivityContract!.SideEffectProfile);
        Assert.Equal(original.RootActivity.ActivityContract.SchemaFingerprint, persisted.RootActivity.ActivityContract.SchemaFingerprint);
        Assert.NotEqual(candidate.RootActivity.ActivityContract.SchemaFingerprint, persisted.RootActivity.ActivityContract.SchemaFingerprint);
    }

    [Fact]
    public async Task Executable_idempotent_save_rejects_mismatched_existing_incarnations()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("mismatched-incarnation"));

        var coordination = await fixture.Context.WorkflowExecutableCoordinations
            .SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("mismatched-incarnation"));
        coordination.IncarnationId = "different-incarnation";
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable
            .SaveAsync(Executable("mismatched-incarnation"))
            .AsTask());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Executable_profiles_with_distinct_hashes_persist_and_read_independently_in_both_orders(bool replaySafeFirst)
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var previouslyColliding = ProfileExecutable(SideEffectProfile.External, omitContractFromHash: true);
        var external = ProfileExecutable(SideEffectProfile.External);
        var replaySafe = ProfileExecutable(SideEffectProfile.ReplaySafe);

        Assert.NotEqual(previouslyColliding.Identity.ArtifactHash, external.Identity.ArtifactHash);
        Assert.NotEqual(previouslyColliding.Identity.ArtifactId, external.Identity.ArtifactId);
        Assert.NotEqual(external.Identity.ArtifactHash, replaySafe.Identity.ArtifactHash);
        Assert.NotEqual(external.Identity.ArtifactId, replaySafe.Identity.ArtifactId);
        await fixture.Executable.SaveAsync(previouslyColliding);
        var originalRow = await fixture.Context.WorkflowExecutables.SingleAsync(
            x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode(previouslyColliding.Identity.ArtifactId));
        var originalContentJson = originalRow.ContentJson;
        if (replaySafeFirst)
        {
            await fixture.Executable.SaveAsync(replaySafe);
            await fixture.Executable.SaveAsync(external);
        }
        else
        {
            await fixture.Executable.SaveAsync(external);
            await fixture.Executable.SaveAsync(replaySafe);
        }

        var persistedExternal = await fixture.Executable.FindAsync(external.Identity.ArtifactId);
        var persistedReplaySafe = await fixture.Executable.FindAsync(replaySafe.Identity.ArtifactId);
        var persistedCollision = await fixture.Executable.FindAsync(previouslyColliding.Identity.ArtifactId);

        Assert.Equal(SideEffectProfile.External, persistedExternal?.RootActivity.ActivityContract?.SideEffectProfile);
        Assert.Equal(SideEffectProfile.ReplaySafe, persistedReplaySafe?.RootActivity.ActivityContract?.SideEffectProfile);
        Assert.Equal(external.Identity.ArtifactHash, persistedExternal?.Identity.ArtifactHash);
        Assert.Equal(replaySafe.Identity.ArtifactHash, persistedReplaySafe?.Identity.ArtifactHash);
        Assert.Equal(previouslyColliding.Identity.ArtifactHash, persistedCollision?.Identity.ArtifactHash);
        Assert.Equal(SideEffectProfile.External, persistedCollision?.RootActivity.ActivityContract?.SideEffectProfile);
        var preservedRow = await fixture.Context.WorkflowExecutables.AsNoTracking().SingleAsync(
            x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode(previouslyColliding.Identity.ArtifactId));
        Assert.Equal(originalContentJson, preservedRow.ContentJson);
        Assert.Equal(3, await fixture.Context.WorkflowExecutables.CountAsync());
    }

    [Fact]
    public async Task Concurrent_idempotent_executable_saves_reconcile_a_complete_winner()
    {
        await using var database = await Database.CreateFileAsync();
        await using var winner = database.Open("tenant-a");
        var candidate = Executable("concurrent-artifact");
        var interleaving = new RecreateAfterExecutableReadsInterceptor(() => winner.Executable.SaveAsync(candidate).AsTask());
        await using var loser = database.Open("tenant-a", interleaving);

        await loser.Executable.SaveAsync(candidate);

        Assert.NotNull(await loser.Executable.FindAsync(candidate.Identity.ArtifactId));
        Assert.Empty(loser.Context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Concurrent_idempotent_executable_saves_reconcile_a_winner_committed_before_coordination_read()
    {
        await using var database = await Database.CreateFileAsync();
        await using var winner = database.Open("tenant-a");
        var candidate = Executable("coordination-read-race-artifact");
        var interleaving = new BeforeExecutableCoordinationRead(
            () => winner.Executable.SaveAsync(candidate).AsTask());
        await using var contender = database.Open("tenant-a", interleaving);

        await contender.Executable.SaveAsync(candidate);

        Assert.Equal(1, interleaving.Callbacks);
        Assert.NotNull(interleaving.TriggeredCommand);
        Assert.Contains(
            RuntimeArtifactEfModule.WorkflowExecutableCoordinationTableName,
            interleaving.TriggeredCommand!,
            StringComparison.OrdinalIgnoreCase);

        var persisted = await contender.Executable.FindAsync(candidate.Identity.ArtifactId);
        Assert.NotNull(persisted);
        Assert.Equal(candidate.Identity.ArtifactId, persisted!.Identity.ArtifactId);
        Assert.Equal(candidate.Identity.ArtifactHash, persisted.Identity.ArtifactHash);
        Assert.NotEmpty(persisted.Nodes);
        Assert.Empty(contender.Context.ChangeTracker.Entries());

        await using var verification = database.Open("tenant-a");
        var artifactRow = await verification.Context.WorkflowExecutables
            .AsNoTracking()
            .SingleAsync();
        var coordinationRow = await verification.Context.WorkflowExecutableCoordinations
            .AsNoTracking()
            .SingleAsync();
        Assert.Equal(artifactRow.IncarnationId, coordinationRow.IncarnationId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Executable_pair_read_refreshes_tracked_entities_after_recreation_between_reads(bool acquireLease)
    {
        await using var database = await Database.CreateFileAsync();
        await using var current = database.Open("tenant-a");
        var candidate = Executable("recreated-between-pair-reads");
        await current.Executable.SaveAsync(candidate);
        var originalIncarnation = await current.Context.WorkflowExecutables
            .AsNoTracking().Select(row => row.IncarnationId).SingleAsync();
        var interleaving = new BeforeExecutableCoordinationRead(async () =>
        {
            Assert.True(await current.Executable.DeleteAsync(candidate.Identity.ArtifactId));
            await current.Executable.SaveAsync(candidate);
        });
        await using var contender = database.Open("tenant-a", interleaving);

        if (acquireLease)
        {
            var now = DateTimeOffset.UtcNow;
            Assert.NotNull(await contender.Executable.TryAcquireRootWriteLeaseAsync(
                candidate.Identity.ArtifactId, "recreated-lease", now.AddMinutes(1), now));
        }
        else
            await contender.Executable.SaveAsync(candidate);

        Assert.Equal(1, interleaving.Callbacks);
        await using var verification = database.Open("tenant-a");
        var artifactRow = await verification.Context.WorkflowExecutables.AsNoTracking().SingleAsync();
        var coordinationRow = await verification.Context.WorkflowExecutableCoordinations.AsNoTracking().SingleAsync();
        Assert.NotEqual(originalIncarnation, artifactRow.IncarnationId);
        Assert.Equal(artifactRow.IncarnationId, coordinationRow.IncarnationId);
        Assert.NotNull(await verification.Executable.FindAsync(candidate.Identity.ArtifactId));
        if (acquireLease)
            Assert.All(contender.Context.ChangeTracker.Entries(), entry => Assert.Equal(EntityState.Unchanged, entry.State));
        else
            Assert.Empty(contender.Context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Executable_save_reconciles_a_complete_winner_after_a_transient_race_the_provider_execution_strategy_wrapped()
    {
        await using var database = await Database.CreateFileAsync();
        await using var winner = database.Open("tenant-a");
        var candidate = Executable("wrapped-concurrent-artifact");
        var interleaving = new RecreateAfterExecutableReadsInterceptor(() => winner.Executable.SaveAsync(candidate).AsTask());
        var saves = FailingSaveInterceptor.WrappedDeadlock();
        await using var loser = database.Open("tenant-a", interleaving, saves);

        await loser.Executable.SaveAsync(candidate);

        Assert.Equal(1, saves.Attempts);
        Assert.NotNull(await loser.Executable.FindAsync(candidate.Identity.ArtifactId));
        Assert.Empty(loser.Context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Executable_save_does_not_reconcile_a_wrapped_provider_failure_that_is_not_a_write_race()
    {
        await using var database = await Database.CreateFileAsync();
        await using var winner = database.Open("tenant-a");
        var candidate = Executable("wrapped-failure-artifact");
        var interleaving = new RecreateAfterExecutableReadsInterceptor(() => winner.Executable.SaveAsync(candidate).AsTask());
        var saves = FailingSaveInterceptor.WrappedProviderFailure();
        await using var loser = database.Open("tenant-a", interleaving, saves);

        var failure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => loser.Executable.SaveAsync(candidate).AsTask());

        Assert.Equal("saving", failure.Operation);
        Assert.Equal(1, saves.Attempts);
    }

    [Fact]
    public async Task Executable_save_rejects_a_complete_winner_with_different_content()
    {
        await using var database = await Database.CreateAsync();
        await using var winner = database.Open("tenant-a");
        var winning = Executable("different-content", "winner-hash");
        await winner.Executable.SaveAsync(winning);
        await using var contender = database.Open("tenant-a");

        await Assert.ThrowsAsync<InvalidOperationException>(() => contender.Executable.SaveAsync(Executable("different-content", "contender-hash")).AsTask());
    }

    [Fact]
    public async Task Provider_write_failures_are_normalized_at_runtime_artifact_boundaries()
    {
        await using var database = await Database.CreateAsync();

        await using var executable = database.Open("tenant-a", new ThrowingSaveInterceptor());
        var executableFailure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => executable.Executable.SaveAsync(Executable("provider-failure")).AsTask());
        Assert.Equal("saving", executableFailure.Operation);
        Assert.Equal("provider-failure", executableFailure.Identity);

        await using var template = database.Open("tenant-b", new ThrowingSaveInterceptor());
        var templateFailure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => template.Template.SaveAsync(Template("provider-failure", "provider-hash")).AsTask());
        Assert.Equal("saving", templateFailure.Operation);
        Assert.Equal("provider-failure", templateFailure.Identity);

        await using var reference = database.Open("tenant-c", new ThrowingSaveInterceptor());
        var referenceFailure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => reference.Store.SaveAsync(Reference("provider-failure", "provider-artifact")).AsTask());
        Assert.Equal("saving", referenceFailure.Operation);
        Assert.Equal("provider-failure", referenceFailure.Identity);
    }

    [Fact]
    public async Task Provider_invalid_operation_failures_are_normalized_on_delete_and_source_write_boundaries()
    {
        await using var database = await Database.CreateAsync();
        await using (var seed = database.Open("tenant-a"))
        {
            await seed.Executable.SaveAsync(Executable("delete-provider-failure"));
            await seed.Template.SaveAsync(Template("delete-provider-failure", "delete-provider-hash"));
        }

        await using var failing = database.Open("tenant-a", new ThrowingInvalidOperationSaveInterceptor());
        var executableFailure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
            failing.Executable.DeleteAsync("delete-provider-failure").AsTask());
        Assert.Equal("deleting", executableFailure.Operation);
        Assert.Equal("delete-provider-failure", executableFailure.Identity);

        var templateFailure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
            failing.Template.DeleteAsync("delete-provider-failure").AsTask());
        Assert.Equal("deleting", templateFailure.Operation);
        Assert.Equal("delete-provider-failure", templateFailure.Identity);

        var sourceFailure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
            failing.Store.SaveAsync(Reference("source-provider-failure", "artifact-provider-failure")).AsTask());
        Assert.Equal("saving", sourceFailure.Operation);
        Assert.Equal("source-provider-failure", sourceFailure.Identity);
    }

    [Fact]
    public async Task Template_save_retries_a_transient_conflict_the_provider_execution_strategy_wrapped()
    {
        await using var database = await Database.CreateAsync();
        var saves = FailingSaveInterceptor.WrappedDeadlock(failures: 1);
        await using var fixture = database.Open("tenant-a", saves);

        await fixture.Template.SaveAsync(Template("wrapped-transient", "wrapped-transient-hash"));

        Assert.Equal(2, saves.Attempts);
        Assert.NotNull(await fixture.Template.FindAsync("wrapped-transient"));
    }

    [Fact]
    public async Task Template_delete_exhausts_its_budget_on_wrapped_transient_conflicts_as_a_persistence_failure()
    {
        await using var database = await Database.CreateAsync();
        await using (var seed = database.Open("tenant-a"))
            await seed.Template.SaveAsync(Template("wrapped-contention", "wrapped-contention-hash"));
        var saves = FailingSaveInterceptor.WrappedDeadlock();
        await using var failing = database.Open("tenant-a", saves);

        var failure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
            failing.Template.DeleteAsync("wrapped-contention").AsTask());

        Assert.Equal("deleting", failure.Operation);
        Assert.Equal(EfWriteRetry.DefaultMaxAttempts, saves.Attempts);
        await using var verification = database.Open("tenant-a");
        Assert.NotNull(await verification.Template.FindAsync("wrapped-contention"));
    }

    [Fact]
    public async Task Template_save_fails_a_wrapped_provider_failure_that_is_not_a_transient_conflict_without_a_retry()
    {
        await using var database = await Database.CreateAsync();
        var saves = FailingSaveInterceptor.WrappedProviderFailure();
        await using var fixture = database.Open("tenant-a", saves);

        var failure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
            fixture.Template.SaveAsync(Template("wrapped-provider-failure", "wrapped-provider-failure-hash")).AsTask());

        Assert.Equal("saving", failure.Operation);
        Assert.Equal(1, saves.Attempts);
    }

    [Fact]
    public async Task Activity_publication_commit_retries_a_transient_race_the_provider_execution_strategy_wrapped()
    {
        await using var database = await Database.CreateAsync();
        var saves = FailingSaveInterceptor.WrappedDeadlock(failures: 1);
        await using var fixture = database.Open("tenant-a", saves);
        var commit = new EfActivityPublicationRuntimeCommit(fixture.Template, fixture.Store);

        Assert.True(await commit.CommitAsync(Template("wrapped-publication", "wrapped-publication-hash"), Reference("wrapped-publication-reference", "wrapped-publication")));

        Assert.Equal(2, saves.Attempts);
        Assert.NotNull(await fixture.Template.FindAsync("wrapped-publication"));
        Assert.NotNull(await fixture.Store.FindAsync("wrapped-publication-reference"));
    }

    [Fact]
    public async Task Activity_publication_commit_fails_a_wrapped_provider_failure_that_is_not_a_write_race_without_a_retry()
    {
        await using var database = await Database.CreateAsync();
        var saves = FailingSaveInterceptor.WrappedProviderFailure();
        await using var fixture = database.Open("tenant-a", saves);
        var commit = new EfActivityPublicationRuntimeCommit(fixture.Template, fixture.Store);

        var failure = await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() =>
            commit.CommitAsync(Template("wrapped-publication-failure", "wrapped-publication-failure-hash"), Reference("wrapped-publication-failure-reference", "wrapped-publication-failure")).AsTask());

        Assert.Equal("publishing", failure.Operation);
        Assert.Equal(1, saves.Attempts);
        Assert.Null(await fixture.Template.FindAsync("wrapped-publication-failure"));
    }

    [Fact]
    public async Task Provider_read_failures_are_normalized_for_every_artifact_reader()
    {
        await using var database = await Database.CreateAsync();
        await using (var seed = database.Open("tenant-a"))
        {
            await seed.Executable.SaveAsync(Executable("read-failure"));
            await seed.Template.SaveAsync(Template("read-failure", "read-failure-hash"));
            await seed.Store.SaveAsync(Reference("read-failure", "read-failure-artifact"));
        }

        await using var failing = database.Open("tenant-a", new ThrowingReadInterceptor());
        await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => failing.Executable.FindAsync("read-failure").AsTask());
        await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => failing.Executable.ListPageAsync(new RuntimeStorePageRequest(1)).AsTask());
        await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => failing.Template.FindAsync("read-failure").AsTask());
        await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => failing.Template.FindByHashAsync("read-failure-hash").AsTask());
        await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => failing.Template.ListPageAsync(new RuntimeStorePageRequest(1)).AsTask());
        await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => failing.Store.FindAsync("read-failure").AsTask());
        await Assert.ThrowsAsync<RuntimeArtifactEntityFrameworkPersistenceException>(() => failing.Store.ListPageAsync(new WorkflowExecutableSourceReferencePageQuery(limit: 1)).AsTask());
    }

    [Fact]
    public async Task Root_write_lease_reacquisition_returns_the_latest_fencing_token_after_aba()
    {
        await using var database = await Database.CreateAsync();
        await using var first = database.Open("tenant-a");
        await first.Executable.SaveAsync(Executable("lease-aba"));
        var now = DateTimeOffset.UtcNow;
        var original = await first.Executable.TryAcquireRootWriteLeaseAsync("lease-aba", "lease", now.AddHours(1), now);
        Assert.NotNull(original);

        await using var second = database.Open("tenant-a");
        await second.Executable.ReleaseRootWriteLeaseAsync(original!);
        var replacement = await second.Executable.TryAcquireRootWriteLeaseAsync("lease-aba", "lease", now.AddHours(2), now);
        Assert.NotNull(replacement);
        Assert.NotEqual(original.ConcurrencyToken, replacement!.ConcurrencyToken);

        var reacquired = await first.Executable.TryAcquireRootWriteLeaseAsync("lease-aba", "lease", now.AddHours(3), now);

        Assert.Equal(replacement.ConcurrencyToken, reacquired!.ConcurrencyToken);
    }

    [Fact]
    public async Task Deletion_guard_reacquisition_returns_the_latest_fencing_token_after_aba()
    {
        await using var database = await Database.CreateAsync();
        await using var first = database.Open("tenant-a");
        await first.Executable.SaveAsync(Executable("guard-aba"));
        var now = DateTimeOffset.UtcNow;
        var original = await first.Executable.TryBeginDeletionAsync("guard-aba", "delete", now.AddHours(1), now);
        Assert.NotNull(original);

        await using var second = database.Open("tenant-a");
        Assert.True(await second.Executable.CancelDeletionAsync(original!));
        var replacement = await second.Executable.TryBeginDeletionAsync("guard-aba", "delete", now.AddHours(2), now);
        Assert.NotNull(replacement);
        Assert.NotEqual(original.ConcurrencyToken, replacement!.ConcurrencyToken);

        var reacquired = await first.Executable.TryBeginDeletionAsync("guard-aba", "delete", now.AddHours(3), now);

        Assert.Equal(replacement.ConcurrencyToken, reacquired!.ConcurrencyToken);
    }

    [Fact]
    public async Task Release_root_write_lease_reloads_after_contention_and_preserves_newer_leases()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("release-contention"));
        var now = DateTimeOffset.UtcNow;
        var original = await seed.Executable.TryAcquireRootWriteLeaseAsync("release-contention", "original", now.AddMinutes(5), now);
        Assert.NotNull(original);

        await using var current = database.Open("tenant-a");
        WorkflowExecutableRootWriteLease? newer = null;
        // Release is one statement on its own lease row, so the newer lease commits just before that statement.
        var interleaving = new RecreateBeforeFirstCommandInterceptor(async () =>
        {
            newer = await current.Executable.TryAcquireRootWriteLeaseAsync("release-contention", "newer", now.AddMinutes(5), now);
            Assert.NotNull(newer);
        });
        await using var releasing = database.Open("tenant-a", interleaving);

        await releasing.Executable.ReleaseRootWriteLeaseAsync(original!);

        Assert.NotNull(newer);
        Assert.False(await current.Executable.RenewRootWriteLeaseAsync(original!, now.AddMinutes(6), now));
        Assert.True(await current.Executable.RenewRootWriteLeaseAsync(newer!, now.AddMinutes(6), now));
    }

    [Fact]
    public async Task Renew_root_write_lease_retries_after_unrelated_coordination_contention()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("renew-contention"));
        var now = DateTimeOffset.UtcNow;
        var lease = await seed.Executable.TryAcquireRootWriteLeaseAsync("renew-contention", "lease", now.AddMinutes(5), now);
        Assert.NotNull(lease);

        await using var current = database.Open("tenant-a");
        var interleaving = new RecreateBeforeSaveInterceptor(async () =>
        {
            var row = await current.Context.WorkflowExecutableCoordinations.SingleAsync();
            row.Revision++;
            await current.Context.SaveChangesAsync();
            current.Context.ChangeTracker.Clear();
        });
        await using var renewing = database.Open("tenant-a", interleaving);

        Assert.True(await renewing.Executable.RenewRootWriteLeaseAsync(lease!, now.AddMinutes(10), now));
        Assert.NotNull(await current.Executable.FindAsync("renew-contention"));
    }

    // #2538: concurrent executions of one published workflow each take their own root-write lease on the same
    // artifact. Another holder's lease write must never make this holder's lease operation fail, however many
    // of them interleave. Each test commits a competing holder's own lease before every save attempt of the
    // subject, which reproduces sustained same-artifact contention deterministically.
    [Fact]
    public async Task Root_write_lease_acquire_is_not_failed_by_other_holders_of_the_same_artifact()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("same-artifact-acquire"));
        var now = DateTimeOffset.UtcNow;

        await using var competitor = database.Open("tenant-a");
        var contention = new CompetingHolderInterceptor(async attempt =>
            Assert.NotNull(await competitor.Executable.TryAcquireRootWriteLeaseAsync(
                "same-artifact-acquire", $"competitor-{attempt}", now.AddMinutes(5), now)));
        await using var subject = database.Open("tenant-a", contention);

        var lease = await subject.Executable.TryAcquireRootWriteLeaseAsync("same-artifact-acquire", "subject", now.AddMinutes(5), now);

        Assert.NotNull(lease);
        contention.AssertContendedWithoutExhaustingCompetition();
        Assert.True(await competitor.Executable.RenewRootWriteLeaseAsync(lease!, now.AddMinutes(6), now));
    }

    [Fact]
    public async Task Root_write_lease_renew_is_not_failed_by_other_holders_of_the_same_artifact()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("same-artifact-renew"));
        var now = DateTimeOffset.UtcNow;
        var lease = await seed.Executable.TryAcquireRootWriteLeaseAsync("same-artifact-renew", "subject", now.AddMinutes(5), now);
        Assert.NotNull(lease);

        await using var competitor = database.Open("tenant-a");
        var contention = new CompetingHolderInterceptor(async attempt =>
            Assert.NotNull(await competitor.Executable.TryAcquireRootWriteLeaseAsync(
                "same-artifact-renew", $"competitor-{attempt}", now.AddMinutes(5), now)));
        await using var subject = database.Open("tenant-a", contention);

        Assert.True(await subject.Executable.RenewRootWriteLeaseAsync(lease!, now.AddMinutes(10), now));
        contention.AssertContendedWithoutExhaustingCompetition();
    }

    [Fact]
    public async Task Root_write_lease_release_is_not_failed_by_other_holders_of_the_same_artifact()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("same-artifact-release"));
        var now = DateTimeOffset.UtcNow;
        var lease = await seed.Executable.TryAcquireRootWriteLeaseAsync("same-artifact-release", "subject", now.AddMinutes(5), now);
        Assert.NotNull(lease);

        await using var competitor = database.Open("tenant-a");
        var contention = new CompetingHolderInterceptor(async attempt =>
            Assert.NotNull(await competitor.Executable.TryAcquireRootWriteLeaseAsync(
                "same-artifact-release", $"competitor-{attempt}", now.AddMinutes(5), now)));
        await using var subject = database.Open("tenant-a", contention);

        await subject.Executable.ReleaseRootWriteLeaseAsync(lease!);

        contention.AssertContendedWithoutExhaustingCompetition();
        Assert.False(await competitor.Executable.RenewRootWriteLeaseAsync(lease!, now.AddMinutes(6), now));
    }

    [Fact]
    public async Task Root_write_lease_operations_do_not_save_or_discard_changes_staged_on_the_callers_context()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("staged-lease"));
        await fixture.Executable.SaveAsync(Executable("staged-other"));
        var encodedOther = EfRelationalIdentity.Encode("staged-other");
        var staged = await fixture.Context.WorkflowExecutables.SingleAsync(x => x.ArtifactId == encodedOther);
        var persisted = staged.ContentJson;
        staged.ContentJson = "staged-by-the-caller";
        var now = DateTimeOffset.UtcNow;

        var lease = await fixture.Executable.TryAcquireRootWriteLeaseAsync("staged-lease", "lease", now.AddMinutes(5), now);
        Assert.NotNull(lease);
        Assert.True(await fixture.Executable.RenewRootWriteLeaseAsync(lease!, now.AddMinutes(6), now));
        await fixture.Executable.ReleaseRootWriteLeaseAsync(lease!);

        var entry = Assert.Single(fixture.Context.ChangeTracker.Entries<WorkflowExecutableEntity>());
        Assert.Equal(EntityState.Modified, entry.State);
        Assert.Same(staged, entry.Entity);
        Assert.Equal("staged-by-the-caller", staged.ContentJson);
        await using var observer = database.Open("tenant-a");
        Assert.Equal(persisted, await observer.Context.WorkflowExecutables.AsNoTracking()
            .Where(x => x.ArtifactId == encodedOther).Select(x => x.ContentJson).SingleAsync());
    }

    [Fact]
    public async Task Acquire_withdraws_and_returns_null_when_a_guard_commits_between_its_lease_commit_and_check()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("race-acquire"));
        var now = DateTimeOffset.UtcNow;

        // The guard begins after the acquirer read the pair and before its lease commits, so the guard's own check finds
        // no lease and the guard stands. Only the acquirer's check after its commit can see it.
        await using var collector = database.Open("tenant-a");
        WorkflowExecutableDeletionGuard? guard = null;
        var interleaving = new RecreateBeforeSaveInterceptor(async () =>
            guard = await collector.Executable.TryBeginDeletionAsync("race-acquire", "delete", now.AddMinutes(5), now));
        await using var acquirer = database.Open("tenant-a", interleaving);

        var lease = await acquirer.Executable.TryAcquireRootWriteLeaseAsync("race-acquire", "lease", now.AddMinutes(5), now);

        Assert.Null(lease);
        Assert.NotNull(guard);
        Assert.Empty(await collector.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().ToListAsync());
        Assert.True(await collector.Executable.DeleteAsync(guard!, now));
    }

    [Fact]
    public async Task Begin_deletion_cancels_and_returns_null_when_a_lease_commits_between_its_guard_commit_and_count()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("race-guard"));
        var now = DateTimeOffset.UtcNow;
        var incarnation = await seed.Context.WorkflowExecutables.AsNoTracking().Select(x => x.IncarnationId).SingleAsync();

        // A lease whose acquirer read the pair before the guard committed lands just after the guard's commit; only the
        // guard's count after its commit can see it.
        await using var holder = database.Open("tenant-a");
        var interleaving = new AfterFirstSaveInterceptor(async () =>
        {
            holder.Context.WorkflowExecutableRootWriteLeases.Add(LeaseRow("tenant-a", "race-guard", "late", "late-token", now.AddMinutes(5), incarnation));
            await holder.Context.SaveChangesAsync();
        });
        await using var collector = database.Open("tenant-a", interleaving);

        Assert.Null(await collector.Executable.TryBeginDeletionAsync("race-guard", "delete", now.AddMinutes(5), now));

        // The refused guard was cancelled, not left live: once the late lease is gone another operation can begin.
        await holder.Executable.ReleaseRootWriteLeaseAsync(new WorkflowExecutableRootWriteLease("race-guard", "late", "late-token"));
        Assert.NotNull(await holder.Executable.TryBeginDeletionAsync("race-guard", "other", now.AddMinutes(5), now));
    }

    [Fact]
    public async Task Guarded_delete_refuses_while_a_lease_committed_after_the_guard_is_live()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("race-delete"));
        var now = DateTimeOffset.UtcNow;
        var guard = await fixture.Executable.TryBeginDeletionAsync("race-delete", "delete", now.AddMinutes(5), now);
        Assert.NotNull(guard);
        var incarnation = await fixture.Context.WorkflowExecutables.AsNoTracking().Select(x => x.IncarnationId).SingleAsync();

        // An acquirer between its lease commit and its check: its row is live although the guard is too.
        await using var holder = database.Open("tenant-a");
        holder.Context.WorkflowExecutableRootWriteLeases.Add(LeaseRow("tenant-a", "race-delete", "between", "between-token", now.AddMinutes(5), incarnation));
        await holder.Context.SaveChangesAsync();

        Assert.False(await fixture.Executable.DeleteAsync(guard!, now));
        Assert.NotNull(await fixture.Executable.FindAsync("race-delete"));

        // The acquirer's check sees the guard and withdraws; the guarded delete then goes ahead and takes every lease row.
        await holder.Executable.ReleaseRootWriteLeaseAsync(new WorkflowExecutableRootWriteLease("race-delete", "between", "between-token"));
        Assert.True(await fixture.Executable.DeleteAsync(guard!, now));
        Assert.Null(await fixture.Executable.FindAsync("race-delete"));
        Assert.Empty(await fixture.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Acquire_returns_null_and_withdraws_when_the_artifact_is_deleted_before_its_lease_commits()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("race-recreate"));
        var now = DateTimeOffset.UtcNow;

        await using var collector = database.Open("tenant-a");
        var interleaving = new RecreateBeforeSaveInterceptor(async () =>
        {
            var guard = await collector.Executable.TryBeginDeletionAsync("race-recreate", "delete", now.AddMinutes(5), now);
            Assert.True(await collector.Executable.DeleteAsync(guard!, now));
            await collector.Executable.SaveAsync(Executable("race-recreate"));
        });
        await using var acquirer = database.Open("tenant-a", interleaving);

        Assert.Null(await acquirer.Executable.TryAcquireRootWriteLeaseAsync("race-recreate", "lease", now.AddMinutes(5), now));
        Assert.Empty(await collector.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().ToListAsync());
        Assert.NotNull(await collector.Executable.TryBeginDeletionAsync("race-recreate", "next", now.AddMinutes(5), now));
    }

    [Fact]
    public async Task Acquire_clears_an_expired_guard_by_revision_so_a_delete_still_holding_it_cannot_commit()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("expired-guard"));
        var now = DateTimeOffset.UtcNow;
        var guard = await fixture.Executable.TryBeginDeletionAsync("expired-guard", "delete", now.AddMinutes(1), now);
        Assert.NotNull(guard);
        var encoded = EfRelationalIdentity.Encode("expired-guard");
        var revision = await fixture.Context.WorkflowExecutableCoordinations.AsNoTracking()
            .Where(x => x.ArtifactId == encoded).Select(x => x.Revision).SingleAsync();

        await using var acquirer = database.Open("tenant-a");
        var lease = await acquirer.Executable.TryAcquireRootWriteLeaseAsync("expired-guard", "late", now.AddMinutes(3), now.AddMinutes(2));

        Assert.NotNull(lease);
        var coordination = await fixture.Context.WorkflowExecutableCoordinations.AsNoTracking().SingleAsync(x => x.ArtifactId == encoded);
        Assert.Equal(revision + 1, coordination.Revision);
        Assert.Null(JsonNode.Parse(coordination.ContentJson)!["guard"]);
        // A delete whose clock still counts the guard live is refused: the guard is gone from the row it would delete.
        Assert.False(await fixture.Executable.DeleteAsync(guard!, now.AddSeconds(30)));
        Assert.NotNull(await fixture.Executable.FindAsync("expired-guard"));
    }

    [Fact]
    public async Task Legacy_shared_row_leases_block_deletion_until_they_expire()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("legacy"));
        var now = DateTimeOffset.UtcNow;
        var legacyExpiry = now.AddMinutes(5);
        var afterLegacy = now.AddMinutes(6);
        await SeedLegacyLeaseAsync(fixture, "legacy", legacyExpiry, guard: null);

        Assert.Null(await fixture.Executable.TryBeginDeletionAsync("legacy", "delete", now.AddMinutes(30), now));

        var guard = await fixture.Executable.TryBeginDeletionAsync("legacy", "delete", now.AddMinutes(30), afterLegacy);
        Assert.NotNull(guard);

        // A guard and a live legacy lease can only coexist in data written by an earlier build; the guarded delete still
        // refuses until the legacy lease expires.
        await SeedLegacyLeaseAsync(fixture, "legacy", legacyExpiry, guard: (guard!.OperationId, guard.ConcurrencyToken, now.AddMinutes(30)));
        Assert.False(await fixture.Executable.DeleteAsync(guard, now));
        Assert.True(await fixture.Executable.DeleteAsync(guard, afterLegacy));
        Assert.Null(await fixture.Executable.FindAsync("legacy"));
    }

    [Fact]
    public async Task Leases_from_a_deleted_incarnation_are_not_honoured_after_recreate()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("fenced"));
        var now = DateTimeOffset.UtcNow;
        var lease = await fixture.Executable.TryAcquireRootWriteLeaseAsync("fenced", "lease", now.AddMinutes(5), now);
        Assert.NotNull(lease);
        var deletedIncarnation = await fixture.Context.WorkflowExecutables.AsNoTracking().Select(x => x.IncarnationId).SingleAsync();

        Assert.True(await fixture.Executable.DeleteAsync("fenced"));
        Assert.Empty(await fixture.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().ToListAsync());
        await fixture.Executable.SaveAsync(Executable("fenced"));

        // A row the deleted incarnation left behind (an acquirer that crashed before withdrawing) is not honoured.
        fixture.Context.WorkflowExecutableRootWriteLeases.Add(LeaseRow("tenant-a", "fenced", "orphan", "orphan-token", now.AddMinutes(5), deletedIncarnation));
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        Assert.False(await fixture.Executable.RenewRootWriteLeaseAsync(lease!, now.AddMinutes(6), now));
        var guard = await fixture.Executable.TryBeginDeletionAsync("fenced", "delete", now.AddMinutes(5), now);
        Assert.NotNull(guard);
        Assert.Empty(await fixture.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().ToListAsync());
        Assert.True(await fixture.Executable.DeleteAsync(guard!, now));
    }

    private static WorkflowExecutableRootWriteLeaseEntity LeaseRow(
        string scope,
        string artifactId,
        string leaseId,
        string token,
        DateTimeOffset expiresAt,
        string incarnationId) => new()
        {
            Id = EfRelationalIdentity.Hash($"{scope.Length}:{scope}{artifactId.Length}:{artifactId}{leaseId.Length}:{leaseId}"),
            ScopeKey = EfRelationalIdentity.Encode(scope),
            ScopeKeyHash = EfRelationalIdentity.Hash(scope),
            ArtifactId = EfRelationalIdentity.Encode(artifactId),
            ArtifactIdHash = EfRelationalIdentity.Hash(artifactId),
            LeaseId = EfRelationalIdentity.Encode(leaseId),
            Token = token,
            ExpiresAtUtcTicks = expiresAt.UtcTicks,
            IncarnationId = incarnationId,
            Revision = 1,
            SchemaVersion = RuntimeArtifactEfModule.SchemaVersion
        };

    private static async Task SeedLegacyLeaseAsync(
        Fixture fixture,
        string artifactId,
        DateTimeOffset expiresAt,
        (string OperationId, string Token, DateTimeOffset ExpiresAt)? guard)
    {
        var encoded = EfRelationalIdentity.Encode(artifactId);
        var row = await fixture.Context.WorkflowExecutableCoordinations.SingleAsync(x => x.ArtifactId == encoded);
        // The coordination payload stores every string in its encoded projection, dictionary keys included.
        var legacyId = EfRelationalIdentity.Encode("legacy");
        var content = new JsonObject
        {
            ["leases"] = new JsonObject
            {
                [legacyId] = new JsonObject { ["id"] = legacyId, ["token"] = EfRelationalIdentity.Encode("legacy-token"), ["expiresAt"] = expiresAt }
            },
            ["guard"] = guard is { } value
                ? new JsonObject
                {
                    ["operationId"] = EfRelationalIdentity.Encode(value.OperationId),
                    ["token"] = EfRelationalIdentity.Encode(value.Token),
                    ["expiresAt"] = value.ExpiresAt
                }
                : null
        };
        row.ContentJson = content.ToJsonString();
        row.Revision++;
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Cancel_deletion_guard_retries_after_unrelated_coordination_contention()
    {
        await using var database = await Database.CreateAsync();
        await using var seed = database.Open("tenant-a");
        await seed.Executable.SaveAsync(Executable("cancel-contention"));
        var now = DateTimeOffset.UtcNow;
        var guard = await seed.Executable.TryBeginDeletionAsync("cancel-contention", "delete", now.AddMinutes(5), now);
        Assert.NotNull(guard);

        await using var current = database.Open("tenant-a");
        var interleaving = new RecreateBeforeSaveInterceptor(async () =>
        {
            var row = await current.Context.WorkflowExecutableCoordinations.SingleAsync();
            row.Revision++;
            await current.Context.SaveChangesAsync();
            current.Context.ChangeTracker.Clear();
        });
        await using var cancelling = database.Open("tenant-a", interleaving);

        Assert.True(await cancelling.Executable.CancelDeletionAsync(guard!));
        Assert.NotNull(await current.Executable.FindAsync("cancel-contention"));
        Assert.NotNull(await current.Executable.TryAcquireRootWriteLeaseAsync("cancel-contention", "new-lease", now.AddMinutes(5), now));
    }

    [Fact]
    public async Task Executable_artifact_hash_projection_rejects_valid_json_tampering()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("artifact-hash-corrupt"));
        var row = await fixture.Context.WorkflowExecutables.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("artifact-hash-corrupt"));
        var payload = JsonNode.Parse(row.ContentJson)!.AsObject();
        payload["identity"]!.AsObject()["artifactHash"] = "tampered-artifact-hash";
        row.ContentJson = payload.ToJsonString();
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable.FindAsync("artifact-hash-corrupt").AsTask());
    }

    [Fact]
    public async Task A_skewed_executable_row_that_also_fails_an_integrity_invariant_reports_skew()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("artifact-skew"));

        // The artifact hash this build insists on is a property of the shape this build writes, and a
        // module whose schema version moved need not still write it. The row is skewed, not damaged
        // (#1950).
        await fixture.Context.WorkflowExecutables
            .Where(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("artifact-skew"))
            .ExecuteUpdateAsync(row => row
                .SetProperty(x => x.SchemaVersion, "2")
                .SetProperty(x => x.ArtifactHash, " "));
        fixture.Context.ChangeTracker.Clear();

        var skew = await Assert.ThrowsAsync<EfSchemaVersionSkewException>(
            () => fixture.Executable.FindAsync("artifact-skew").AsTask());
        Assert.Equal("RuntimeArtifact", skew.Family);
        Assert.Equal("2", skew.Found);
        Assert.Equal(RuntimeArtifactEfModule.Chain.CurrentVersion, skew.Expected);
    }

    [Fact]
    public async Task Executable_overlong_persisted_artifact_hash_fails_closed_on_find_list_and_idempotent_save()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("artifact-hash-overlong"));

        var row = await fixture.Context.WorkflowExecutables.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("artifact-hash-overlong"));
        var oversizedHash = new string('h', RuntimeArtifactEfModule.HashMaximumLength + 1);
        var payload = JsonNode.Parse(row.ContentJson)!.AsObject();
        payload["identity"]!.AsObject()["artifactHash"] = oversizedHash;
        row.ArtifactHash = oversizedHash;
        row.ContentJson = payload.ToJsonString();
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable.FindAsync("artifact-hash-overlong").AsTask());
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable.ListPageAsync(new RuntimeStorePageRequest(10)).AsTask());
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable.SaveAsync(Executable("artifact-hash-overlong")).AsTask());
        Assert.Empty(fixture.Context.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Ordinary_and_guarded_deletes_remove_the_pair_and_reject_stale_guards()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await using var other = database.Open("tenant-a");
        var now = DateTimeOffset.UtcNow;

        await fixture.Executable.SaveAsync(Executable("ordinary"));
        Assert.True(await fixture.Executable.DeleteAsync("ordinary"));
        Assert.Null(await fixture.Executable.FindAsync("ordinary"));

        await fixture.Executable.SaveAsync(Executable("guarded"));
        var guard = await fixture.Executable.TryBeginDeletionAsync("guarded", "operation", now.AddMinutes(5), now);
        Assert.NotNull(guard);

        var row = await other.Context.WorkflowExecutableCoordinations.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("guarded"));
        row.ContentJson = "{\"leases\":{},\"guard\":null}";
        row.Revision++;
        await other.Context.SaveChangesAsync();
        Assert.False(await fixture.Executable.DeleteAsync(guard!, now));
        Assert.NotNull(await fixture.Executable.FindAsync("guarded"));
    }

    [Fact]
    public async Task Leases_and_guards_are_mutually_exclusive_and_expired_state_recovers()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("coordination"));
        var now = DateTimeOffset.UtcNow;

        var lease = await fixture.Executable.TryAcquireRootWriteLeaseAsync("coordination", "lease", now.AddMinutes(1), now);
        Assert.NotNull(lease);
        Assert.Null(await fixture.Executable.TryBeginDeletionAsync("coordination", "operation", now.AddMinutes(5), now));
        await fixture.Executable.ReleaseRootWriteLeaseAsync(lease!);

        var guard = await fixture.Executable.TryBeginDeletionAsync("coordination", "operation", now.AddMinutes(1), now);
        Assert.NotNull(guard);
        Assert.Null(await fixture.Executable.TryAcquireRootWriteLeaseAsync("coordination", "other", now.AddMinutes(5), now));

        var recovered = await fixture.Executable.TryAcquireRootWriteLeaseAsync("coordination", "other", now.AddMinutes(5), now.AddMinutes(2));
        Assert.NotNull(recovered);
        Assert.False(await fixture.Executable.RenewRootWriteLeaseAsync(lease!, now.AddMinutes(6), now.AddMinutes(2)));
    }

    [Fact]
    public async Task Optimistic_coordination_conflict_clears_tracker_and_reloads_before_retry()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await using var other = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("conflict"));
        var now = DateTimeOffset.UtcNow;
        var first = await fixture.Executable.TryAcquireRootWriteLeaseAsync("conflict", "first", now.AddMinutes(5), now);
        Assert.NotNull(first);

        var row = await other.Context.WorkflowExecutableCoordinations.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("conflict"));
        row.ContentJson = "{\"leases\":{},\"guard\":null}";
        row.Revision++;
        await other.Context.SaveChangesAsync();

        var second = await fixture.Executable.TryAcquireRootWriteLeaseAsync("conflict", "second", now.AddMinutes(5), now);
        Assert.NotNull(second);
    }

    [Fact]
    public async Task Coordination_operations_reject_orphan_and_corrupt_executable_pairs()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        var now = DateTimeOffset.UtcNow;
        await fixture.Executable.SaveAsync(Executable("orphan"));
        var executable = await fixture.Context.WorkflowExecutables.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("orphan"));
        fixture.Context.WorkflowExecutables.Remove(executable);
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable
            .TryAcquireRootWriteLeaseAsync("orphan", "lease", now.AddMinutes(5), now).AsTask());
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable
            .TryBeginDeletionAsync("orphan", "operation", now.AddMinutes(5), now).AsTask());
        // Renewal and release touch only the holder's own lease row and never read the pair, so an
        // orphan pair cannot be treated as leased: there is no lease to renew, and nothing to release.
        Assert.False(await fixture.Executable.RenewRootWriteLeaseAsync(new("orphan", "lease", "token"), now.AddMinutes(5), now));
        await fixture.Executable.ReleaseRootWriteLeaseAsync(new("orphan", "lease", "token"));
        Assert.Empty(await fixture.Context.WorkflowExecutableRootWriteLeases.AsNoTracking().ToListAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable
            .CancelDeletionAsync(new("orphan", "operation", "token")).AsTask());

        await fixture.Executable.SaveAsync(Executable("corrupt-executable"));
        var corrupt = await fixture.Context.WorkflowExecutables.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("corrupt-executable"));
        corrupt.ContentJson = "{";
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable
            .TryAcquireRootWriteLeaseAsync("corrupt-executable", "lease", now.AddMinutes(5), now).AsTask());
    }

    [Fact]
    public async Task Corrupt_coordination_payloads_fail_closed_as_invalid_data()
    {
        static string E(string value) => Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode(value);
        var keyMismatch = $$$"""{"leases":{"{{{E("key")}}}":{"id":"{{{E("other")}}}","token":"{{{E("token")}}}","expiresAt":"2030-01-01T00:00:00+00:00"}},"guard":null}""";
        var emptyTokens = $$$"""{"leases":{"{{{E("one")}}}":{"id":"{{{E("one")}}}","token":"","expiresAt":"2030-01-01T00:00:00+00:00"},"{{{E("two")}}}":{"id":"{{{E("two")}}}","token":"","expiresAt":"2030-01-01T00:00:00+00:00"}},"guard":null}""";
        var defaultExpiry = $$$"""{"leases":{"{{{E("one")}}}":{"id":"{{{E("one")}}}","token":"{{{E("token")}}}","expiresAt":"0001-01-01T00:00:00+00:00"}},"guard":null}""";
        var emptyGuard = $$$"""{"leases":{},"guard":{"operationId":"","token":"{{{E("token")}}}","expiresAt":"2030-01-01T00:00:00+00:00"}}""";
        var semanticReasons = new Dictionary<string, string>
        {
            [keyMismatch] = "The persisted workflow executable coordination contains an invalid lease.",
            [emptyTokens] = "The persisted workflow executable coordination contains an invalid lease.",
            [defaultExpiry] = "The persisted workflow executable coordination contains an invalid lease.",
            [emptyGuard] = "The persisted workflow executable coordination contains an invalid deletion guard."
        };
        var payloads = new[]
        {
            "null",
            "{",
            "{\"leases\":null,\"guard\":null}",
            keyMismatch,
            emptyTokens,
            "{\"leases\":{\"one\":{\"Id\":\"one\",\"id\":\"one\",\"token\":\"token\",\"expiresAt\":\"2030-01-01T00:00:00+00:00\"}},\"guard\":null}",
            "{\"leases\":{\"one\":{\"Token\":\"token\",\"token\":\"token-duplicate\",\"expiresAt\":\"2030-01-01T00:00:00+00:00\"}},\"guard\":null}",
            "{\"leases\":{\"one\":{\"ExpiresAt\":\"2030-01-01T00:00:00+00:00\",\"expiresAt\":\"2030-01-02T00:00:00+00:00\",\"id\":\"one\",\"token\":\"token\"}},\"guard\":null}",
            defaultExpiry,
            emptyGuard,
            "{\"Leases\":{},\"leases\":{},\"guard\":null}"
        };

        foreach (var payload in payloads)
        {
            await using var database = await Database.CreateAsync();
            await using var fixture = database.Open("tenant-a");
            await fixture.Executable.SaveAsync(Executable("corrupt"));
            var row = await fixture.Context.WorkflowExecutableCoordinations.SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("corrupt"));
            row.ContentJson = payload;
            await fixture.Context.SaveChangesAsync();
            fixture.Context.ChangeTracker.Clear();

            var exception = await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Executable
                .TryBeginDeletionAsync("corrupt", "operation", DateTimeOffset.UtcNow.AddMinutes(5), DateTimeOffset.UtcNow)
                .AsTask());
            Assert.IsNotType<JsonException>(exception);
            Assert.IsNotType<NullReferenceException>(exception);
            if (semanticReasons.TryGetValue(payload, out var reason)) Assert.Equal(reason, exception.Message);
        }
    }

    [Fact]
    public async Task Lease_dictionary_keys_remain_case_sensitive()
    {
        await using var database = await Database.CreateAsync();
        await using var fixture = database.Open("tenant-a");
        await fixture.Executable.SaveAsync(Executable("case-sensitive-leases"));
        var row = await fixture.Context.WorkflowExecutableCoordinations
            .SingleAsync(x => x.ArtifactId == Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("case-sensitive-leases"));
        var encodedA = Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("A");
        var encodedAInsensitive = Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("a");
        row.ContentJson = $"{{\"leases\":{{\"{encodedA}\":{{\"id\":\"{encodedA}\",\"token\":\"{Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("token-a")}\",\"expiresAt\":\"2030-01-01T00:00:00+00:00\"}},\"{encodedAInsensitive}\":{{\"id\":\"{encodedAInsensitive}\",\"token\":\"{Elsa.Persistence.EntityFramework.EfRelationalIdentity.Encode("token-b")}\",\"expiresAt\":\"2030-01-01T00:00:00+00:00\"}}}},\"guard\":null}}";
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        Assert.Null(await fixture.Executable.TryBeginDeletionAsync(
            "case-sensitive-leases",
            "operation",
            DateTimeOffset.UtcNow.AddMinutes(5),
            DateTimeOffset.UtcNow));
    }

    // Restores the retired reference through another context after the collector read it and before its delete
    // transaction starts. SQLite's default transaction is BEGIN IMMEDIATE, which holds the write lock from then on,
    // so this is the last point at which a restore can commit on SQLite.
    private static RecreateBeforeTransactionInterceptor RestoreBeforeDelete(Fixture activation, WorkflowExecutableSourceReference retired) =>
        new(async () => Assert.True(await activation.Store.TryRestoreAsync(retired, retired with { DeletedAt = null, DeletedReason = null })));

    private static Task<string> IncarnationOfAsync(Fixture fixture) =>
        fixture.Context.WorkflowExecutableSourceReferences.AsNoTracking().Select(x => x.IncarnationId).SingleAsync();

    // The store has no unconditional hard delete; these tests need one to set up a "row recreated" interleaving.
    private static Task DeleteAllReferencesAsync(Fixture fixture) =>
        fixture.Context.WorkflowExecutableSourceReferences.ExecuteDeleteAsync();

    private static WorkflowExecutableSourceReference Reference(string id, string artifact, string definition = "definition") => new(
        id, artifact, "WorkflowDefinition", "definition", "1", definition, "definition-version", "1",
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, WorkflowExecutableReferenceScope.Published);

    private static WorkflowExecutable Executable(
        string artifactId,
        string? artifactHash = null,
        IReadOnlyDictionary<string, string>? compatibilityMetadata = null,
        ActivityContract? activityContract = null)
    {
        var node = new ExecutableNode("node", "node", "test", "1", "consumer", JsonSerializer.SerializeToElement(new { }), new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), activityContract: activityContract, outputCaptures: new Dictionary<string, RuntimeOutputCapture>());
        return new WorkflowExecutable(new WorkflowExecutableIdentity(artifactId, "definition", "version", "1", artifactHash ?? $"hash-{artifactId}"), node, new Dictionary<string, WorkflowExecutableResumeTarget>(), DateTimeOffset.UtcNow, compatibilityMetadata ?? new Dictionary<string, string>(), IncidentStrategyBuiltIns.FaultReference);
    }

    private static ActivityContract PinnedContract(SideEffectProfile profile) => new(
        "test.activity",
        "1",
        "test",
        JsonSerializer.SerializeToElement(new { }),
        [],
        new ActivityResultContract(new ValueTypeDescriptor("Elsa.Unit"), true, ActivityValuePolicy.Default, []),
        [ActivityOutcomes.Done],
        new ActivityActivationRequirement("test", "test"),
        profile);

    private static WorkflowExecutable ProfileExecutable(SideEffectProfile profile, bool omitContractFromHash = false)
    {
        var payload = JsonSerializer.SerializeToElement(new { });
        var contract = new ActivityContract(
            "test.activity",
            "1",
            "test",
            payload,
            [],
            new ActivityResultContract(new ValueTypeDescriptor("Elsa.Unit"), true, ActivityValuePolicy.Default, []),
            [ActivityOutcomes.Done],
            new ActivityActivationRequirement("test", "test"),
            profile);
        var node = new ExecutableNode(
            "profile-node",
            "profile-node",
            "test.activity",
            "1",
            "consumer",
            payload,
            new Dictionary<string, RuntimeInputBinding>(),
            new Dictionary<string, string>(),
            activityContract: contract);
        var inputContract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, []);
        var dependencies = Array.Empty<WorkflowExecutableDependency>();
        var hasher = new WorkflowExecutableHasher();
        // The pre-fix structured projection omitted ActivityContract. Hashing the same node without
        // its contract recreates that row's old identity without carrying a legacy hasher into the test.
        var hashNode = omitContractFromHash
            ? new ExecutableNode(
                node.ExecutableNodeId,
                node.AuthoredActivityId,
                node.ActivityType,
                node.ActivityTypeVersion,
                node.Descriptor,
                node.InputBindings,
                node.OutputCaptures,
                node.Metadata,
                node.ChildSlots,
                node.Structure,
                activityContract: null,
                node.IntrinsicKind,
                node.IntrinsicVariable)
            : node;
        var hash = hasher.ComputeHash(hashNode, inputContract, dependencies);
        var identity = new WorkflowExecutableIdentity(
            hasher.CreateArtifactId("artifact-", hash),
            "definition-profile",
            "version-profile",
            "1",
            hash);
        return new WorkflowExecutable(
            identity,
            node,
            new Dictionary<string, WorkflowExecutableResumeTarget>(),
            DateTimeOffset.UnixEpoch,
            new Dictionary<string, string>(),
            inputContract,
            dependencies,
            runtimeRequirements: null,
            storageDriverRequirements: null,
            IncidentStrategyBuiltIns.FaultReference);
    }

    private static ExecutableActivityTemplate Template(string id, string hash)
    {
        var node = new ExecutableNode("node", "node", "test", "1", "consumer", JsonSerializer.SerializeToElement(new { }), new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), outputCaptures: new Dictionary<string, RuntimeOutputCapture>());
        return new ExecutableActivityTemplate(id, hash, node, new Dictionary<string, WorkflowExecutableResumeTarget>(), [], [], [], "fingerprint", new Dictionary<string, string>(), DateTimeOffset.UtcNow);
    }

    private sealed class Database : IAsyncDisposable
    {
        private readonly SqliteConnection connection;
        private readonly string connectionString;
        private readonly string? databasePath;
        private Database(SqliteConnection connection, string connectionString, string? databasePath = null)
        {
            this.connection = connection;
            this.connectionString = connectionString;
            this.databasePath = databasePath;
        }

        public static async Task<Database> CreateAsync()
        {
            var connectionString = $"Data Source=runtime-artifacts-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
            var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
            await context.Database.EnsureCreatedAsync();
            return new Database(connection, connectionString);
        }

        public static async Task<Database> CreateFileAsync()
        {
            var fileName = $"elsa-runtime-artifacts-{Guid.NewGuid():N}.db";
            var databasePath = Path.Join(Path.GetTempPath(), fileName);
            var connectionString = $"Data Source={databasePath};Pooling=False";
            var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
                await command.ExecuteNonQueryAsync();
            }
            await using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(connection).Options);
            await context.Database.EnsureCreatedAsync();
            return new Database(connection, connectionString, databasePath);
        }

        public Fixture Open(string scope, params IInterceptor[] interceptors) => Open(PersistenceAccessContext.Scoped(new PersistenceScope(scope)), interceptors);

        public Fixture Open(PersistenceAccessContext access, params IInterceptor[] interceptors)
        {
            var fixtureConnection = new SqliteConnection(connectionString);
            var ownershipTransferred = false;
            try
            {
                fixtureConnection.Open();
                var options = new DbContextOptionsBuilder<RuntimeSqliteDbContext>().UseSqlite(fixtureConnection);
                foreach (var interceptor in interceptors)
                    options.AddInterceptors(interceptor);
                var context = new RuntimeSqliteDbContext(options.Options);
                var codec = new HmacRuntimeRecoveryContinuationCodec(Options.Create(new RuntimeRecoveryContinuationOptions
                {
                    SigningKey = "ef-runtime-test-recovery-signing-key-32-bytes",
                    AllowEphemeralDevelopmentKey = false
                }));
                var fixture = new Fixture(
                    context,
                    new EfWorkflowExecutableSourceReferenceStore(context, new Accessor(access), codec),
                    new EfWorkflowExecutableStore(context, new Accessor(access)),
                    new EfExecutableActivityTemplateStore(context, new Accessor(access), codec),
                    fixtureConnection);
                ownershipTransferred = true;
                return fixture;
            }
            finally
            {
                if (!ownershipTransferred)
                    fixtureConnection.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await connection.DisposeAsync();
            if (databasePath is not null)
            {
                File.Delete(databasePath);
                File.Delete(databasePath + "-wal");
                File.Delete(databasePath + "-shm");
            }
        }
    }

    private sealed class Fixture(RuntimeSqliteDbContext context, EfWorkflowExecutableSourceReferenceStore store, EfWorkflowExecutableStore executable, EfExecutableActivityTemplateStore template, SqliteConnection connection) : IAsyncDisposable
    {
        public RuntimeSqliteDbContext Context { get; } = context;
        public EfWorkflowExecutableSourceReferenceStore Store { get; } = store;
        public EfWorkflowExecutableStore Executable { get; } = executable;
        public EfExecutableActivityTemplateStore Template { get; } = template;
        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await connection.DisposeAsync();
        }
    }

    private sealed class Accessor(PersistenceAccessContext current) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current { get; } = current;
    }

    private sealed class ReaderCommandInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Commands.Add(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class ThrowingReadInterceptor : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result) =>
            throw new SqliteException("provider read failure", 1, 1);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<InterceptionResult<DbDataReader>>(new SqliteException("provider read failure", 1, 1));
    }

    private sealed class ThrowingSaveInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            throw new DbUpdateException("provider save failure");
    }

    private sealed class ThrowingInvalidOperationSaveInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("provider save failure");
    }

    private sealed class AfterFirstSaveInterceptor(Func<Task> after) : SaveChangesInterceptor
    {
        private int invoked;

        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref invoked, 1) == 0)
                await after();
            return result;
        }
    }

    private sealed class RecreateBeforeFirstCommandInterceptor(Func<Task> recreate) : DbCommandInterceptor
    {
        private int invoked;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            await RecreateOnceAsync();
            return result;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await RecreateOnceAsync();
            return result;
        }

        private async Task RecreateOnceAsync()
        {
            if (Interlocked.Exchange(ref invoked, 1) == 0)
                await recreate();
        }
    }

    private sealed class RecreateBeforeSaveInterceptor(Func<Task> recreate) : SaveChangesInterceptor
    {
        private int invoked;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref invoked, 1) == 0)
                await recreate();
            return result;
        }
    }

    /// <summary>
    /// Commits a competing holder's write before every point where the intercepted context can write: before
    /// <c>SaveChanges</c>, before a transaction starts, and before any command issued outside a transaction (which
    /// covers set-based updates and deletes). Competition is unbounded up to a safety cap; an operation that only
    /// succeeds once competition stops reaches the cap and fails the assertion, so retry-until-quiet designs cannot
    /// pass. No competition runs inside an open transaction, so it never contends with the subject's own locks.
    /// </summary>
    private sealed class CompetingHolderInterceptor(Func<int, Task> compete)
        : ISaveChangesInterceptor, IDbTransactionInterceptor, IDbCommandInterceptor
    {
        private const int MaxCompetingWrites = 512;
        private int attempts;

        public int Attempts => Volatile.Read(ref attempts);

        public void AssertContendedWithoutExhaustingCompetition()
        {
            Assert.True(Attempts > 0, "No competing write was injected; the subject's write path was not intercepted.");
            Assert.True(Attempts < MaxCompetingWrites, $"The subject only succeeded after {MaxCompetingWrites} competing writes stopped.");
        }

        public async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context?.Database.CurrentTransaction is null)
                await CompeteAsync();
            return result;
        }

        public async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            await CompeteAsync();
            return result;
        }

        public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.Transaction is null)
                await CompeteAsync();
            return result;
        }

        public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.Transaction is null)
                await CompeteAsync();
            return result;
        }

        public async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            if (command.Transaction is null)
                await CompeteAsync();
            return result;
        }

        private async Task CompeteAsync()
        {
            var attempt = Interlocked.Increment(ref attempts);
            if (attempt < MaxCompetingWrites)
                await compete(attempt);
        }
    }

    private sealed class RecreateBeforeTransactionInterceptor(Func<Task> recreate) : DbTransactionInterceptor
    {
        private int invoked;

        public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref invoked, 1) == 0)
                await recreate();
            return result;
        }
    }

    private sealed class RecreateAfterClaimReadInterceptor(Func<Task> recreate, int triggerAfterReaders = 2) : DbCommandInterceptor
    {
        private int readerCount;

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref readerCount);
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref readerCount) == triggerAfterReaders &&
                Interlocked.CompareExchange(ref readerCount, triggerAfterReaders + 1, triggerAfterReaders) == triggerAfterReaders)
                await recreate();
            return result;
        }
    }

    private sealed class RecreateAfterExecutableReadsInterceptor(Func<Task> recreate) : DbCommandInterceptor
    {
        private int readerCount;

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref readerCount) == 2)
                await recreate();
            return result;
        }
    }


    private sealed class HideTemplateLookupInterceptor(int lookupCount) : DbCommandInterceptor
    {
        private int remaining = lookupCount;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Decrement(ref remaining) >= 0)
            {
                foreach (DbParameter parameter in command.Parameters)
                {
                    if (parameter.Value is string)
                        parameter.Value = "__hidden__";
                }
            }

            return result;
        }
    }

    private sealed class AlwaysUniqueTemplateSaveInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<InterceptionResult<int>>(
                new DbUpdateException("template create conflict", new SqliteException("template create conflict", 19, 2067)));
    }
}
