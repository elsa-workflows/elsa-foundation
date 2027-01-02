using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.DispatchWorkflow.Runtime.Activities;
using Elsa.Activities.Graph.Runtime.Activities;
using Elsa.Activities.Graph.Tests;
using Elsa.Activities.If.Models;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Activities.Sequence;
using Elsa.Activities.Sequence.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using If = Elsa.Activities.If.Activities.If;
using Sequence = Elsa.Activities.Sequence.Activities.Sequence;

namespace Elsa.Workflows.Design.Composition.Tests;

internal static class Example
{
    public static TypeKeyActivityCatalog Catalog() => new TypeKeyActivityCatalog()
        .Add("sequence-v1", ActivityAttribute.KeyOf(typeof(Sequence)))
        .Add("if-v1", ActivityAttribute.KeyOf(typeof(If)))
        .Add("delay-v1", ActivityAttribute.KeyOf(typeof(Delay)))
        .Add("write-v1", ActivityAttribute.KeyOf(typeof(WriteLine)))
        .Add("dispatch-v1", ActivityAttribute.KeyOf(typeof(DispatchWorkflow)))
        .Add("complete-v1", ActivityAttribute.KeyOf(typeof(Complete)))
        .Add("custom-v1", "Partner.Review");

    public static CompositionCatalog WithSuspension(this CompositionCatalog catalog)
    {
        foreach (var type in new[] { typeof(Sequence), typeof(If), typeof(Delay), typeof(WriteLine), typeof(DispatchWorkflow) })
            catalog.Register(new(ActivityAttribute.KeyOf(type), "1.0.0"), type);
        return catalog;
    }

    private static readonly IActivityStructureHandler[] Handlers = CreateHandlers();

    public static IReadOnlyList<Occurrence>? Participating(Occurrence parent)
    {
        if (parent.Node.Structure is not { } structure) return [];
        if (parent.TypeKey is not ("Elsa.Sequence" or "Elsa.If")) return null;
        var handler = Handlers.SingleOrDefault(h => h.Kind == structure.Kind && h.SchemaVersion == structure.SchemaVersion);
        return (handler as IActivityExecutionProjection)?.ParticipatingChildren(parent);
    }

    public static IActivityStructureService Structures() => new DefaultActivityStructureService(Handlers);

    private static IActivityStructureHandler[] CreateHandlers()
    {
        var services = new ServiceCollection();
        new ActivitiesSequenceFeature().ConfigureServices(services);
        new ActivitiesControlFlowFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        return provider.GetServices<IActivityStructureHandler>().ToArray();
    }

    public static ActivityNode Leaf(string name, string version, params ArgumentState[] inputs) =>
        new(name, version, inputs, []);

    public static ArgumentState Input(string key, object value, string syntax = "Literal") =>
        new(key, ArgumentValue.FromClr(value, syntax), null, null, null, null);

    public static ActivityNode Steps(params ActivityNode[] children) =>
        new("steps", "sequence-v1", [], [], new ActivityNodeStructure(Sequence.StructureKind,
            Sequence.StructureSchemaVersion, JsonSerializer.SerializeToElement(
                new SequenceAuthoredStructure(children), JsonSerializerOptions.Web)));

    public static ActivityNode Branch(ActivityNode then, ActivityNode? otherwise = null, bool? condition = null) =>
        new("check", "if-v1", [condition.HasValue ? Input("Condition", condition.Value) : Input("Condition", "flag", "Input")],
            [], new ActivityNodeStructure(If.StructureKind, If.StructureSchemaVersion,
                JsonSerializer.SerializeToElement(new IfAuthoredStructure(then, otherwise), JsonSerializerOptions.Web)));

    internal sealed class Draft(ActivityNode root) : IWorkflowDefinitionDraft
    {
        public string Id => "draft";
        public string WorkflowDefinitionId => "workflow";
        public WorkflowDefinitionState State { get; } = new([], root, [], [], null);
        public DateTimeOffset CreatedAt => DateTimeOffset.UnixEpoch;
        public DateTimeOffset LastModifiedAt => DateTimeOffset.UnixEpoch;
    }
}
