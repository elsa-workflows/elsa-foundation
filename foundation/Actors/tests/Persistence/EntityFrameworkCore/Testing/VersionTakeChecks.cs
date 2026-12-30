using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

internal static class VersionTakeChecks
{
    internal static async Task Run(Func<EngineDb> create, IWorkerStore store, IWorkerStore cold)
    {
        var lease = TimeSpan.FromSeconds(10);
        Check.That((await Snapshot()).Fences.All(row => row.Epoch == 0 && row.Owner is null),
            "a newly versioned database has unowned partitions");

        foreach (var unsupported in IncompatibleFormats())
        {
            await SetFormatAsync(create, unsupported);
            var before = await Snapshot();
            await Refuses(async () => { await cold.TakeAsync(0, "unknown-single", lease); }, $"Stored {unsupported}.");
            await Refuses(async () => { await store.TakeAsync([0, 1], "unknown-set", lease); }, $"Stored {unsupported}.");
            Check.That(before.Same(await Snapshot()), "the incompatible single and set takes leave epochs, owners and node records unchanged");
        }
        await SetFormatAsync(create, StoreFormat.Current);
        var first = await store.TakeAsync([0, 1], "owner", lease);
        Check.That(first.Taken is [{ Epoch: 1 }, { Epoch: 1 }], "a supported marker admits an atomic set take");

        Func<string, Task>? assertOwnedRefusal = null;
        await using (var profile = create())
            if (profile.Database.IsSqlite())
            {
                const string inputId = "versioned-commit-input";
                InstanceRef actor = new("0/versioned-commit");
                var fence = first.Taken[0];
                var send = new TurnCommit(actor.Id, null, null, [], [], [new(inputId, actor, "input")], [], [], null);
                var batch = new CommitBatch(fence.Partition, fence.Epoch, fence.Position, lease, false, [send], [], []);
                assertOwnedRefusal = reason => CheckOwnedRefusalAsync(batch, reason);

                var unsupported = StoreFormat.Current with { MessageProtocol = 0 };
                await SetFormatAsync(create, unsupported);
                await assertOwnedRefusal($"Stored {unsupported}.");
                Check.That(!await profile.Messages.AnyAsync(message => message.Id == inputId), "the refused commit leaves no outbound input");

                await SetFormatAsync(create, StoreFormat.Current);
                Check.That((await store.CommitAsync(batch)).Landed && await profile.Messages.AnyAsync(message => message.Id == inputId),
                    "the same SQLite owner commits after restoring the supported marker");

                await using (var borrowed = new SqliteConnection(profile.Database.GetConnectionString()))
                {
                    var borrowedOptions = new DbContextOptionsBuilder<EngineDb>().UseSqlite(borrowed).Options;
                    var borrower = new EfStore(() => new EngineDb(borrowedOptions));
                    var empty = batch with { Turns = [] };
                    Check.That((await borrower.CommitAsync(empty)).Landed && (await borrower.CommitAsync(empty)).Landed,
                        "the owner can commit repeatedly over a borrowed closed connection");
                }
            }

        await SetFormatAsync(create, StoreFormat.Current with { MessageProtocol = 0 });
        var owned = await Snapshot();
        await Refuses(async () => { await store.RetakeAsync([new(0, 1, 0)], "owner", lease, countDeaths: false); }, "message protocol=0");
        Check.That(owned.Same(await Snapshot()), "refusing a retake leaves its existing node record and fence unchanged");
        await SetFormatAsync(create, StoreFormat.Current);
        Check.That((await store.RetakeAsync([new(0, 1, 0)], "owner", lease, countDeaths: false)).Taken is [{ Epoch: 2 }], "retake succeeds after restoring a supported marker");

        await using (var db = create())
        {
            db.StoreVersions.Remove(await db.StoreVersions.SingleAsync());
            await db.SaveChangesAsync();
        }
        var known = await Snapshot();
        await Refuses(async () => { await cold.TakeAsync(0, "missing", lease); }, "version marker is missing");
        if (assertOwnedRefusal is not null) await assertOwnedRefusal("version marker is missing");
        Check.That(known.Same(await Snapshot()), "a take refuses an absent marker without changing ownership");

        await using (var db = create())
        {
            var table = db.GetService<ISqlGenerationHelper>().DelimitIdentifier(StoreVersionEntity.Table);
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE {table}");
        }
        await Refuses(async () => { await cold.TakeAsync(0, "unversioned", lease); }, "version marker table is missing");
        if (assertOwnedRefusal is not null) await assertOwnedRefusal("version marker table is missing");
        Check.That(known.Same(await Snapshot()), "an unversioned database is left untouched");
        return;

        async Task CheckOwnedRefusalAsync(CommitBatch batch, string reason)
        {
            var before = await Snapshot();
            try { await Refuses(() => store.CommitAsync(batch).AsTask(), reason, "the owned SQLite commit"); }
            catch (StoreException error) when (error is { Failure: Failure.Unknown, InnerException: StoreFormatException refusal } &&
                refusal.Message.Contains(reason, StringComparison.Ordinal))
            {
                // After a failure the store reads the fence again and meets the same format refusal.
                Console.WriteLine($"ok the owned SQLite commit refused with {reason}");
            }
            Check.That(before.Same(await Snapshot()), "the refused owned commit changes nothing");
        }

        async Task<Ownership> Snapshot()
        {
            await using var db = create();
            var fences = await db.Partitions.OrderBy(row => row.Id)
                .Select(row => new Fence(row.Id, row.Owner, row.Epoch, row.Position)).ToArrayAsync();
            var nodes = await db.Nodes.OrderBy(row => row.Id)
                .Select(row => new Node(row.Id, row.SeenAt, row.LeaseUntil)).ToArrayAsync();
            return new(fences, nodes);
        }
    }

    internal static StoreFormat[] IncompatibleFormats()
    {
        var current = StoreFormat.Current;
        return [current with { StoreSchema = current.StoreSchema - 1 }, current with { StoreSchema = current.StoreSchema + 1 },
            current with { MessageProtocol = current.MessageProtocol - 1 }, current with { MessageProtocol = current.MessageProtocol + 1 },
            current with { JournalCodec = current.JournalCodec - 1 }, current with { JournalCodec = current.JournalCodec + 1 }];
    }

    internal static async Task SetFormatAsync(Func<EngineDb> create, StoreFormat format)
    {
        await using var db = create();
        var row = await db.StoreVersions.SingleAsync();
        row.StoreSchema = format.StoreSchema;
        row.MessageProtocol = format.MessageProtocol;
        row.JournalCodec = format.JournalCodec;
        await db.SaveChangesAsync();
    }

    internal static async Task Refuses(Func<Task> action, string reason, string operation = "operation")
    {
        try { await action(); }
        catch (StoreFormatException error) when (error.Message.Contains(reason, StringComparison.Ordinal))
        {
            Check.That(true, $"{operation} refused with {reason}");
            return;
        }
        throw new InvalidOperationException($"Expected {operation} to refuse with {reason}.");
    }

    private sealed record Fence(int Id, string? Owner, long Epoch, long Position);
    private sealed record Node(string Id, long SeenAt, long LeaseUntil);
    private sealed record Ownership(Fence[] Fences, Node[] Nodes)
    {
        internal bool Same(Ownership after) => Fences.SequenceEqual(after.Fences) && Nodes.SequenceEqual(after.Nodes);
    }
}
