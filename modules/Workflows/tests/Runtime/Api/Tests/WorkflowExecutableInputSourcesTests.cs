using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Xunit;

namespace Elsa.Workflows.Runtime.Api.Tests;

public sealed class WorkflowExecutableInputSourcesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Authors do not mark every sensitive input themselves, so the compiled policy decides what is shown.</summary>
    [Fact]
    public async Task Authored_inputs_are_redacted_where_the_compiled_policy_hides_them_or_is_missing()
    {
        var executables = new InMemoryWorkflowExecutableStore();
        var references = new InMemoryWorkflowExecutableSourceReferenceStore(executables, TimeProvider.System);
        var node = new ExecutableNode("node", "node", "test", "1", "consumer", JsonSerializer.SerializeToElement(new { }),
            new Dictionary<string, RuntimeInputBinding>
            {
                ["Text"] = Literal("Text", ValueProtectionPolicy.InstanceInline),
                ["Note"] = Literal("Note", new(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true))
            },
            new Dictionary<string, string>());
        var executable = new WorkflowExecutable(new("artifact", "definition", "version", "1", "hash"), node,
            Now, new Dictionary<string, string>(), IncidentStrategyBuiltIns.FaultReference);
        await executables.SaveAsync(executable);
        await references.SaveAsync(new WorkflowExecutableSourceReference("source", "artifact", "WorkflowDefinitionVersion", "authoring", "1",
            "definition", "version", "1", Now, Now, WorkflowExecutableReferenceScope.Published)
        {
            AuthoredInputs = [Authored("Text"), Authored("Note"), Authored("Unknown")]
        });

        var sources = await new WorkflowExecutableInspector(executables, references, new NoRetention(), TimeProvider.System)
            .GetInputSourcesAsync("artifact", "source");

        Assert.Equal(
            [("Text", "allowed", "value"), ("Note", "redacted", null), ("Unknown", "redacted", null)],
            sources!.AuthoredInputs.Select(input => (input.InputKey, input.AccessState, input.Value?.GetString())));
    }

    private static WorkflowExecutableAuthoredInputRecord Authored(string key) =>
        new("node", key, "Literal", JsonSerializer.SerializeToElement("value"));

    private static RuntimeInputBinding Literal(string key, ValueProtectionPolicy policy)
    {
        var type = new ValueTypeDescriptor("String");
        return new(key, type, policy, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement("value"), policy));
    }

    private sealed class NoRetention : IWorkflowExecutableRetentionReader
    {
        public ValueTask<IReadOnlyDictionary<string, int>> CountRunsAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());

        public ValueTask<bool> IsPinnedAsync(WorkflowExecutableSourceReference source, CancellationToken cancellationToken) => ValueTask.FromResult(false);
    }
}
