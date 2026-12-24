using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6280, as decided there: a step that reads an output its reusable activity declares and did not write gets null when
/// the output's type accepts null, and faults when it does not. The reusable activity itself completes either way.
/// </summary>
public sealed class UnwrittenOutputKernelTests
{
    [Theory]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    [InlineData("DateTimeOffset")]
    public async Task Reading_an_unwritten_output_whose_type_rejects_null_faults_the_reading_step(string type)
    {
        var turn = await RunAsync(Producer(type), SetOutput("read", "read", Result("value", "producer", "extra")));

        Assert.True(turn.Status == Contract.ActorStatus.Faulted, $"The run finished with {turn.Output?.ToJsonString()}.");
        // The producer committed its result; the step that reads the output is the one that faults, and the fault names it.
        Assert.True(turn.Native.Results.ContainsKey("producer"), turn.Output?.ToJsonString());
        Assert.Contains("extra", turn.Output?["Message"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("String")]
    [InlineData("Object")]
    public async Task Reading_an_unwritten_output_whose_type_accepts_null_reads_null(string type)
    {
        var turn = await RunAsync(Producer(type), SetOutput("read", "read", Result("value", "producer", "extra")));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.True(turn.Output!.AsObject().TryGetPropertyValue("read", out var read));
        Assert.Null(read);
    }

    /// <summary>Control: a written value reads as written, the type's default among them.</summary>
    [Theory]
    [InlineData("Int32", "17")]
    [InlineData("Int32", "0")]
    [InlineData("Boolean", "false")]
    public async Task Reading_a_written_output_reads_its_value(string type, string value)
    {
        var turn = await RunAsync(Producer(type, JsonNode.Parse(value)), SetOutput("read", "read", Result("value", "producer", "extra")));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(value, turn.Output!["read"]?.ToJsonString());
    }

    /// <summary>Control: an output nobody reads faults nothing.</summary>
    [Fact]
    public async Task An_unwritten_output_that_no_step_reads_faults_nothing()
    {
        var turn = await RunAsync(Producer("Int32"), SetOutput("read", "read", Literal("value", 1, "Int32")));

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
    }

    private static Task<NativeTurn> RunAsync(ExecutableNode producer, ExecutableNode reader) =>
        NativeTurn.StartAsync(MapPrototype(Executable(Sequence("root", producer, reader))),
            new FixtureNativeOptions { ValidateGraphOutput = MappedRunTests.GraphOutputOptions().ValidateGraphOutput });

    /// <summary>A placed reusable activity with one optional output <c>extra</c>, mapped to a value when one is given.</summary>
    private static ExecutableNode Producer(string type, JsonNode? written = null)
    {
        var descriptor = new
        {
            definitionId = "producer-def", definitionVersionId = "producer-v1", version = "1", templateHash = "sha256:producer", entryNodeId = "body",
            outputs = new[] { new { referenceKey = "extra", type = new { alias = type }, storageDriverKey = "json" } },
            outputMappings = written is null ? [] : new[] { new { outputReferenceKey = "extra", source = new { syntax = "Literal", value = written } } },
            outcomeMappings = new[] { new { sourceOutcomeName = "Done", boundaryOutcomeName = "Done" } },
        };
        return Node("producer", "Acme.Producer", slots: [Slot("activity-graph", Sequence("body", WriteLine("write", Literal("text", "ran"))))],
            descriptorType: "elsa.graph-activity", descriptor: descriptor);
    }
}
