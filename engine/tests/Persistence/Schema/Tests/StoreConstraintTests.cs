using static Elsa.Actors.Persistence.EntityFrameworkCore.Testing.ConstraintRows;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>
/// Every database accepts and refuses the same rows, except that SQL Server can't check that a cursor lies within its children. The model
/// states its constraints and index filters once, and SQL Server and MySQL get a translation of them.
/// </summary>
[Collection(nameof(TestServers))]
public sealed class StoreConstraintTests(TestServers servers)
{
    private static readonly string Digest = new('d', 64);

    // New rows each time: a saved one keeps the number its database gave it.
    private static (string Rule, object[] Accepted, object[] Refused)[] Rules =>
    [
        ("a tenant has only a-z, 0-9 and hyphens", [Run("acme-1")], [Run("Acme")]),
        ("a tenant has no space at the end", [Run("acme-2")], [Run("acme-2 ")]),
        ("a tenant has at most 64 characters", [Run(new('t', 64))], [Run(new('t', 65))]),
        ("a tenant is not empty", [Run("a")], [Run("")]),
        ("text is measured in bytes", [Transfer("a", new('é', 128))], [Transfer("b", new('é', 129))]),
        ("text is measured with its spaces", [Transfer("c", " ")], [Transfer("d", "")]),
        ("a digest has 64 characters", [Transfer("e", "event")], [Transfer("f", "event", new('d', 63))]),
        ("a boolean implies another column", [Response("a", present: true, [1])], [Response("b", present: false, [1])]),
        ("a binary value has an exact length", [Policy("p", 32)], [Policy("q", 33)]),
        ("two columns are set together", [Dispatch("a", "actor", "wait")], [Dispatch("b", "actor", null)]),
        ("jobs hold at least one entry", [Cascade("a", """{"Entries":[{}]}""")], [Cascade("b", """{"Entries":[]}""")]),
        ("jobs are an array", [Cascade("e", null)], [Cascade("f", """{"Entries":"x"}""")]),
        ("children are an array", [Cascade("c", null)], [Cascade("d", null, "{}")]),
        ("an operation has one receipt", [Publication("a", 1), Publication("b", null)], [Publication("c", 2)]),
        ("a journal has one entry for a sequence", [Entry(1, null), Entry(2, null), Entry(3, 9)], [Entry(4, 9)]),
        ("a run has no two slots alike", [Job(1, null), Job(2, null), Job(3, 1)], [Job(4, 1)]),
        ("a finished job has no slot", [Finished(5, null)], [Finished(6, 2)]),
        ("keys tell capitals apart", [Slot("Order"), Slot("order")], [Slot("order")])
    ];

    [SkippableTheory]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    public async Task Every_database_enforces_the_same_rules(string provider)
    {
        var database = await CreateStoreAsync(provider);
        var broken = new List<string>();
        foreach (var (rule, accepted, refused) in Rules)
        {
            foreach (var row in accepted)
                if (await AddAsync(database, row) is { } error) broken.Add($"{rule}: {error}");
            foreach (var row in refused)
                if (await AddAsync(database, row) is null) broken.Add($"{rule}: accepted {row.GetType().Name}");
        }

        Assert.True(broken.Count == 0, string.Join('\n', broken));
    }

    /// <summary>SQLite has one writer, so its store numbers the messages itself.</summary>
    [SkippableTheory]
    [InlineData("PostgreSql")]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    public async Task A_server_numbers_the_messages(string provider)
    {
        var database = await CreateStoreAsync(provider);
        await using var context = TestMigrations.Open(provider, database.ConnectionString);

        var numbers = new List<long>();
        foreach (var id in new[] { "first", "second" })
        {
            numbers.Add(await AddMessageAsync(context, id));
        }

        Assert.True(numbers[0] > 0 && numbers[1] > numbers[0], string.Join(", ", numbers));
    }

    private async Task<TestDatabase> CreateStoreAsync(string provider)
    {
        var database = await servers.CreateAsync(provider);
        await using var context = TestMigrations.Open(provider, database.ConnectionString, typeof(EngineDbContext).Assembly);
        await EfDatabaseMigrator.ApplyAsync(context, EfRelationalProviderBinding.ExpectedProviderName(provider));
        return database;
    }

    private static async Task<string?> AddAsync(TestDatabase database, object row)
    {
        await using var context = TestMigrations.Open(database.Provider, database.ConnectionString);
        context.Add(row);
        try
        {
            await context.SaveChangesAsync();
            return null;
        }
        catch (DbUpdateException exception)
        {
            return exception.InnerException!.Message;
        }
    }

    private static AuthoredEventTransferEntity Transfer(string id, string name, string? fingerprint = null) =>
        new() { Occurrence = id.PadLeft(64, '0'), EventName = name, CommittedAt = 1, Fingerprint = fingerprint ?? Digest };

    private static RootResponseEntity Response(string reference, bool present, byte[] payload) =>
        new() { Reference = reference, ResponseKey = Digest, Present = present, Payload = payload };

    private static EventDispatchEntity Dispatch(string id, string? actor, string? wait, bool live = false) =>
        new() { Occurrence = id, Ticket = id, LiveThroughActor = actor, LiveThroughWait = wait, LiveComplete = live };

    private static EventPublicationEntity Publication(string id, long? receiptUntil) =>
        new() { Tenant = "t", Key = "k", Operation = "o", Incarnation = id, Occurrence = id, ReceiptUntil = receiptUntil };

    private static EventStartSlotEntity Slot(string name) => new() { Tenant = "t", Slot = name, Revision = 1 };
}
