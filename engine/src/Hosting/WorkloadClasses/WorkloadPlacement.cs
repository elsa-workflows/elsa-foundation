using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using Elsa.Workflows.Engine.Core.WorkloadClasses;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Durable;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Hosting.WorkloadClasses;

/// <summary>Gives each workload class of a host a partition group of the engine store, and each start the group of its class.</summary>
internal sealed class WorkloadPlacement
{
    private sealed record Rule(IWorkloadClassifier Classifier, WorkflowRegistry Workflows, ILogger Logger);

    private readonly string _tenant;
    private readonly Dictionary<string, int> _numbers;
    private readonly ConcurrentDictionary<string, bool> _unknown = new(StringComparer.OrdinalIgnoreCase);
    private Rule? _rule;

    /// <param name="tenant">The tenant whose workflows have classes. The test runs of the shell belong to another one, and are ordinary work.</param>
    internal WorkloadPlacement(IDictionary<string, WorkloadClassSettings> classes, string tenant)
    {
        if (!classes.Keys.All(JobPool.IsName))
            throw new InvalidOperationException("The name of a workload class has 1 to 64 letters, digits, dashes and underscores.");
        if (classes.Values.Any(settings => settings.Number is < 1 or > PartitionGroup.HighestNumber || settings.Workers is < 0 or > MostWorkers) ||
            classes.Values.DistinctBy(settings => settings.Number).Count() != classes.Count)
            throw new InvalidOperationException($"Give each workload class its own Number from 1 to {PartitionGroup.HighestNumber}, and 0 to {MostWorkers} Workers.");
        _tenant = tenant;
        _numbers = classes.ToDictionary(named => named.Key, named => named.Value.Number, StringComparer.OrdinalIgnoreCase);
        Groups = [.. classes.Select(named => new PartitionGroup(named.Value.Number, named.Key, named.Value.Workers))];
    }

    private const int MostWorkers = 4;

    internal IReadOnlyList<PartitionGroup> Groups { get; }

    /// <summary>Sets who names the class of a start. The store is created before the shell's services are, so it can't have them from the start.</summary>
    internal void Use(IWorkloadClassifier classifier, WorkflowRegistry workflows, ILogger logger) => _rule = new(classifier, workflows, logger);

    /// <summary>The partition group of the start's class, or 0 for ordinary work.</summary>
    internal int GroupOf(string tenant, StartSpec start)
    {
        if (tenant != _tenant || WorkflowActor.DescribeStart(start.Model, start.Definition) is not { } workflow) return 0;
        var (classifier, workflows, logger) = _rule ?? throw new InvalidOperationException("The shell has not chosen a workload classifier yet.");
        if (classifier.Classify(new(workflow.Definition, TriggerTypeOf(workflows, workflow.Workflow, start.Input))) is not { } name) return 0;
        if (_numbers.TryGetValue(name, out var number)) return number;
        if (_unknown.TryAdd(name, true))
            logger.LogWarning("The workload classifier named the class {WorkloadClass}, which this host does not have under WorkloadClasses. " +
                "Its workflows run as ordinary work.", name);
        return 0;
    }

    private static string? TriggerTypeOf(WorkflowRegistry workflows, string executable, string? input) =>
        input is not null && workflows.TryGet(executable, out var workflow) && TriggerNodeOf(input) is { } id &&
        workflow.Nodes.TryGetValue(id, out var trigger) ? trigger.DeclaredActivityType ?? trigger.Hosted?.Activity : null;

    // Keeps nothing else of the start, because the input of a workflow can be large.
    private static string? TriggerNodeOf(string start)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(start));
        try
        {
            var reader = new Utf8JsonReader(buffer.AsSpan(0, Encoding.UTF8.GetBytes(start, buffer)));
            reader.Read();
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isNode = reader.ValueTextEquals(nameof(NativeStart.TriggerNode));
                reader.Read();
                if (isNode) return reader.GetString();
                reader.Skip();
            }
            return null;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
