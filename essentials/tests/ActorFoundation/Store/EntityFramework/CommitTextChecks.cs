using System.Data.Common;
using System.Text.RegularExpressions;
using Kernel.Durable;
using Kernel.Runtime;
using Kernel.Sim;
using Kernel.Store.Conformance;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kernel.Ef.Conformance;

/// <summary>
/// The owned commit's statement texts over a fixed workload. An engine that compiles a statement per distinct text (SQL
/// Server) pays for every new text, so the text of a commit must depend only on the batch's shape, never on its values.
/// The workload runs ten-activity workflows one after another, so every commit after the first of a run has the same
/// shape; it prints how many owned commit commands ran, how many distinct texts they had and how many of those ran once.
/// <c>--max-distinct N</c> fails the check when there are more than N distinct texts.
/// </summary>
internal static class CommitTextChecks
{
    // An owned commit command fences: it updates the position of a partition row (both quotings).
    private static readonly Regex Owned = new("""UPDATE ["`]Partitions["`].*["`]Position["`] =|UPDATE p SET ["`]Position["`]""",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    public static async Task<int> RunAsync(EfProvider provider, string[] options)
    {
        var runs = 40;
        int? maximum = null;
        for (var i = 0; i < options.Length - 1; i++)
        {
            if (options[i] == "--runs") runs = int.Parse(options[i + 1], System.Globalization.CultureInfo.InvariantCulture);
            if (options[i] == "--max-distinct") maximum = int.Parse(options[i + 1], System.Globalization.CultureInfo.InvariantCulture);
        }
        var texts = new Texts();
        await using var provided = await provider.CreateAsync(2, new StoreSetup(), [texts]);
        var store = provided.Store;
        var owner = new Worker("owner", 0, store, new WorkflowInstance(Stress.Models()),
            new WorkerOptions { Lease = TimeSpan.FromHours(1), Partitions = 2 });
        await new DurableHost([owner]).ActivateAsync(owner.Partition);
        await owner.PollAsync();
        texts.Reset();
        var n = 0;
        foreach (var mode in new[] { Sequence.Durable, Sequence.Balanced })
            for (var run = 0; run < runs; run++)
            {
                owner.Post(new Message($"m{++n}", InstanceRef.In(0, $"{mode}{n}"), Kinds.Start, Start: Sequence.Spec(10, mode)), fresh: true);
                await Cost.Drain(owner, poll: false);
            }
        var counted = texts.Read();
        var distinct = counted.Count;
        var once = counted.Count(pair => pair.Value == 1);
        Console.WriteLine($"{provider.Name}: {runs} durable and {runs} balanced ten-activity runs: {counted.Values.Sum()} owned commit commands, " +
            $"{distinct} distinct texts, {once} of them used once");
        if (maximum is { } most && distinct > most)
        {
            Console.WriteLine($"FAIL more than {most} distinct owned commit texts");
            return 1;
        }
        return 0;
    }

    private sealed class Texts : DbCommandInterceptor
    {
        private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);

        public void Reset() { lock (_seen) _seen.Clear(); }
        public Dictionary<string, int> Read() { lock (_seen) return new(_seen, StringComparer.Ordinal); }

        private void Count(DbCommand command)
        {
            if (!Owned.IsMatch(command.CommandText)) return;
            lock (_seen) _seen[command.CommandText] = _seen.GetValueOrDefault(command.CommandText) + 1;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }
    }
}
