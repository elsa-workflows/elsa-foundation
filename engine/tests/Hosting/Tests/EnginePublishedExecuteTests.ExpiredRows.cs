using System.Diagnostics;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task PostgreSql_node_deletes_the_rows_whose_window_has_passed_and_no_others()
    {
        const int expired = 2_500;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("expired_rows", atomicAdmission: true, [ExecutableOf("expired", "expired", Sequence("sequence"))],
            token, prepareStore: async engine =>
            {
                var tomorrow = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
                engine.Add(new RootBirthEntity { Reference = "run", Tenant = Scope.Value, Actor = "run", Creation = 1, Creator = "creator", FirstRevision = 1 });
                await engine.SaveChangesAsync(token);
                engine.Add(new MessageEntity { InboxScope = -4, Id = "kept", Target = "run", Kind = "event", KeepUntil = 1000, Done = true, KeptBy = 0 });
                foreach (var (id, until) in Enumerable.Range(1, expired).Select(n => ($"expired-{n}", 1000L)).Append(("current", tomorrow)))
                    engine.AddRange(
                        new MessageEntity { InboxScope = -4, Id = id, Target = "run", Kind = "event", KeepUntil = until, Done = true },
                        new StartReceiptEntity { Tenant = Scope.Value, Operation = id, Reference = "run", Until = until },
                        new DirectReceiptEntity { Reference = "run", Operation = id, Until = until },
                        new OperatorReceiptEntity { Tenant = Scope.Value, Operation = id, Reference = "run", Until = until });
                await engine.SaveChangesAsync(token);
            });

        var left = "";
        while (left != "current,kept starts:current sends:current commands:current")
        {
            Assert.False(token.IsCancellationRequested, "Rows left after the deadline: " + left[..Math.Min(left.Length, 500)]);
            await Task.Delay(50, CancellationToken.None);
            left = await host.QueryAsync(ReadLeftAsync);
        }

        static async Task<string> ReadLeftAsync(EngineDbContext engine) =>
            $"{await JoinAsync(engine.Set<MessageEntity>().Select(message => message.Id))} " +
            $"starts:{await JoinAsync(engine.Set<StartReceiptEntity>().Select(receipt => receipt.Operation))} " +
            $"sends:{await JoinAsync(engine.Set<DirectReceiptEntity>().Select(receipt => receipt.Operation))} " +
            $"commands:{await JoinAsync(engine.Set<OperatorReceiptEntity>().Select(receipt => receipt.Operation))}";

        static async Task<string> JoinAsync(IQueryable<string> ids) => string.Join(',', (await ids.ToListAsync()).Order(StringComparer.Ordinal));
    }

    // A store publishes about 900 events a second at 16 callers, and this asks for 1,600.
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task PostgreSql_node_deletes_expired_event_publications_faster_than_a_store_publishes_them()
    {
        const int expired = 20_000;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("expired_events", atomicAdmission: true, [ExecutableOf("expired", "expired", Sequence("sequence"))],
            token, prepareStore: engine =>
            {
                engine.AddRange(Enumerable.Range(1, expired).Select(n => new EventPublicationEntity
                {
                    Tenant = Scope.Value, Key = "event", Operation = $"operation-{n}", Incarnation = "incarnation", Occurrence = $"occurrence-{n}",
                    EventId = $"event-{n}", ReceiptUntil = 1000, CleanupAt = 1000
                }));
                return engine.SaveChangesAsync(token);
            });

        var started = Stopwatch.GetTimestamp();
        var left = await ReadLeftAsync();
        Assert.NotEqual(0, left);
        while (left != 0)
        {
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(12.5), $"{left} of {expired} publications left after 12.5 seconds.");
            await Task.Delay(50, token);
            left = await ReadLeftAsync();
        }

        Task<int> ReadLeftAsync() => host.QueryAsync(engine => engine.Set<EventPublicationEntity>().CountAsync(token));
    }
}
