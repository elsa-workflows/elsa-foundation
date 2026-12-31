using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Elsa.Workflows.Engine.Core.WorkloadClasses;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    // The partitions of ordinary work, and of the classes with number 1 and 2.
    private static readonly Range OrdinaryWork = ..1024, FirstClass = 1024..1088, SecondClass = 1088..1152;

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true, 4)]
    [InlineData(false, 1)]
    public async Task A_workload_class_keeps_its_workflows_apart_and_a_host_without_classes_finishes_them(bool atomicAdmission, int owners)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        using var outcomes = new ClassOutcomes();
        await using var host = await OneNodeHost.StartAsync(atomicAdmission ? "classes_atomic" : "classes_leased", atomicAdmission,
            [Delayed("interactive"), Delayed("nightly")], token, owners,
            configureHosting: hosting => hosting.WorkloadClasses = new Dictionary<string, WorkloadClasses.WorkloadClassSettings>
            {
                ["batch"] = new() { Number = 2, Workflows = ["nightly"] }
            });

        var ordinary = await ExecuteAsync(host, "interactive", token);
        var nightly = await ExecuteAsync(host, "nightly", token);

        await AssertPartitionAsync(host, ordinary, OrdinaryWork, token);
        await AssertPartitionAsync(host, nightly, SecondClass, token);
        await host.WaitForEndAsync(nightly, token);
        Assert.Equal(1, outcomes.Finished("batch"));

        var left = await ExecuteAsync(host, "nightly", token);
        await AssertPartitionAsync(host, left, SecondClass, token);
        await host.RestartAsync(hosting => hosting.WorkloadClasses = null, token);

        await host.WaitForEndAsync(left, token);
        await AssertPartitionAsync(host, await ExecuteAsync(host, "nightly", token), OrdinaryWork, token);

        static WorkflowExecutable Delayed(string id) =>
            ExecutableOf(id, id, Sequence("sequence", Node("delay", Types.Delay, [Literal("Duration", "00:00:01", "TimeSpan")])));
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_workload_class_takes_the_starts_of_a_source_and_leaves_those_by_name()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("classes_source", atomicAdmission: true,
            [ExecutableOf("ordinary", "ordinary", Sequence("sequence"))], token, owners: 4, configureHosting: hosting => hosting.WorkloadClasses = new Dictionary<string, WorkloadClasses.WorkloadClassSettings>
            {
                ["scheduled"] = new() { Sources = ["Elsa.Cron"] }
            });
        await host.PublishAsync(ExecutableOf("report", "report", Sequence("sequence", Node("trigger", "Elsa.Cron", [Literal("Expression", "* * * * * *", "String")]))), token);

        var byName = await ExecuteAsync(host, "report", token);
        await AssertPartitionAsync(host, byName, OrdinaryWork, token);

        int[] partitions;
        do
        {
            await Task.Delay(50, token);
            partitions = await host.QueryAsync(engine => engine.RootBirthRows().Where(birth => birth.Reference != byName)
                .Join(engine.InstanceRows(), birth => new { Id = birth.Actor, birth.Partition }, instance => new { instance.Id, instance.Partition },
                    (_, instance) => instance).Where(instance => instance.TerminalRevision != null).Select(instance => instance.Partition).ToArrayAsync(token));
        } while (partitions.Length < 2);
        Assert.All(partitions, partition => Assert.InRange(partition, FirstClass.Start.Value, FirstClass.End.Value - 1));
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task An_application_can_name_the_workload_class_itself()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var classifier = new RecordingClassifier();
        await using var host = await OneNodeHost.StartAsync("classes_own_rule", atomicAdmission: true,
            [ExecutableOf("small", "small", Sequence("sequence")), ExecutableOf("odd", "odd", Sequence("sequence")), ExecutableOf("large", "large", Sequence("sequence"))],
            token, owners: 4, configureServices: services => services.AddSingleton<IWorkloadClassifier>(classifier),
            configureHosting: hosting => hosting.WorkloadClasses = new Dictionary<string, WorkloadClasses.WorkloadClassSettings>
            {
                ["Batch"] = new() { Workflows = ["small"] }
            });

        await AssertPartitionAsync(host, await ExecuteAsync(host, "small", token), OrdinaryWork, token);
        await AssertPartitionAsync(host, await ExecuteAsync(host, "odd", token), OrdinaryWork, token);
        await AssertPartitionAsync(host, await ExecuteAsync(host, "large", token), FirstClass, token);
        Assert.Contains(new WorkloadStart("large", TriggerType: null), classifier.Asked);
    }

    private static async Task<string> ExecuteAsync(OneNodeHost host, string executable, CancellationToken token)
    {
        using var response = await host.SendAsync(HttpMethod.Post, $"/runtime/workflows/executables/{executable}/execute", token);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
        return Assert.IsType<string>((await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token))!.WorkflowExecutionId);
    }

    private static async Task AssertPartitionAsync(OneNodeHost host, string reference, Range expected, CancellationToken token)
    {
        int? partition;
        while ((partition = await host.QueryAsync(engine => InstancesOf(engine, [reference]).Select(instance => (int?)instance.Partition).SingleOrDefaultAsync(token))) is null)
            await Task.Delay(20, token);
        Assert.InRange(partition.Value, expected.Start.Value, expected.End.Value - 1);
    }

    private sealed class RecordingClassifier : IWorkloadClassifier
    {
        internal System.Collections.Concurrent.ConcurrentQueue<WorkloadStart> Asked { get; } = [];

        public string? Classify(WorkloadStart start)
        {
            Asked.Enqueue(start);
            return start.DefinitionId switch { "large" => "batch", "odd" => "unknown", _ => null };
        }
    }

    /// <summary>Reads how many workflows of a class this process finished since it was made.</summary>
    private sealed class ClassOutcomes : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Dictionary<string, long> _finished = [];

        internal ClassOutcomes()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name == "elsa.engine.instance.outcomes") listener.EnableMeasurementEvents(instrument);
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                var named = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value as string);
                if (named["outcome"] == "finished" && named.GetValueOrDefault("workload_class") is { } name) _finished[name] = value;
            });
            _listener.Start();
            _before = Read();
        }

        private readonly Dictionary<string, long> _before;

        internal long Finished(string name) => Read().GetValueOrDefault(name) - _before.GetValueOrDefault(name);

        private Dictionary<string, long> Read()
        {
            _listener.RecordObservableInstruments();
            return new(_finished);
        }

        public void Dispose() => _listener.Dispose();
    }
}
