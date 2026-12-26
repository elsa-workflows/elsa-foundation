using System.Diagnostics;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    // A sweep that deletes one page and then rests never catches up with a store that starts a hundred runs a second.
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task PostgreSql_node_deletes_a_backlog_in_one_sweep_once_its_deletion_is_confirmed()
    {
        const int runs = 1_000;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("retention", atomicAdmission: true,
            [ExecutableOf("retained", "retained", Sequence("sequence"))], token, owners: 4);
        await StartRunsAsync(200);

        // More runs than a host deletes unasked: it quotes them and waits.
        await host.RestartAsync(hosting => hosting.FinishedRetentionSeconds = 1, token);
        EngineRetentionStatus quote;
        while ((quote = Retention()).State == "evaluating") await Task.Delay(20, token);
        Assert.Equal(("confirmation-required", 200L), (quote.State, quote.AffectedRuns));

        // Runs end while a manager reads the quote. The receipt confirms the retention windows, so it still counts.
        await StartRunsAsync(runs - 200);
        await host.RestartAsync(hosting => (hosting.FinishedRetentionSeconds, hosting.RetentionConfirmation) = (1, quote.Confirmation), token);
        var started = Stopwatch.GetTimestamp();
        int left;
        while ((left = await host.QueryAsync(engine => engine.Set<ActorListItemEntity>().CountAsync(token))) != 0)
        {
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20), $"{left} of {runs} runs left after 20 seconds. Retention: {Retention()}.");
            await Task.Delay(50, token);
        }

        EngineRetentionStatus Retention() => host.Services.GetRequiredService<EngineRetentionActivation>().Status;

        async Task StartRunsAsync(int count)
        {
            await Parallel.ForAsync(0, count, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = token },
                async (_, stop) => await host.StartRunAsync(stop));
            while (await host.QueryAsync(engine => engine.Set<ActorListItemEntity>().AnyAsync(run => run.EndedAt == null, token)))
                await Task.Delay(20, token);
            // The retention window.
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
    }
}
