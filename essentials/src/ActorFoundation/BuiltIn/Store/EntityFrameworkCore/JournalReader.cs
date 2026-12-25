using System.Runtime.InteropServices;
using System.Text.Json;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using StoredPartition = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Kernel.EntityFramework;

/// <summary>Reads the journal of a workflow. Each row holds the entries of one commit, which are numbered through the whole journal.</summary>
internal sealed class JournalReader(StoreSnapshot snapshot, SnapshotWorkflow workflow)
{
    private const int MaxEntryBytes = 256 * 1024;
    private const int MaxPageBytes = 1024 * 1024;

    private IQueryable<JournalEntryEntity> Rows { get; } = snapshot.Engine.Set<JournalEntryEntity>()
        .Where(row => row.Partition == workflow.Partition && row.Actor == workflow.Id);

    /// <summary>The commits from <paramref name="position"/>, that position included. It may belong to a commit of another workflow.</summary>
    internal async Task<RootJournalPage> ReadPageAsync(long position, int limit, CancellationToken token)
    {
        var start = position == 0 ? 0 : await FindStartAsync(position, token);
        var rows = await Rows.Where(row => row.LastSequence >= start && row.Position >= position).OrderBy(row => row.LastSequence).Take(limit)
            .Select(row => new RootJournalEntry(row.Position, row.Revision, row.Entries)).ToArrayAsync(token);
        var head = await snapshot.Engine.Set<StoredPartition>().Where(row => row.Id == workflow.Partition).Select(row => row.Position).SingleAsync(token);
        var cancelled = workflow.Status == InstanceStatus.Cancelled;
        return new(rows, new(workflow.Revision, head, cancelled ? workflow.TerminalRevision : null, cancelled ? workflow.TerminalAt : null), snapshot.Now);
    }

    // Only the sequence has an index within one workflow. A reader usually continues from a commit of the workflow, or from after its last one,
    // so that the second query seldom passes more than one row. The sum keeps a database from sorting all earlier rows of the partition instead.
    private async Task<long> FindStartAsync(long position, CancellationToken token) =>
        await Rows.Where(row => row.Position == position).Select(row => row.LastSequence).SingleOrDefaultAsync(token) ??
        await Rows.Where(row => row.Position + 0 < position).OrderByDescending(row => row.LastSequence).Select(row => row.LastSequence).FirstOrDefaultAsync(token) ?? 0;

    /// <summary>The first and the last entry that the journal still has. Null when it has none.</summary>
    internal async Task<JournalBounds?> ReadBoundsAsync(CancellationToken token)
    {
        var first = await Rows.OrderBy(row => row.LastSequence).Select(row => new { row.FirstSequence, row.Revision }).FirstOrDefaultAsync(token);
        if (first is null) return null;
        var last = await Rows.OrderByDescending(row => row.LastSequence).Select(row => new { row.LastSequence, row.RecordedAt }).FirstAsync(token);
        return new(first.FirstSequence!.Value, first.Revision, last.LastSequence!.Value, last.RecordedAt!.Value);
    }

    /// <summary>The entries after <paramref name="after"/>, up to <paramref name="requestedUpper"/> or the last one.</summary>
    internal async Task<ActorSequencedJournalPage> ReadEntriesAsync(long after, long? requestedUpper, int limit, CancellationToken token)
    {
        var bounds = await ReadBoundsAsync(token);
        var latest = bounds?.Last ?? 0;
        var upper = requestedUpper ?? latest;
        if (upper > latest || after > upper)
            throw new ArgumentException("The requested journal range is no longer retained.", nameof(requestedUpper));
        var recordedAt = upper == latest ? bounds?.LastRecordedAt
            : upper == 0 ? null
            : await Rows.Where(row => row.LastSequence >= upper).OrderBy(row => row.LastSequence).Select(row => row.RecordedAt).FirstAsync(token);

        var items = upper == after ? [] : await ReadEntriesAsync(after, Math.Min(upper, after + limit), token);
        return new(items, bounds?.First ?? 0, upper, items.Count == 0 ? after : items[^1].Sequence, recordedAt,
            bounds?.FirstRevision == workflow.FirstRevision && workflow.History == Durable.History.Full, snapshot.Now);
    }

    private async Task<List<SequencedJournalEntry>> ReadEntriesAsync(long after, long through, CancellationToken token)
    {
        // A commit has at least one entry, so this reads no more commits than the page can hold entries.
        var commits = await Rows.Where(row => row.LastSequence > after).OrderBy(row => row.LastSequence).Take((int)(through - after))
            .Select(row => new Commit(row.Position, row.Revision, row.FirstSequence!.Value, row.LastSequence!.Value, row.EntryBytes!.Value, row.RecordedAt!.Value))
            .ToListAsync(token);
        // The page ends before the first commit that no longer fits in it.
        var budget = (long)MaxPageBytes;
        commits = commits.TakeWhile(commit => commit.First <= through && (budget -= commit.IsReadable ? commit.Bytes : 0) >= 0).ToList();
        var positions = commits.Where(commit => commit.IsReadable).Select(commit => commit.Position).ToArray();
        // Only the key of the table is compared. With the workflow in the comparison too, SQLite reads its whole journal.
        var bodies = await snapshot.Engine.Set<JournalEntryEntity>().Where(row => row.Partition == workflow.Partition && positions.Contains(row.Position))
            .ToDictionaryAsync(row => row.Position, row => row.Entries, token);

        var items = new List<SequencedJournalEntry>();
        var last = after;
        foreach (var commit in commits)
        {
            if (commit.First > last + 1 || items.Count > 0 && commit.First != last + 1)
                throw new StoreFormatException("The numbers in the journal have a gap.");
            var entries = commit.IsReadable ? Split(bodies[commit.Position], commit) : null;
            for (var sequence = last + 1; sequence <= Math.Min(commit.Last, through); sequence++)
            {
                var ordinal = (int)(sequence - commit.First);
                items.Add(new(sequence, commit.Revision, ordinal, entries?[ordinal], commit.RecordedAt));
                last = sequence;
            }
        }
        return items.Count > 0 ? items : throw new StoreFormatException("The journal lacks entries that it has numbers for.");
    }

    /// <summary>The entries of a commit. An entry that is too large to return is null.</summary>
    private static string?[] Split(string stored, Commit commit)
    {
        using var document = JsonDocument.Parse(stored);
        var root = document.RootElement;
        string?[] entries = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0
            ? [.. root.EnumerateArray().Select(entry => commit.Bytes <= MaxEntryBytes || JsonMarshal.GetRawUtf8Value(entry).Length <= MaxEntryBytes ? entry.GetRawText() : null)]
            : [stored];
        return entries.Length == commit.Last - commit.First + 1 ? entries
            : throw new StoreFormatException("A commit in the journal holds another number of entries than it has numbers for.");
    }

    private sealed record Commit(long Position, long Revision, long First, long Last, long Bytes, long RecordedAt)
    {
        /// <summary>Whether the page can return its entries. Otherwise they only take their places in it, and their content is not read.</summary>
        internal bool IsReadable => Bytes <= (First < Last ? MaxPageBytes : MaxEntryBytes);
    }
}

/// <summary>The numbers of the first and the last entry of a journal, and when the last one was recorded.</summary>
internal sealed record JournalBounds(long First, long FirstRevision, long Last, long LastRecordedAt);
