using System.Data.Common;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using SQLitePCL;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// A page costs the same however long the run list, the inbox, the journal and the playback of a workflow are. Instead of plans, this
/// compares the work that the database does: the pages that PostgreSQL touches, and the steps that SQLite takes.
/// </summary>
internal static class LongHistoryReadChecks
{
    private const int Rows = 20_000;
    private const int Limit = 10;
    private const string Tenant = "tenant";
    private const string Actor = "0/long";
    private static readonly string Long = new('A', 64);
    private const string Composite = "composite";

    internal static async Task<int> RunAsync(bool postgres)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var folder = Directory.CreateTempSubdirectory("long-history-");
        try
        {
            var work = new Work();
            var builder = new DbContextOptionsBuilder<KernelDb>().AddInterceptors(work);
            var file = Path.Combine(folder.FullName, "kernel.db");
            var options = postgres
                ? builder.UseNpgsql(Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES") ??
                    throw new InvalidOperationException("Use an empty dedicated PostgreSQL database.")).Options
                : builder.UseSqlite(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ConnectionString).Options;
            KernelDb Open() => postgres ? PostgresPreviewHosting.CreateShippedContext(options, "workflow") : KernelDb.ForRoots(options);
            if (postgres) await ProductStore.PrepareAsync(Open, token);
            else await new SqliteEmbeddedFoundation(file, "long-history", "workflow").InstallAsync(token);
            await using (var db = Open()) await WriteAsync(db, postgres, token);

            await CheckAsync(new EfStore(Open, postgres), work, postgres ? 100 : 5_000, token);
            return 0;
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task CheckAsync(EfStore store, Work work, long most, CancellationToken token)
    {
        var middle = new ActorListBookmark(Rows / 2, Copy(Rows / 2));
        await CostsAsync("the run list by reference", Limit, async () =>
            (await store.ReadRootActorListAsync(Tenant, new(), middle, Limit, token)).Items.Count);
        await CostsAsync("the run list from a time, oldest first", Limit, async () =>
            (await store.ReadRootActorListAsync(Tenant, new(From: 1, Order: ActorListOrder.OldestFirst), middle, Limit, token)).Items.Count);
        await CostsAsync("the run list until a time, newest first", Limit, async () =>
            (await store.ReadRootActorListAsync(Tenant, new(To: Rows, Order: ActorListOrder.NewestFirst), middle, Limit, token)).Items.Count);

        await CostsAsync("the inbox", Limit, async () => (await store.ReadRootInboxAsync(Tenant, Long, Rows / 2, Limit, token)).Rows.Count);
        await CostsAsync("the kept inbox", Limit, async () =>
            (await store.ReadRootParkInboxAsync(Tenant, Long, new(1, 1), 0, 2 * Rows + Rows / 2, Limit, token))!.Rows.Count);

        // A reader goes on from the last commit that it saw, or from after the last one.
        foreach (var (position, expected) in new[] { (0, Limit), (Rows, Limit), (2 * Rows - 1, 1), (2 * Rows + 1, 0) })
            await CostsAsync($"the journal from position {position}", expected, async () =>
                (await store.ReadRootJournalAsync(Tenant, Long, position, Limit, token)).Rows.Count);
        // Each commit holds two entries.
        foreach (var after in new[] { 0, Rows })
            await CostsAsync($"the journal after entry {after}", Limit, async () =>
                (await store.ReadRootSequencedJournalAsync(Tenant, Long, after, null, Limit, token))!.Items.Count);
        await CostsAsync("the journal up to an entry in the middle", Limit, async () =>
            (await store.ReadRootSequencedJournalAsync(Tenant, Long, Rows / 2, Rows, Limit, token))!.Items.Count);

        await CostsAsync("the playback", Limit, async () => (await store.ReadRootPlaybackAsync(Tenant, Long, new(Limit, Rows / 2, null, null), token))!.Items.Count);
        await CostsAsync("the playback of a composite activity", Limit, async () => (await store.ReadRootPlaybackAsync(Tenant, Long,
            new(Limit, Rows / 2, null, Composite) { IncludeDescendants = true }, token))!.Items.Count);

        async Task CostsAsync(string page, int expected, Func<Task<int>> readAsync)
        {
            work.Done = 0;
            var count = await readAsync();
            if (count != expected || work.Done is 0 || work.Done > most)
                throw new InvalidOperationException($"a page of {page} returned {count} rows for {work.Done} units of work, and may cost {most}");
            Console.WriteLine($"ok a page of {page} reads no more than it returns ({work.Done} units of work for {count} rows)");
        }
    }

    private static string Copy(int number) => $"copy-{100_000 + number}";

    /// <summary>One parked workflow with a long history among many finished ones.</summary>
    private static async Task WriteAsync(KernelDb db, bool postgres, CancellationToken token)
    {
        var header = DurableKeyJson.Write(new EfStore.RootHeader("workflow", "", "", [], false));
        var type = EngineDialect.For(db).ToDocument("\"workflow\"");
        await using (var engine = EngineDialect.For(db).Open(db))
        {
            engine.AddRange(Workflow(Actor, Long), Workflow("0/copy", "copy"), Birth(Actor, Long), Birth("0/copy", "copy"),
                new ActorListItemEntity { Tenant = Tenant, Reference = "copy", Status = (int)InstanceStatus.Finished, Type = type, Labels = "[]", EndedAt = 1, TerminalRevision = 1 },
                new StoredMessage { Id = "unread", InboxScope = InboxKey.FoundationOccurrenceScope, Target = Actor, Kind = "message" },
                new StoredMessage
                {
                    Id = "kept", InboxScope = InboxKey.FoundationOccurrenceScope, Target = Actor, Kind = "message", Seq = 1, Done = true, KeptBy = (short)ParkKeepReason.Consumed
                },
                new JournalEntryEntity { Actor = Actor, Entries = "[1,2]", EntryBytes = 5, RecordedAt = 1, FirstSequence = 1, LastSequence = 2 },
                new PlaybackActivityEntity { Actor = Actor, Activity = Composite, Sequence = 1, Revision = 1, Observation = "{}", RecordedAt = 1 },
                new PlaybackScopeEntity { Actor = Actor, Scope = Composite, Ordinal = 1, Sequence = 2 });
            // Only the messages that the check reads need a header. They stand in the middle of the others.
            engine.AddRange(Enumerable.Range(1, Limit).Select(number => new StoredMessage
            {
                Id = $"{Long}/{FoundationRootCreator.OperationDigest($"message-{number}")}/{Guid.NewGuid():N}", InboxScope = InboxKey.FoundationOccurrenceScope, Target = Actor, Kind = "message",
                Seq = Rows / 2 + number, Start = RootAdmissionWire.EncodeDirect($"message-{number}", 1, "message", null, due: null, held: false).Header
            }));
            await engine.SaveChangesAsync(token);

            await CopyAsync<StoredActor>("\"Reference\" = 'copy'", ("Id", "'0/copy-' || (100000 + i)"), ("Reference", "'copy-' || (100000 + i)"));
            await CopyAsync<RootBirthEntity>("\"Reference\" = 'copy'", ("Actor", "'0/copy-' || (100000 + i)"), ("Reference", "'copy-' || (100000 + i)"));
            await CopyAsync<ActorListItemEntity>("\"Reference\" = 'copy'", ("Reference", "'copy-' || (100000 + i)"), ("SortAt", "i"));
            await CopyAsync<StoredMessage>("\"Id\" = 'unread'", ("Id", "'unread-' || i"), ("Seq", $"CASE WHEN i < {Rows / 2} THEN 1 + i ELSE {Limit + 1} + i END"));
            await CopyAsync<StoredMessage>("\"Id\" = 'kept'", ("Id", "'kept-' || i"), ("Seq", $"{2 * Rows} + i"), ("KeptBy", "i % 2"));
            await CopyAsync<JournalEntryEntity>("\"Position\" = 0", ("Position", "2 * i"), ("FirstSequence", "2 * i + 1"), ("LastSequence", "2 * i + 2"));
            await CopyAsync<PlaybackActivityEntity>("\"Ordinal\" = 0", ("Activity", "'activity-' || i"), ("Ordinal", "i"), ("Sequence", "i + 1"));
            await CopyAsync<PlaybackScopeEntity>("\"Ordinal\" = 1", ("Ordinal", "i + 1"), ("Sequence", "i + 2"));

            async Task CopyAsync<T>(string template, params (string Column, string Value)[] changes) where T : class
            {
                var entity = engine.Model.FindEntityType(typeof(T))!;
                var columns = entity.GetProperties().Select(property => property.GetColumnName()).ToArray();
                var values = columns.Select(column => changes.FirstOrDefault(change => change.Column == column).Value ?? $"\"{column}\"");
                await engine.Database.ExecuteSqlRawAsync($"""
                    INSERT INTO "{entity.GetTableName()}" ({string.Join(", ", columns.Select(column => $"\"{column}\""))})
                    WITH RECURSIVE numbers(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM numbers WHERE i < {Rows})
                    SELECT {string.Join(", ", values)} FROM "{entity.GetTableName()}", numbers WHERE {template}
                    """, token);
            }
        }
        // A SQLite store never has statistics, so SQLite must choose the right index without them.
        if (postgres) await db.Database.ExecuteSqlRawAsync("ANALYZE", token);

        StoredActor Workflow(string id, string reference)
        {
            var parked = reference == Long;
            return new()
            {
                Id = id, Reference = reference, Tenant = Tenant, Model = "workflow", Header = header, State = "null", StateVersion = 1, Revision = 1, WriteRevision = 1,
                Status = (int)(parked ? InstanceStatus.Faulted : InstanceStatus.Finished), History = (int)Elsa.Workflows.Engine.Durable.History.Full,
                TerminalRevision = parked ? null : 1, TerminalAt = parked ? null : 1, ParkAt = parked ? 1 : null, ParkRevision = parked ? 1 : null
            };
        }

        static RootBirthEntity Birth(string id, string reference) => new() { Actor = id, Reference = reference, Tenant = Tenant, Creation = 1, FirstRevision = 1 };
    }

    /// <summary>Counts what the queries of a check cost.</summary>
    private sealed class Work : DbCommandInterceptor, IDbConnectionInterceptor
    {
        private const int Steps = 100;

        internal long Done { get; set; }

        public Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (connection is SqliteConnection { Handle: { } handle }) raw.sqlite3_progress_handler(handle, Steps, _ => { Done += Steps; return 0; }, null);
            return Task.CompletedTask;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command is not NpgsqlCommand query || !command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal)) return result;
            await using var explain = query.Clone();
            explain.CommandText = "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + query.CommandText;
            using var plan = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(cancellationToken))!);
            var root = plan.RootElement[0].GetProperty("Plan");
            Done += root.GetProperty("Shared Hit Blocks").GetInt64() + root.GetProperty("Shared Read Blocks").GetInt64();
            return result;
        }
    }
}
