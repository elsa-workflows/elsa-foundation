using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>What the engine's tables hold for a run, found by the reference that Execute answered.</summary>
public sealed partial class EnginePublishedExecuteTests
{
    private sealed record StoredRun(long Revision, int HistoryRows, int Messages);

    private static async Task<StoredRun> ReadStoredRunAsync(EngineDbContext engine, string reference, CancellationToken token) => new(
        (await InstancesOf(engine, [reference]).AsNoTracking().SingleAsync(token)).Revision,
        await HistoryOf(engine, [reference]).CountAsync(token),
        await MessagesOf(engine, [reference]).CountAsync(token));

    private static IQueryable<InstanceEntity> InstancesOf(EngineDbContext engine, string[] references) =>
        from birth in engine.Set<RootBirthEntity>()
        join instance in engine.Set<InstanceEntity>().AsNoTracking() on new { Id = birth.Actor, birth.Partition } equals new { instance.Id, instance.Partition }
        where references.Contains(birth.Reference)
        select instance;

    private static IQueryable<JournalEntryEntity> HistoryOf(EngineDbContext engine, string[] references) =>
        from birth in engine.Set<RootBirthEntity>()
        join entry in engine.Set<JournalEntryEntity>().AsNoTracking() on new { birth.Actor, birth.Partition } equals new { entry.Actor, entry.Partition }
        where references.Contains(birth.Reference)
        select entry;

    private static IQueryable<MessageEntity> MessagesOf(EngineDbContext engine, string[] references) =>
        from birth in engine.Set<RootBirthEntity>()
        join message in engine.Set<MessageEntity>().AsNoTracking() on new { birth.Actor, birth.Partition } equals new { Actor = message.Target, message.Partition }
        where references.Contains(birth.Reference)
        select message;

    private static IQueryable<PartitionEntity> PartitionOf(EngineDbContext engine, string reference) =>
        from birth in engine.Set<RootBirthEntity>()
        join partition in engine.Set<PartitionEntity>().AsNoTracking() on birth.Partition equals partition.Id
        where birth.Reference == reference
        select partition;

    /// <summary>Every run waited for one timer: it has two history rows and revision 2, and no timer is left.</summary>
    private static async Task AssertTimersAppliedOnceAsync(EngineDbContext engine, string[] references, CancellationToken token)
    {
        Assert.Equal(references.Length, await InstancesOf(engine, references).CountAsync(instance => instance.Revision == 2, token));
        Assert.Equal(references.Length * 2, await HistoryOf(engine, references).CountAsync(token));
        Assert.False(await MessagesOf(engine, references).AnyAsync(token));
    }

    /// <summary>
    /// One transaction wrote everything the runs have, and it wrote no pin: the activation's protection row covers them (#6350).
    /// Only PostgreSQL shows which transaction wrote a row.
    /// </summary>
    private static async Task AssertWrittenInOneTransactionAsync(RuntimeDbContext runtime, string[] references, CancellationToken token)
    {
        if (ServerTestDatabase.Provider != "PostgreSql") return;
        Assert.Empty(await runtime.Database.SqlQuery<string>($"""
            SELECT birth."Reference" AS "Value" FROM "elsa_engine_root" birth
            WHERE birth."Reference" = ANY({references}) AND (
                EXISTS (SELECT 1 FROM "elsa_engine_start_receipt" receipt
                    WHERE receipt."Reference" = birth."Reference" AND receipt."Tenant" = birth."Tenant" AND receipt.xmin <> birth.xmin) OR
                EXISTS (SELECT 1 FROM "elsa_engine_actor" instance
                    WHERE instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition" AND instance.xmin <> birth.xmin) OR
                EXISTS (SELECT 1 FROM "elsa_engine_journal" history
                    WHERE history."Actor" = birth."Actor" AND history."Partition" = birth."Partition" AND history.xmin <> birth.xmin) OR
                EXISTS (SELECT 1 FROM "elsa_engine_message" timer
                    WHERE timer."Target" = birth."Actor" AND timer."Partition" = birth."Partition" AND timer.xmin <> birth.xmin) OR
                EXISTS (SELECT 1 FROM elsa_runtime_executable_pin pin WHERE pin.xmin = birth.xmin))
            """).ToListAsync(token));
    }
}
