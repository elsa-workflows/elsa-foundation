using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.TestSupport.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// #6280: a step that reads an output its reusable activity declares and did not write gets null, whatever the output's
/// type, because every authored member accepts null (ADR 0045 section 2).
/// </summary>
public sealed class UnwrittenOutputKernelTests
{
    [Theory]
    [InlineData("Int32")]
    [InlineData("Boolean")]
    [InlineData("DateTimeOffset")]
    [InlineData("String")]
    [InlineData("Object")]
    public async Task Reading_an_unwritten_output_reads_null_whatever_its_type(string type)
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

    private static Task<NativeTurn> RunAsync(ExecutableNode producer, ExecutableNode reader) =>
        NativeTurn.StartAsync(MapShipped(Executable(Sequence("root", producer, reader))),
            new FixtureNativeOptions { ValidateGraphOutput = MappedRunTests.GraphOutputOptions().ValidateGraphOutput });

    /// <summary>A placed reusable activity with one optional output <c>extra</c>, mapped to a value when one is given.</summary>
    private static ExecutableNode Producer(string type, JsonNode? written = null)
    {
        var descriptor = new
        {
            definitionId = "producer-def", definitionVersionId = "producer-v1", version = "1", templateHash = "sha256:producer", entryNodeId = "body",
            outputs = new[] { new { referenceKey = "extra", type = new { alias = type }, storageDriverKey = WellKnownRuntimeDurableValueStorageDrivers.Json } },
            outputMappings = written is null ? [] : new[] { new { outputReferenceKey = "extra", source = new { syntax = "Literal", value = written } } },
            outcomeMappings = new[] { new { sourceOutcomeName = "Done", boundaryOutcomeName = "Done" } },
        };
        return Node("producer", "Acme.Producer", slots: [Slot("activity-graph", Sequence("body", WriteLine("write", Literal("text", "ran"))))],
            descriptorType: "elsa.graph-activity", descriptor: descriptor);
    }
}
