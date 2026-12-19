using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.TestSupport;

internal static class PrototypeWaitingActivityShapes
{
    internal static IReadOnlyDictionary<string, Type> Types { get; } = new Dictionary<string, Type>(StringComparer.Ordinal)
    {
        ["Elsa.Event"] = typeof(Native.Event),
        ["Elsa.PublishEvent"] = typeof(Native.PublishEvent),
        ["Elsa.Delay"] = typeof(Native.Delay),
        ["Elsa.DispatchWorkflow"] = typeof(Native.DispatchWorkflow),
        ["Elsa.Timer"] = typeof(Native.Timer),
        ["Elsa.Cron"] = typeof(Native.Cron)
    };

    private static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.Web);
    private static readonly IReadOnlyDictionary<Type, PrototypeActivityShape> Shapes = Build();

    internal static PrototypeActivityShape? Find(Type type) => Shapes.GetValueOrDefault(type);

    private static Dictionary<Type, PrototypeActivityShape> Build()
    {
        var shapes = new Dictionary<Type, PrototypeActivityShape>();
        PrototypeActivityShape Add(Type type)
        {
            var shape = new PrototypeActivityShape(type);
            shapes.Add(type, shape);
            return shape;
        }

        foreach (var (type, member) in new[] { (typeof(Native.Timer), "interval"), (typeof(Native.Cron), "expression") })
        {
            var shape = Add(type);
            shape.AbsentDefaults.Add(new("DesignerResult", _ => true, JsonValue.Create(true)));
            shape.Results["$result"] = new("");
            shape.Results["Result"] = new(member);
        }

        var @event = Add(typeof(Native.Event));
        // Start new workflows is fixed at publish on the old core: a literal boolean. Event's old default, true, is Native's.
        @event.Rules[Native.NativeStartTriggers.Input] = StartsWorkflows(true);
        // CorrelationId and ExpiresAt pass by name: Native's Event narrows its wait and checks the deadline (spec 1259).
        @event.Results["Result"] = new("EventName");
        @event.Results["Payload"] = new("Payload");

        // CorrelationId and IsLocalEvent pass by name (spec 1259).
        Add(typeof(Native.PublishEvent));

        Add(typeof(Native.Delay)).Rules["Duration"] = new InputRule.Literal("Milliseconds", Milliseconds, "a literal time span such as 00:00:05",
            "Use a literal duration.");

        var dispatch = Add(typeof(Native.DispatchWorkflow));
        dispatch.BindTestChild = BindDispatchTestChild;
        // The definition id as given: the host resolves it to the artifact it serves when the child starts
        // (NativeExecutionOptions.ServedWorkflow).
        dispatch.Rules["WorkflowDefinitionId"] = new InputRule.Pass("Workflow");
        dispatch.Rules["Inputs"] = new InputRule.Pass("Input");
        // Spec 1245 FR-028: the input is gone. A workflow published before that may still carry it. Literal true is
        // what this host does anyway, so it runs, and so does literal false on a dispatch that does not wait (the
        // mapper sees that). Anything else is refused with what the author can do, because the designer no longer
        // shows the input to clear it there.
        dispatch.Rules["CancelChildOnParentCancellation"] = new InputRule.Unmodelled(value => value is JsonValue literal &&
            literal.GetValueKind() == JsonValueKind.True,
            "Dispatch Workflow no longer has Cancel child on parent cancellation, and a child that a workflow waits for is always cancelled with it",
            "Import the Elsa 3 workflow again, or remove CancelChildOnParentCancellation from this activity in the workflow's JSON and publish it again.",
            AcceptsDetachedCancellation);
        // The correlation id passes by name: Native's Dispatch reads it as the designer's activity does.
        // The designer's outputs (spec 1245 FR-004), which Native's result names alike.
        dispatch.Results["Output"] = new(nameof(Native.DispatchResult.Output));
        dispatch.Results["Status"] = new(nameof(Native.DispatchResult.Status));
        dispatch.Results["ChildWorkflowExecutionId"] = new(nameof(Native.DispatchResult.ChildWorkflowExecutionId));

        return shapes;
    }

    private static Native.TestRunChildSelection? BindDispatchTestChild(ExecutableNode source,
        IEnumerable<WorkflowExecutableDependency> dependencies, bool requireTestRunChildren)
    {
        var child = ReadTestRunChild(source, dependencies);
        if (requireTestRunChildren && (child is null || source.InputBindings.GetValueOrDefault("WaitForCompletion") is not
                { Source: RuntimeInputBindingSource.Literal, LiteralValue.ValueKind: JsonValueKind.True }))
            throw NativeMappingRefusedException.Activity(source.ExecutableNodeId,
                "A Test Run can dispatch only an exactly pinned child with Wait for completion enabled.");
        return child;
    }

    // Spec 1245 FR-028: an old explicit false cancel policy is inert for a detached dispatch.
    // A redacted literal is not evidence that the workflow does not wait.
    private static bool AcceptsDetachedCancellation(ExecutableNode source, RuntimeInputBinding binding) =>
        binding is { Source: RuntimeInputBindingSource.Literal, LiteralValue.ValueKind: JsonValueKind.False } &&
        source.InputBindings.GetValueOrDefault("WaitForCompletion") is null or
            { Source: RuntimeInputBindingSource.Literal, Literal.Presence: ValuePresence.Absent or ValuePresence.ExplicitNull } or
            { Source: RuntimeInputBindingSource.Literal, LiteralValue.ValueKind: JsonValueKind.False or JsonValueKind.Null };

    private static Native.TestRunChildSelection? ReadTestRunChild(ExecutableNode source,
        IEnumerable<WorkflowExecutableDependency> dependencies)
    {
        if (dependencies.Take(2).ToArray() is not [var dependency] ||
            !source.Metadata.TryGetValue("Elsa.DispatchWorkflow.PinnedTarget", out var metadata) ||
            source.InputBindings.GetValueOrDefault("WorkflowDefinitionId") is not
                { Source: RuntimeInputBindingSource.Literal, LiteralValue: { ValueKind: JsonValueKind.String } definition })
            return null;
        try
        {
            using var document = JsonDocument.Parse(metadata);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("executable", out var pin) ||
                pin.Deserialize<WorkflowExecutableIdentity>(PayloadOptions) is not { } identity ||
                !document.RootElement.TryGetProperty("source", out var sourcePin) ||
                sourcePin.Deserialize<WorkflowExecutableSourceProvenance>(PayloadOptions) is not { } provenance ||
                provenance.DefinitionId != definition.GetString()?.Trim() ||
                identity.ArtifactId != dependency.ArtifactId || identity.ArtifactHash != dependency.ArtifactHash)
                return null;
            var selection = JsonSerializer.Serialize(identity);
            return NativeExecutableMapper.ReadMaterialSelection(selection, dependency.ArtifactId) is null ? null :
                new(dependency.ArtifactId, provenance.DefinitionId, selection);
        }
        catch (JsonException) { return null; }
    }

    // A literal boolean; a literal null is the old default.
    private static InputRule StartsWorkflows(bool fallback) => new InputRule.Literal(Native.NativeStartTriggers.Input,
        value => value switch
        {
            null => JsonValue.Create(fallback),
            JsonValue v when v.GetValueKind() is JsonValueKind.True or JsonValueKind.False => JsonValue.Create(v.GetValueKind() == JsonValueKind.True),
            _ => null,
        }, "a literal on or off", "Set Start new workflows on or off.");

    // Publishing writes a time span as System.Text.Json does, [-][d.]hh:mm:ss[.fffffff]; anything else is refused.
    private static JsonNode? Milliseconds(JsonNode? value)
    {
        if (value is not JsonValue v || !v.TryGetValue<string>(out var text) || !text.Contains(':', StringComparison.Ordinal) ||
            !TimeSpan.TryParseExact(text, "c", CultureInfo.InvariantCulture, out var span) || span < TimeSpan.Zero)
            return null;
        return JsonValue.Create((long)span.TotalMilliseconds);
    }
}
