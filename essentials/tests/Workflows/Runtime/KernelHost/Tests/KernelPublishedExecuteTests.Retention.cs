using System.Diagnostics;
using Elsa.Workflows.Runtime.KernelHosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed partial class KernelPublishedExecuteTests
{
    // The store starts runs faster than 100 a second, so a node that deletes fewer never catches up.
    [SkippableFact]
    public async Task PostgreSql_node_deletes_ended_runs_as_fast_as_they_were_started_once_their_deletion_is_confirmed()
    {
        const int runs = 1_000;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("retention", atomicAdmission: true,
            [ExecutableOf("retained", "retained", Sequence("sequence"))], token, owners: 4);
        await StartRunsAsync(200);

        // More runs than a host deletes unasked: it quotes them and waits.
        await host.RestartAsync(hosting => hosting.FinishedRetentionSeconds = 1, token);
        KernelRetentionStatus quote;
        while ((quote = Retention()).State == "evaluating") await Task.Delay(20, token);
        Assert.Equal(("confirmation-required", 200L), (quote.State, quote.AffectedRuns));

        // Runs end while a manager reads the quote. The receipt confirms the retention windows, so it still counts.
        await StartRunsAsync(runs - 200);
        await host.RestartAsync(hosting => (hosting.FinishedRetentionSeconds, hosting.RetentionConfirmation) = (1, quote.Confirmation), token);
        var started = Stopwatch.GetTimestamp();
        string left;
        while ((left = await host.ReadAsync($"""SELECT count(*)::text AS "Value" FROM "FoundationActorList" """, token)) != "0")
        {
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(5), $"{left} of {runs} runs left after 5 seconds. Retention: {Retention()}.");
            await Task.Delay(50, token);
        }

        KernelRetentionStatus Retention() => host.Services.GetRequiredService<KernelRetentionActivation>().Status;

        async Task StartRunsAsync(int count)
        {
            await Parallel.ForAsync(0, count, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = token },
                async (_, stop) => await host.StartRunAsync(stop));
            while (await host.ReadAsync($"""SELECT count(*)::text AS "Value" FROM "FoundationActorList" WHERE "EndedAt" IS NULL""", token) != "0")
                await Task.Delay(20, token);
            // The retention window.
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
    }
}
