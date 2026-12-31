using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.Tests;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Entities;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;
using Elsa.Secrets.Tests.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Xunit;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests;

public sealed class SqliteEfSecretRecordStoreTests
{
    [Fact]
    public async Task Preserved_Casing_Uses_Normalized_Keys_For_Every_Write_And_Reopen()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var recordStore = fixture.RecordStore;
        var secret = Secret("tenant-a", "DbConnectionString", "first");
        Assert.True(await recordStore.TryAddAsync(secret));
        Assert.False(await recordStore.TryAddAsync(Secret("tenant-a", "DBCONNECTIONSTRING", "duplicate")));
        Assert.True(await recordStore.TryAddAsync(Secret("tenant-b", "DBCONNECTIONSTRING", "other-tenant")));
        Assert.Equal("dbconnectionstring", (await fixture.Context.Secrets.AsNoTracking().SingleAsync(row => row.TenantId == "tenant-a")).NormalizedName);

        await using var reopened = await fixture.CreateSiblingAsync();
        var loaded = (await reopened.RecordStore.FindWithRevisionAsync("tenant-a", "dbconnectionstring"))!;
        Assert.Equal("DbConnectionString", loaded.Secret.Name);
        loaded.Secret.Description = "updated";
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await reopened.RecordStore.SaveAsync(loaded.Secret, loaded.Revision)).Status);
        Assert.Equal("updated", (await recordStore.FindAsync("tenant-a", "dbconnectionstring"))!.Description);

        loaded = (await reopened.RecordStore.FindWithRevisionAsync("tenant-a", "dbconnectionstring"))!;
        loaded.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await reopened.RecordStore.SaveAsync(loaded.Secret, loaded.Revision)).Status);
        Assert.True(await recordStore.TryAddAsync(Secret("tenant-a", "DBConnectionString", "successor")));
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await reopened.RecordStore.SaveAsync(loaded.Secret, loaded.Revision)).Status);
        Assert.Equal("DBConnectionString", (await recordStore.FindAsync("tenant-a", "dbconnectionstring"))!.Name);
    }

    [Fact]
    public async Task Migrate_crud_revision_conflict_and_tenant_isolation()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var recordStore = fixture.RecordStore;
        var alpha = Secret("tenant-a", "payments.api", "alpha");
        var beta = Secret("tenant-b", "payments.api", "beta");

        Assert.True(await recordStore.TryAddAsync(alpha));
        Assert.False(await recordStore.TryAddAsync(Secret("tenant-a", "payments.api", "duplicate")));
        Assert.True(await recordStore.TryAddAsync(beta));
        var storedAlpha = await recordStore.FindAsync("tenant-a", alpha.Name);
        Assert.Equal("alpha", storedAlpha?.GetLatestActiveVersion(DateTimeOffset.UnixEpoch)?.Payload.Value);
        var storedBeta = await recordStore.FindAsync("tenant-b", beta.Name);
        Assert.Equal("beta", storedBeta?.GetLatestActiveVersion(DateTimeOffset.UnixEpoch)?.Payload.Value);

        var current = await recordStore.FindWithRevisionAsync("tenant-a", alpha.Name);
        Assert.NotNull(current);
        Assert.StartsWith("ef:", current.Revision, StringComparison.Ordinal);
        current.Secret.DisplayName = "updated";
        var updated = await recordStore.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, updated.Status);
        Assert.NotEqual(current.Revision, updated.Revision);

        var stale = await recordStore.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, stale.Status);
        var missing = await recordStore.SaveAsync(
            Secret("tenant-a", "missing", "value"),
            "ef:" + new string('0', 32));
        Assert.Equal(SecretRevisionSaveStatus.NotFound, missing.Status);
        var invalid = await recordStore.SaveAsync(current.Secret, "gw:00000000000000000001");
        Assert.Equal(SecretRevisionSaveStatus.Conflict, invalid.Status);

        current.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await recordStore.SaveAsync(current.Secret, updated.Revision)).Status);
        Assert.Equal(SecretStatus.Deleted, (await recordStore.FindAsync("tenant-a", alpha.Name))!.Status);
        var successor = Secret("tenant-a", alpha.Name, "successor");
        Assert.True(await recordStore.TryAddAsync(successor));
        Assert.Equal(successor.Id, (await recordStore.FindAsync("tenant-a", alpha.Name))!.Id);
    }

    [Fact]
    public async Task A_deleted_name_is_free_while_the_key_admits_one_row_holding_the_name_on_sqlite()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        await using var bypass = await fixture.CreateSiblingAsync();
        await SecretNameReuseScenario.RunAsync(fixture.Context, bypass.Context);
    }

    [Fact]
    public async Task List_combines_search_facets_status_scope_count_and_paging()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var recordStore = fixture.RecordStore;
        await recordStore.TryAddAsync(Secret("tenant-a", "payments.alpha", "a", "Payments Alpha", scope: "Finance"));
        await recordStore.TryAddAsync(Secret("tenant-a", "payments.configuration", "b", "Payments Config", SecretStoreNames.Configuration, "Finance"));
        await recordStore.TryAddAsync(Secret("tenant-a", "payments.other", "c", "Payments Other", scope: "Operations"));
        await recordStore.TryAddAsync(Secret("tenant-a", "orders.alpha", "d", "Orders Alpha", scope: "Finance"));
        var deleted = Secret("tenant-a", "payments.deleted", "e", "Payments Deleted", scope: "Finance");
        deleted.Status = SecretStatus.Deleted;
        await recordStore.TryAddAsync(deleted);

        var filtered = await recordStore.ListPageAsync("tenant-a", new SecretRecordStoreListRequest(
            search: "PAYMENTS",
            typeName: SecretTypeNames.Text,
            typeNames: [SecretTypeNames.Text, SecretTypeNames.RsaKey],
            storeName: SecretStoreNames.Encrypted,
            storeNames: [SecretStoreNames.Encrypted],
            scope: "FINANCE",
            status: SecretStatus.Active,
            excludedStatus: SecretStatus.Deleted));
        Assert.Equal(1, filtered.TotalCount);
        Assert.Equal("payments.alpha", Assert.Single(filtered.Items).Name);

        var page = await recordStore.ListPageAsync("tenant-a", new SecretRecordStoreListRequest(skip: 1, take: 2));
        Assert.Equal(5, page.TotalCount);
        Assert.Equal(["payments.alpha", "payments.configuration"], page.Items.Select(secret => secret.Name));
    }

    [Fact]
    public async Task Lookup_facets_support_long_non_ascii_values_with_ordinal_ignore_case()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var typeName = new string('t', 100) + "é";
        var storeName = new string('s', 100) + "München";
        var scope = new string('p', 100) + "straße";
        var secret = Secret("tenant-a", "long.lookup", "value");
        secret.TypeName = typeName;
        secret.StoreName = storeName;
        secret.Scope = scope;

        await fixture.RecordStore.TryAddAsync(secret);

        var page = await fixture.RecordStore.ListPageAsync(
            "tenant-a",
            new SecretRecordStoreListRequest(
                typeName: typeName.ToUpperInvariant(),
                storeName: storeName.ToUpperInvariant(),
                scope: scope.ToUpperInvariant()));

        Assert.Equal(secret.Name, Assert.Single(page.Items).Name);
        var record = await fixture.Context.Secrets.AsNoTracking().SingleAsync();
        Assert.Equal(SecretsSearchKeys.LookupKey(typeName), record.TypeNameLookupKey);
        Assert.Equal(SecretsSearchKeys.LookupKey(storeName), record.StoreNameLookupKey);
        Assert.Equal(SecretsSearchKeys.LookupKey(scope), record.ScopeLookupKey);
        Assert.All(
            new[] { record.TypeNameLookupKey, record.StoreNameLookupKey, record.ScopeLookupKey },
            key => Assert.True(key!.Length > 64));
    }

    [Fact]
    public async Task Save_concurrent_create_returns_conflict_for_the_loser()
    {
        var saveBarrier = new SaveBarrierInterceptor(2);
        await using var first = await SqliteFixture.CreateAsync(saveBarrier);
        await using var second = await first.CreateSiblingAsync();
        var revisions = new[]
        {
            first.RecordStore,
            second.RecordStore
        };
        var secret = Secret("tenant-a", "racing.create", "value");

        var results = await Task.WhenAll(
            revisions.Select(recordStore => recordStore.SaveAsync(secret, expectedRevision: null).AsTask()));

        Assert.Contains(results, result => result.Status == SecretRevisionSaveStatus.Saved);
        Assert.Contains(results, result => result.Status == SecretRevisionSaveStatus.Conflict);
        Assert.Equal(1, await first.Context.Secrets.CountAsync());
    }

    [Theory]
    [InlineData(SecretStatus.Active)]
    [InlineData(SecretStatus.Deleted)]
    public async Task Save_returns_conflict_when_another_writer_saves_after_the_revision_was_compared(SecretStatus savedStatus)
    {
        var race = new BeforeSaveInterceptor();
        await using var late = await SqliteFixture.CreateAsync(race);
        await using var winner = new SecretsSqliteDbContext(SqliteOptions(late.Connection).Options);
        var winning = new EfSecretRecordStore(winner);
        await winning.TryAddAsync(Secret("tenant-a", "racing.save", "value"));
        var lateLoad = (await late.RecordStore.FindWithRevisionAsync("tenant-a", "racing.save"))!;
        lateLoad.Secret.Status = savedStatus;
        lateLoad.Secret.Description = "late";
        race.BeforeSave = async () =>
        {
            var load = (await winning.FindWithRevisionAsync("tenant-a", "racing.save"))!;
            load.Secret.Description = "winner";
            Assert.Equal(SecretRevisionSaveStatus.Saved, (await winning.SaveAsync(load.Secret, load.Revision)).Status);
        };

        var result = await late.RecordStore.SaveAsync(lateLoad.Secret, lateLoad.Revision);

        Assert.Equal(SecretRevisionSaveStatus.Conflict, result.Status);
        var stored = (await winning.FindAsync("tenant-a", "racing.save"))!;
        Assert.Equal((SecretStatus.Active, "winner"), (stored.Status, stored.Description));
    }

    [Fact]
    public async Task Active_only_normalizes_offset_expiries_to_utc()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        // 14:00+02:00 == 12:00Z; 10:30-01:00 == 11:30Z, so the version is still active.
        var plusTwo = new DateTimeOffset(2026, 8, 16, 14, 0, 0, TimeSpan.FromHours(2));
        await fixture.RecordStore.TryAddAsync(Secret("tenant-a", "offset.future", "v", expiresAt: plusTwo));
        var now = new DateTimeOffset(2026, 8, 16, 10, 30, 0, TimeSpan.FromHours(-1));
        var page = await fixture.RecordStore.ListPageAsync(
            "tenant-a",
            new SecretRecordStoreListRequest(activeOnly: true, now: now, take: 20));
        Assert.Equal("offset.future", Assert.Single(page.Items).Name);
    }

    [Fact]
    public async Task Search_refuses_an_oversized_scoped_catalog()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        for (var index = 0; index < 10_001; index++)
            fixture.Context.Secrets.Add(SecretRecordMapper.ToRecord(Secret("tenant-a", $"bounded-{index:D5}", "v")));
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.RecordStore.ListPageAsync(
                "tenant-a",
                new SecretRecordStoreListRequest(search: "pay", take: 25)));
        Assert.Contains("10,000", exception.Message, StringComparison.Ordinal);

        var visible = await fixture.RecordStore.ListPageAsync("tenant-a",
            new SecretRecordStoreListRequest(search: "bounded", names: SecretNameFilter.Only(["BOUNDED-00010"])));
        Assert.Equal(1, visible.TotalCount);
        Assert.Equal("bounded-00010", Assert.Single(visible.Items).Name);
    }

    [Fact]
    public async Task History_table_is_module_scoped_after_migrate()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        await using var command = fixture.Connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '%EFMigrationsHistory%'";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(0));
        Assert.Contains(SecretsEfModule.HistoryTableName, names);
        Assert.DoesNotContain("__EFMigrationsHistory", names);
    }

    [Fact]
    public async Task Provider_guard_refuses_sqlite_context_when_postgres_is_expected()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EfDatabaseMigrator.ApplyAsync(fixture.Context, SecretsPostgreSqlDbContext.ExpectedProviderName));
        Assert.Contains(SecretsSqliteDbContext.ExpectedProviderName, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_fails_when_the_initial_migration_is_pending()
    {
        await using var database = new TemporarySqliteDatabase("secrets-ef-pending");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SecretsSqliteDbContext>()
            .UseSqlite(connection, sqlite => sqlite
                .MigrationsAssembly(typeof(SecretsSqliteDbContext).Assembly.GetName().Name)
                .MigrationsHistoryTable(SecretsEfModule.HistoryTableName))
            .Options;
        await using var context = new SecretsSqliteDbContext(options);
        var exception = await Assert.ThrowsAsync<EfPendingMigrationsException>(() =>
            EfDatabaseMigrator.ApplyAsync(context, SecretsSqliteDbContext.ExpectedProviderName, EfMigratePolicy.Validate));
        Assert.Contains("pending migrations", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A provider failure an execution strategy re-raised must still reach the store's own exception, and must still
    /// leave the change tracker clean. Before #1814 the wrapper escaped this store untouched, because every clause
    /// here was keyed to <c>DbUpdateException</c> by type and the wrapper is an <c>InvalidOperationException</c>.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_wrapped_provider_failure_is_normalized_on_add_and_on_save(bool wrapped)
    {
        var failure = wrapped
            ? ProviderFailures.FailingSaveInterceptor.WrappedProviderFailure()
            : new ProviderFailures.FailingSaveInterceptor(() => new DbUpdateException("save failed", new ProviderFailures.SyntheticProviderException()));
        await using var fixture = await SqliteFixture.CreateAsync(failure);

        var add = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.RecordStore.TryAddAsync(Secret("tenant-a", "payments.api", "alpha")).AsTask());

        Assert.Contains("Could not add secret", add.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Context.ChangeTracker.Entries());

        var save = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.RecordStore.SaveAsync(Secret("tenant-a", "payments.api", "alpha"), null).AsTask());

        Assert.Contains("Could not save secret", save.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Context.ChangeTracker.Entries());
    }

    /// <summary>
    /// Wrapped, the old clause could not match a create race at all, so "another writer won" surfaced as a thrown
    /// exception instead of the documented <c>false</c> and <c>Conflict</c> answers.
    /// </summary>
    /// <remarks>
    /// The wrapper here is a store boundary's, not an execution strategy's, and the distinction is worth stating
    /// because an earlier version of this comment got it wrong. SQL Server's strategy wraps only errors its transient
    /// detector lists, and 2627 and 2601, the unique-key violations, are not among them; 1205 and 10054 are. The shape
    /// is identical either way, which is what this test pins, but the strategy is not what produces it for a conflict.
    /// </remarks>
    [Fact]
    public async Task A_wrapped_unique_violation_is_still_the_documented_conflict_answer()
    {
        const int uniqueViolation = 2627;
        var races = new ProviderFailures.FailingSaveInterceptor(
            () => ProviderFailures.WrappedSaveFailure(new ProviderFailures.SqlException(uniqueViolation)));
        await using var fixture = await SqliteFixture.CreateAsync(races);

        Assert.False(await fixture.RecordStore.TryAddAsync(Secret("tenant-a", "payments.api", "alpha")));
        Assert.Empty(fixture.Context.ChangeTracker.Entries());

        var saved = await fixture.RecordStore.SaveAsync(Secret("tenant-a", "payments.api", "beta"), null);

        Assert.Equal(SecretRevisionSaveStatus.Conflict, saved.Status);
        Assert.Empty(fixture.Context.ChangeTracker.Entries());
    }

    /// <summary>A row whose key says something else than its secret is damaged: another secret's payload, a live secret under a tombstone or a deleted one still holding its name.</summary>
    [Theory]
    [InlineData("other.name", SecretStatus.Active, "")]
    [InlineData("payments.api", SecretStatus.Active, "secret-id")]
    [InlineData("payments.api", SecretStatus.Deleted, "")]
    public async Task A_secret_that_does_not_match_the_key_of_its_row_is_refused_on_every_read(string name, SecretStatus status, string tombstone)
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var secret = Secret("tenant-a", name, "alpha");
        secret.Status = status;
        var record = SecretRecordMapper.ToRecord(secret);
        record.NormalizedName = "payments.api";
        record.Tombstone = tombstone;
        fixture.Context.Secrets.Add(record);
        await fixture.Context.SaveChangesAsync();
        fixture.Context.ChangeTracker.Clear();

        await AssertRefusedAsync(() => fixture.RecordStore.FindAsync("tenant-a", "payments.api").AsTask());
        await AssertRefusedAsync(() => fixture.RecordStore.FindWithRevisionAsync("tenant-a", "payments.api").AsTask());
        await AssertRefusedAsync(() => fixture.RecordStore.ListPageAsync("tenant-a", new SecretRecordStoreListRequest()).AsTask());

        static async Task AssertRefusedAsync(Func<Task> read) =>
            Assert.Equal("The stored secret does not match the key of its row.", (await Assert.ThrowsAsync<InvalidOperationException>(read)).Message);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, " ")]
    public async Task Reading_a_row_requires_a_stored_identity(bool includeId, string? id)
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var secret = Secret("tenant-a", "payments.api", "synthetic");
        var row = SecretRecordMapper.ToRecord(secret);
        var document = JsonNode.Parse(row.Payload)!.AsObject();
        if (includeId)
            document["id"] = id;
        else
            Assert.True(document.Remove("id"));
        row.Payload = document.ToJsonString();
        fixture.Context.Secrets.Add(row);
        await fixture.Context.SaveChangesAsync();

        await using var reopened = await fixture.CreateSiblingAsync();
        await Assert.ThrowsAsync<JsonException>(() => reopened.RecordStore.FindAsync(secret.TenantId, secret.Name).AsTask());
    }

    [Fact]
    public async Task Saving_an_older_document_preserves_the_versions_and_omits_the_derived_copy()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var secret = Secret("tenant-a", "payments.api", "first");
        secret.AddVersion(secret.NextVersion(SecretPayload.FromValue("second"), null, DateTimeOffset.UnixEpoch));
        Assert.True(await fixture.RecordStore.TryAddAsync(secret));
        var row = await fixture.Context.Secrets.SingleAsync();
        var legacy = JsonNode.Parse(row.Payload)!.AsObject();
        Assert.False(legacy.ContainsKey("ownerId"));
        Assert.False(legacy.ContainsKey("pendingWrite"));
        legacy["latestActiveVersion"] = legacy["versions"]![1]!.DeepClone();
        row.Payload = legacy.ToJsonString();
        await fixture.Context.SaveChangesAsync();

        await using var reopened = await fixture.CreateSiblingAsync();
        var loaded = await reopened.RecordStore.FindWithRevisionAsync("tenant-a", secret.Name);
        Assert.NotNull(loaded);
        Assert.Null(loaded.Secret.OwnerId);
        Assert.Null(loaded.Secret.PendingWrite);
        loaded.Secret.Description = "updated";
        var saved = await reopened.RecordStore.SaveAsync(loaded.Secret, loaded.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);

        var rewritten = await fixture.Context.Secrets.AsNoTracking().SingleAsync();
        var document = JsonNode.Parse(rewritten.Payload)!.AsObject();
        Assert.False(document.ContainsKey("ownerId"));
        Assert.False(document.ContainsKey("pendingWrite"));
        Assert.False(document.ContainsKey("latestActiveVersion"));
        Assert.True(JsonNode.DeepEquals(legacy["versions"], document["versions"]));
        Assert.Equal("updated", document["description"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("existing-credential", 3)]
    public async Task Saving_a_managed_document_preserves_the_owner_and_approved_destination(string? targetId, int? expectedVersion)
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var secret = Secret("tenant-a", "payments.temporary", "first");
        Assert.True(await fixture.RecordStore.TryAddAsync(secret));
        var row = await fixture.Context.Secrets.SingleAsync();
        var original = JsonNode.Parse(row.Payload)!.AsObject();
        original["ownerId"] = "original-owner";
        original["pendingWrite"] = new JsonObject
        {
            ["targetName"] = "payments.api",
            ["ownerVersion"] = 7
        };
        if (targetId is not null)
        {
            original["pendingWrite"]!["targetId"] = targetId;
            original["pendingWrite"]!["expectedVersion"] = expectedVersion;
        }
        row.Payload = original.ToJsonString();
        await fixture.Context.SaveChangesAsync();

        await using var reopened = await fixture.CreateSiblingAsync();
        var loaded = await reopened.RecordStore.FindWithRevisionAsync(secret.TenantId, secret.Name);
        Assert.NotNull(loaded);
        Assert.Equal("original-owner", loaded.Secret.OwnerId);
        Assert.Equal(new PendingSecretWrite("payments.api", targetId, expectedVersion, 7), loaded.Secret.PendingWrite);
        loaded.Secret.Description = "updated";
        var saved = await reopened.RecordStore.SaveAsync(loaded.Secret, loaded.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);

        var rewritten = await fixture.Context.Secrets.AsNoTracking().SingleAsync();
        var document = JsonNode.Parse(rewritten.Payload)!.AsObject();
        Assert.Equal("original-owner", document["ownerId"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(original["pendingWrite"], document["pendingWrite"]));
        Assert.Equal("updated", document["description"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_row_with_a_newer_incompatible_schema_reports_skew_on_every_read_and_before_a_write_replaces_it()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var secret = Secret("tenant-a", "payments.api", "alpha");
        await fixture.RecordStore.TryAddAsync(secret);
        var revision = (await fixture.RecordStore.FindWithRevisionAsync("tenant-a", secret.Name))!.Revision;
        var row = await fixture.Context.Secrets.SingleAsync();
        Assert.Equal(SecretsEfModule.SchemaVersion, row.SchemaVersion);

        await EfSchemaVersionSkewTestSupport.ArrangeSkewedRowAsync(fixture.Context, _ => row.SchemaVersion = "3.0.0", v => row.Payload = v);

        Func<Task>[] operations =
        [
            () => fixture.RecordStore.FindAsync("tenant-a", secret.Name).AsTask(),
            () => fixture.RecordStore.FindWithRevisionAsync("tenant-a", secret.Name).AsTask(),
            () => fixture.RecordStore.ListPageAsync("tenant-a", new SecretRecordStoreListRequest()).AsTask(),
            () => fixture.RecordStore.SaveAsync(Secret("tenant-a", secret.Name, "beta"), revision).AsTask()
        ];
        foreach (var operation in operations)
        {
            var skew = await Assert.ThrowsAsync<EfSchemaVersionSkewException>(operation);
            Assert.Equal("Secrets", skew.Family);
            Assert.Equal("3.0.0", skew.Found);
            Assert.Equal(SecretsEfModule.SchemaVersion, skew.Expected);
            fixture.Context.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Deleting a secret writes a row keyed by its tenant id, name and id, so a secret is accepted only when that row fits
    /// <see cref="SecretNameConstraints.MaximumKeyLength"/>, on every provider: one at the limit is created and deleted,
    /// and one past it is refused by every write that would add it.
    /// </summary>
    [Fact]
    public async Task A_secret_is_accepted_only_when_the_row_its_delete_writes_fits_the_key()
    {
        await using var fixture = await SqliteFixture.CreateAsync();
        var tenantId = SecretKeyLimit.TenantId;
        var atLimit = Secret(tenantId, new string('a', SecretKeyLimit.NameLength), "value");
        SecretKeyLimit.AssertFillsKey(atLimit.Name, atLimit.Id);

        Assert.True(await fixture.RecordStore.TryAddAsync(atLimit));
        var loaded = (await fixture.RecordStore.FindWithRevisionAsync(tenantId, atLimit.Name))!;
        loaded.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await fixture.RecordStore.SaveAsync(loaded.Secret, loaded.Revision)).Status);
        Assert.Equal(atLimit.Id, (await fixture.Context.Secrets.AsNoTracking().SingleAsync()).Tombstone);

        var pastLimit = Secret(tenantId, atLimit.Name + "a", "value");
        Func<Task>[] writes =
        [
            () => fixture.RecordStore.TryAddAsync(pastLimit).AsTask(),
            () => fixture.RecordStore.SaveAsync(pastLimit, null).AsTask()
        ];
        foreach (var write in writes)
        {
            var refused = await Assert.ThrowsAsync<InvalidSecretException>(write);
            Assert.Contains($"cannot exceed {atLimit.Name.Length} characters", refused.Message, StringComparison.Ordinal);
        }

        Assert.Equal(1, await fixture.Context.Secrets.CountAsync());
    }

    /// <summary>
    /// The stamp migration fills the column only for the rows it finds, then drops the default: a row written later
    /// without a stamp is refused, never read as the baseline.
    /// </summary>
    [Fact]
    public async Task A_row_written_without_a_stamp_after_the_stamp_migration_is_refused()
    {
        await using var database = new TemporarySqliteDatabase("secrets-ef-poststamp");
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync();
        await using var context = new SecretsSqliteDbContext(SqliteOptions(connection).Options);
        await context.Database.MigrateAsync();
        await using var preStamp = new SecretsSqliteDbContext(SqliteOptions(connection)
            .ReplaceService<IModelCustomizer, UnstampedSecretsModel>()
            .Options);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new EfSecretRecordStore(preStamp).TryAddAsync(Secret("tenant-a", "payments.api", "alpha")).AsTask());

        var constraint = Assert.IsType<SqliteException>(Assert.IsType<DbUpdateException>(failure.InnerException).InnerException);
        Assert.Contains($"{SecretsEfModule.TableName}.SchemaVersion", constraint.Message, StringComparison.Ordinal);
    }

    private static DbContextOptionsBuilder<SecretsSqliteDbContext> SqliteOptions(SqliteConnection connection) =>
        new DbContextOptionsBuilder<SecretsSqliteDbContext>()
            .UseSqlite(connection, sqlite => sqlite
                .MigrationsAssembly(typeof(SecretsSqliteDbContext).Assembly.GetName().Name)
                .MigrationsHistoryTable(SecretsEfModule.HistoryTableName));

    private static Secret Secret(
        string tenantId,
        string name,
        string value,
        string? displayName = null,
        string storeName = SecretStoreNames.Encrypted,
        string? scope = null,
        DateTimeOffset? expiresAt = null) => new()
        {
            Id = SecretTestIds.Next(),
            TenantId = tenantId,
            Name = name,
            DisplayName = displayName ?? name,
            TypeName = SecretTypeNames.Text,
            StoreName = storeName,
            Scope = scope,
            Versions =
            [
                new SecretVersion
                {
                    Version = 1,
                    Status = SecretStatus.Active,
                    ExpiresAt = expiresAt,
                    Payload = SecretPayload.FromValue(value)
                }
            ]
        };

    internal sealed class SqliteFixture : IAsyncDisposable
    {
        private SqliteFixture(
            string path,
            SqliteConnection connection,
            SecretsSqliteDbContext context,
            ISecretRecordStore recordStore,
            IInterceptor? interceptor,
            TemporarySqliteDatabase? ownedDatabase = null)
        {
            Path = path;
            Connection = connection;
            Context = context;
            RecordStore = recordStore;
            _interceptor = interceptor;
            _ownedDatabase = ownedDatabase;
        }

        private string Path { get; }
        public SqliteConnection Connection { get; }
        public SecretsSqliteDbContext Context { get; }
        public ISecretRecordStore RecordStore { get; }

        public async ValueTask<SqliteFixture> CreateSiblingAsync()
        {
            var connection = new SqliteConnection($"Data Source={Path}");
            try
            {
                await connection.OpenAsync();
                var options = new DbContextOptionsBuilder<SecretsSqliteDbContext>()
                    .UseSqlite(connection, sqlite => sqlite
                        .MigrationsAssembly(typeof(SecretsSqliteDbContext).Assembly.GetName().Name)
                        .MigrationsHistoryTable(SecretsEfModule.HistoryTableName))
                    .AddInterceptors(_interceptor is null ? [] : [_interceptor])
                    .Options;
                var context = new SecretsSqliteDbContext(options);
                return new SqliteFixture(Path, connection, context, new EfSecretRecordStore(context), _interceptor);
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        public static async ValueTask<SqliteFixture> CreateAsync(IInterceptor? interceptor = null)
        {
            var database = new TemporarySqliteDatabase("secrets-ef");
            var connection = new SqliteConnection(database.ConnectionString);
            try
            {
                await connection.OpenAsync();
                var options = new DbContextOptionsBuilder<SecretsSqliteDbContext>()
                    .UseSqlite(connection, sqlite => sqlite
                        .MigrationsAssembly(typeof(SecretsSqliteDbContext).Assembly.GetName().Name)
                        .MigrationsHistoryTable(SecretsEfModule.HistoryTableName))
                    .AddInterceptors(interceptor is null ? [] : [interceptor])
                    .Options;
                var context = new SecretsSqliteDbContext(options);
                try
                {
                    await EfDatabaseMigrator.ApplyAsync(context, SecretsSqliteDbContext.ExpectedProviderName);
                    return new SqliteFixture(database.Path, connection, context, new EfSecretRecordStore(context), interceptor, database);
                }
                catch (Exception)
                {
                    await context.DisposeAsync();
                    throw;
                }
            }
            catch (Exception)
            {
                await connection.DisposeAsync();
                await database.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Connection.DisposeAsync();
            if (_ownedDatabase is not null)
                await _ownedDatabase.DisposeAsync();
        }

        private readonly TemporarySqliteDatabase? _ownedDatabase;
        private readonly IInterceptor? _interceptor;
    }

    private sealed class BeforeSaveInterceptor : SaveChangesInterceptor
    {
        public Func<Task> BeforeSave { get; set; } = () => Task.CompletedTask;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            await BeforeSave();
            return result;
        }
    }

    private sealed class SaveBarrierInterceptor(int participantCount) : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _arrivals) == participantCount)
                _release.TrySetResult();

            await _release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    /// <summary>The current model without the stamp column, so the only thing a write with it leaves out is the stamp.</summary>
    private sealed class UnstampedSecretsModel(ModelCustomizerDependencies dependencies) : ModelCustomizer(dependencies)
    {
        public override void Customize(ModelBuilder modelBuilder, DbContext context)
        {
            base.Customize(modelBuilder, context);
            modelBuilder.Entity<SecretRecord>().Ignore(record => record.SchemaVersion);
        }
    }
}
