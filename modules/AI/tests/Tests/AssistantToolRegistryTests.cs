using Elsa.AI.Core;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Tools;

namespace Elsa.AI.Tests;

/// <summary>
/// Issue #414 item 6: duplicate tool names were silently dropped (first-registered won), inconsistent
/// with the loud failure on invalid names. Registration now fails fast, naming the offenders.
/// </summary>
public sealed class AssistantToolRegistryTests
{
    [Fact]
    public async Task Distinct_tool_names_register_without_error()
    {
        var registry = new DefaultAssistantToolRegistry(new AssistantTestToolsPublisher(new EchoTool(), new ApplyChangeTool()));

        Assert.Equal(2, (await registry.ListAsync()).Count);
    }

    [Fact]
    public async Task Case_insensitive_duplicate_tool_names_fail_fast_and_name_the_offender()
    {
        // The lookup comparer is OrdinalIgnoreCase, so names differing only by case are duplicates too.
        var ex = await Assert.ThrowsAsync<AssistantContributionException>(() =>
            new DefaultAssistantToolRegistry(new AssistantTestToolsPublisher(new EchoTool(), new UpperEchoTool())).ListAsync());

        Assert.Contains("Duplicate assistant tool name", ex.Message);
    }

    // Same descriptor name as EchoTool but upper-cased, to prove the guard is case-insensitive.
    private sealed class UpperEchoTool : IAssistantTool
    {
        public AssistantToolDescriptor Descriptor { get; } = new(
            DeterministicAssistantProvider.ReadOnlyToolName.ToUpperInvariant(),
            "Echo",
            "Echoes the provided text.",
            AssistantToolMutability.ReadOnly,
            AssistantRisk.ReadOnly,
            "{}",
            [],
            []) { ModuleId = "test.module" };

        public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
            => Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(AssistantTestToolHelpers.Preparation(invocation, Descriptor)));

        public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
            => Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true, "echo")));
    }
}
