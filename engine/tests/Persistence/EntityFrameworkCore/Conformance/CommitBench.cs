using System.Data.Common;
using System.Diagnostics;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Elsa.Workflows.Engine.Simulation;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>
/// Client cost of the owned commit at a batch size: rounds of <c>--batch N</c> ten-activity Balanced (or, with
/// <c>--mode durable</c>, Durable: one commit per activity) workflows started
/// together on one partition and drained, so each flush commits up to N turns. Prints, per owned commit, the CPU time of
/// this process (the client: the database runs elsewhere), the wall time, the owned commands, and their parameters and
/// text length. <c>--rounds R</c> measured rounds after <c>--warmup W</c>. <c>--container NAME</c> also reads the database
/// container's CPU (cgroup v2 <c>cpu.stat</c> through <c>docker exec</c>) before and after the measured rounds.
/// </summary>
internal static class CommitBench
{
    public static async Task<int> RunAsync(EfProvider provider, string[] options)
    {
        int Option(string name, int fallback)
        {
            var at = Array.IndexOf(options, name);
            return at >= 0 && at + 1 < options.Length ? int.Parse(options[at + 1], System.Globalization.CultureInfo.InvariantCulture) : fallback;
        }
        var (batch, rounds, warmup) = (Option("--batch", 32), Option("--rounds", 40), Option("--warmup", 10));
        var m = Array.IndexOf(options, "--mode");
        var mode = m < 0 ? "balanced" : m + 1 < options.Length ? options[m + 1] : "";
        if (mode is not ("balanced" or "durable"))
        {
            Console.Error.WriteLine($"--mode must be balanced or durable, not '{mode}'");
            return 2;
        }
        var durable = mode == "durable";
        var at = Array.IndexOf(options, "--container");
        if (at >= 0 && (at + 1 >= options.Length || options[at + 1].StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("--container needs the database container's name");
            return 2;
        }
        var container = at >= 0 ? options[at + 1] : null;
        var commands = new Commands();
        await using var provided = await provider.CreateAsync(8, new StoreSetup(), [commands]);
        var owner = new Worker("owner", 0, provided.Store, new WorkflowInstance(Stress.Models()),
            new WorkerOptions { Lease = TimeSpan.FromHours(1), Partitions = 8, MaxBatch = batch });
        await new DurableHost([owner]).ActivateAsync(owner.Partition);
        await owner.PollAsync();
        var n = 0;
        async Task Round()
        {
            for (var i = 0; i < batch; i++)
                owner.Post(new Message($"m{++n}", InstanceRef.In(0, $"w{n}"), Kinds.Start, Start: Sequence.Spec(10, durable ? Sequence.Durable : Sequence.Balanced)), fresh: true);
            await Cost.Drain(owner, poll: false);
        }
        for (var i = 0; i < warmup; i++) await Round();
        commands.Reset();
        var database = container is null ? 0 : await DatabaseCpuAsync(container);
        var process = Process.GetCurrentProcess();
        var cpu = process.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        for (var i = 0; i < rounds; i++) await Round();
        clock.Stop();
        process.Refresh();
        var used = process.TotalProcessorTime - cpu;
        var databaseUsed = container is null ? 0 : await DatabaseCpuAsync(container) - database;
        var (count, parameters, text) = commands.Read();
        var commits = provided.Store is Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore ? count : 0;
        Console.WriteLine($"{provider.Name}: {mode}, batch {batch}, {rounds} rounds ({rounds * batch} workflows): {count} owned commands, " +
            $"{(double)parameters / Math.Max(1, count):F0} parameters and {(double)text / Math.Max(1, count) / 1024:F1} KiB of text per command; " +
            $"client CPU {used.TotalMilliseconds / Math.Max(1, commits):F2} ms and wall {clock.Elapsed.TotalMilliseconds / Math.Max(1, commits):F2} ms per command; " +
            $"client CPU {used.TotalMilliseconds / (rounds * batch):F3} ms per workflow" +
            (container is null ? "" : $"; database CPU {databaseUsed / 1000.0 / Math.Max(1, commits):F3} ms per command, {databaseUsed / 1000.0 / (rounds * batch):F3} ms per workflow"));
        return 0;
    }

    /// <summary>The container's CPU time so far in microseconds (cgroup v2).</summary>
    private static async Task<long> DatabaseCpuAsync(string container)
    {
        var start = new ProcessStartInfo("docker", ["exec", container, "cat", "/sys/fs/cgroup/cpu.stat"]) { RedirectStandardOutput = true };
        using var docker = Process.Start(start) ?? throw new InvalidOperationException("docker did not start");
        var output = await docker.StandardOutput.ReadToEndAsync();
        await docker.WaitForExitAsync();
        var line = output.Split('\n').First(l => l.StartsWith("usage_usec ", StringComparison.Ordinal));
        return long.Parse(line["usage_usec ".Length..], System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class Commands : DbCommandInterceptor
    {
        private long _count, _parameters, _text;

        public void Reset() { Interlocked.Exchange(ref _count, 0); Interlocked.Exchange(ref _parameters, 0); Interlocked.Exchange(ref _text, 0); }
        public (long Count, long Parameters, long Text) Read() => (Interlocked.Read(ref _count), Interlocked.Read(ref _parameters), Interlocked.Read(ref _text));

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("/* engine owned commit */", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _count);
                Interlocked.Add(ref _parameters, command.Parameters.Count);
                Interlocked.Add(ref _text, command.CommandText.Length);
            }
            return ValueTask.FromResult(result);
        }
    }
}
