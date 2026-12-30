using Elsa.Actors.Admissions;
using Elsa.Actors.Core;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>One parked actor with a long history among many finished ones.</summary>
public static class HistoryFixture
{
    public const int Rows = 20_000;
    public const int Limit = 10;
    // The page of the inbox starts after this number, halfway.
    private const int Page = 2 * Rows;
    public const string Tenant = "tenant";
    public const string Actor = "0/long";
    public static readonly string Reference = new('A', 64);

    public static async Task CheckPagesAsync(Func<ActorDb> open, Func<string, int, Func<Task<int>>, Task> costsAsync, CancellationToken token)
    {
        var reads = new ActorReadStore(ct => StoreSnapshot.OpenActorSnapshotAsync(open, ct));
        var middle = new ActorListBookmark(Rows / 2, Copy(Rows / 2));
        await costsAsync("the run list by reference", Limit, async () =>
            (await reads.ListActorsAsync(Tenant, new(), middle, Limit, token)).Items.Count);
        await costsAsync("the run list from a time, oldest first", Limit, async () =>
            (await reads.ListActorsAsync(Tenant, new(From: 1, Order: ActorListOrder.OldestFirst), middle, Limit, token)).Items.Count);
        await costsAsync("the run list until a time, newest first", Limit, async () =>
            (await reads.ListActorsAsync(Tenant, new(To: Rows, Order: ActorListOrder.NewestFirst), middle, Limit, token)).Items.Count);

        await costsAsync("the inbox", Limit, async () => (await reads.ReadInboxAsync(Tenant, Reference, Page, Limit, token)).Rows.Count);
        await costsAsync("the kept inbox", Limit, async () =>
            (await reads.ReadParkInboxAsync(Tenant, Reference, Page, Limit, token))!.Rows.Count);

        // A reader goes on from the last commit that it saw, or from after the last one.
        foreach (var (position, expected) in new[] { (0, Limit), (Rows, Limit), (2 * Rows - 1, 1), (2 * Rows + 1, 0) })
            await costsAsync($"the journal from position {position}", expected, async () =>
                (await reads.ReadJournalAsync(Tenant, Reference, position, Limit, token)).Rows.Count);
        // Each commit holds two entries.
        foreach (var after in new[] { 0, Rows })
            await costsAsync($"the journal after entry {after}", Limit, async () =>
                (await reads.ReadSequencedJournalAsync(Tenant, Reference, after, null, Limit, token))!.Items.Count);
        await costsAsync("the journal up to an entry in the middle", Limit, async () =>
            (await reads.ReadSequencedJournalAsync(Tenant, Reference, Rows / 2, Rows, Limit, token))!.Items.Count);
    }

    private static string Copy(int number) => $"copy-{100_000 + number}";

    public delegate Task CopyRows(Type entityType, string template, params (string Column, string Value)[] changes);

    /// <summary>Seeds the actor tables alongside any projections the host staged in the same context.</summary>
    public static async Task WriteAsync(ActorDb db, DbContext engine, string model, CopyRows copyAsync, CancellationToken token)
    {
        var header = DurableKeyJson.Write(new EfStore.RootHeader(model, "", "", [], false));
        var type = EngineDialect.For(db).ToDocument(DurableKeyJson.Write(model));
        engine.AddRange(Instance(Actor, Reference), Instance("0/copy", "copy"), Birth(Actor, Reference), Birth("0/copy", "copy"),
            new ActorListItemEntity { Tenant = Tenant, Reference = "copy", Status = (int)InstanceStatus.Finished, Type = type, Labels = "[]", EndedAt = 1, TerminalRevision = 1 },
            new StoredMessage { Id = "unread", InboxScope = InboxKey.OccurrenceScope, Target = Actor, Kind = "message", Seq = 5 * Rows },
            new StoredMessage
            {
                Id = "kept", InboxScope = InboxKey.OccurrenceScope, Target = Actor, Kind = "message", Seq = 1, Done = true, KeptBy = (short)ParkKeepReason.Consumed
            },
            new JournalEntryEntity { Actor = Actor, Entries = "[1,2]", EntryBytes = 5, RecordedAt = 1, FirstSequence = 1, LastSequence = 2 });
        // Only the messages that the check reads need a header. They stand in the middle of the others.
        engine.AddRange(Enumerable.Range(1, Limit).Select(number => new StoredMessage
        {
            Id = $"{Reference}/{FoundationRootCreator.OperationDigest($"message-{number}")}/{Guid.NewGuid():N}", InboxScope = InboxKey.OccurrenceScope, Target = Actor, Kind = "message",
            Seq = Page + number, Start = RootAdmissionWire.EncodeDirect($"message-{number}", 1, "message", null, due: null, held: false).Header
        }));
        await engine.SaveChangesAsync(token);

        await copyAsync(typeof(StoredActor), "\"Reference\" = 'copy'", ("Id", "'0/copy-' || (100000 + i)"), ("Reference", "'copy-' || (100000 + i)"));
        await copyAsync(typeof(RootBirthEntity), "\"Reference\" = 'copy'", ("Actor", "'0/copy-' || (100000 + i)"), ("Reference", "'copy-' || (100000 + i)"));
        await copyAsync(typeof(ActorListItemEntity), "\"Reference\" = 'copy'", ("Reference", "'copy-' || (100000 + i)"), ("SortAt", "i"));
        var around = $" + CASE WHEN 4 * i < {Page} THEN 0 ELSE {Limit + 1} END";
        await copyAsync(typeof(StoredMessage), "\"Id\" = 'unread'", ("Id", "'unread-' || i"), ("Seq", "4 * i" + around));
        await copyAsync(typeof(StoredMessage), "\"Id\" = 'kept'", ("Id", "'kept-' || i"), ("Seq", "4 * i + 1" + around), ("KeptBy", "i % 2"));
        // A database may rightly read a whole table when one actor has most of its rows.
        for (var others = 5; others < 10; others++)
            await copyAsync(typeof(StoredMessage), "\"Id\" = 'unread'", ("Id", $"'other-{others}-' || i"), ("Target", "'0/copy'"), ("Seq", $"{others * Rows} + i"));
        await copyAsync(typeof(JournalEntryEntity), "\"Position\" = 0", ("Position", "2 * i"), ("FirstSequence", "2 * i + 1"), ("LastSequence", "2 * i + 2"));

        StoredActor Instance(string id, string reference)
        {
            var parked = reference == Reference;
            return new()
            {
                Id = id, Reference = reference, Tenant = Tenant, Model = model, Header = header, State = "null", StateVersion = 1, Revision = 1, WriteRevision = 1,
                Status = (int)(parked ? InstanceStatus.Faulted : InstanceStatus.Finished), History = (int)Elsa.Actors.Durable.History.Full,
                TerminalRevision = parked ? null : 1, TerminalAt = parked ? null : 1, ParkAt = parked ? 1 : null, ParkRevision = parked ? 1 : null
            };
        }

        static RootBirthEntity Birth(string id, string reference) => new() { Actor = id, Reference = reference, Tenant = Tenant, Creation = 1, FirstRevision = 1 };
    }

    public static async Task<FoundationReadCursor> OpenCursorAsync(ActorDb db, CancellationToken token) =>
        (await StoreIssuer.ReadAsync(db, token)).CreateReadCursor();

    public static System.Data.Common.DbCommand JournalCommand(ActorDb db, DbContext engine, string[] ids) =>
        EngineDialect.For(db).OfWorkflows<JournalEntryEntity>(engine, ids).CreateDbCommand();
}
