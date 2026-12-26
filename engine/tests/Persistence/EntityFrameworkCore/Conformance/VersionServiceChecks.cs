using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

internal static class VersionServiceChecks
{
    internal static async Task Run(Func<KernelDb> create, IKernelStore store)
    {
        const string actor = "0/versioned-actor";
        var journal = new JournalRow(0, 1, actor, 1, "[]");
        await using (var db = create())
        {
            var partition = await db.Partitions.SingleAsync(row => row.Id == 0);
            partition.Position = 1;
            db.Journal.Add(new JournalEntity
            {
                Partition = journal.Partition, Position = journal.Position, Actor = journal.Instance,
                Revision = journal.Revision, Entries = journal.Entries
            });
            db.Messages.Add(new MessageEntity { Id = "retained", Target = actor, Kind = "input", Payload = "retained input", Done = true, KeepUntil = 1 });
            db.Events.Add(new EventEntity { Id = "expired", Key = "updates", Payload = "retained event", KeepUntil = 1 });
            await db.SaveChangesAsync();
        }

        var original = await ReadServiceRowsAsync();
        (string Operation, Func<Task> Call)[] services =
        [
            ("partition journal", () => store.ReadJournalAsync(0, 0, 8).AsTask()),
            ("sweep", () => store.SweepAsync().AsTask())
        ];
        foreach (var unsupported in VersionTakeChecks.IncompatibleFormats())
        {
            await VersionTakeChecks.SetFormatAsync(create, unsupported);
            foreach (var (operation, call) in services)
                await VersionTakeChecks.Refuses(call, $"Stored {unsupported}.", operation);
            await CheckUnchangedAsync(unsupported);
        }

        await VersionTakeChecks.SetFormatAsync(create, StoreFormat.Plain);
        Check((await store.ReadJournalAsync(0, 0, 8)).SequenceEqual([journal]), "a supported service reads the committed journal");
        await store.SweepAsync();
        await using var verified = create();
        Check(!await verified.Messages.AnyAsync() && !await verified.Events.AnyAsync(),
            "a supported sweeper removes expired retained data");

        async Task CheckUnchangedAsync(StoreFormat unsupported)
        {
            await using var db = create();
            Check(await ReadServiceRowsAsync() == original && (await db.StoreVersions.SingleAsync()).Format == unsupported,
                $"refused services preserve the journal, retained data and marker for {unsupported}");
        }

        async Task<ServiceRows> ReadServiceRowsAsync()
        {
            await using var db = create();
            return new(
                Json.Write(await db.Journal.AsNoTracking().OrderBy(row => row.Partition).ThenBy(row => row.Position).ToArrayAsync()),
                Json.Write(await db.Messages.AsNoTracking().OrderBy(row => row.Seq).ToArrayAsync()),
                Json.Write(await db.Events.AsNoTracking().OrderBy(row => row.Key).ThenBy(row => row.Id).ToArrayAsync()));
        }
    }

    private sealed record ServiceRows(string Journal, string Messages, string Events);

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
        Console.WriteLine($"ok {message}");
    }
}
