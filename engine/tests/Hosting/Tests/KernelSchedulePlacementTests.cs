using Elsa.Workflows.Engine.Serving;
using Elsa.Activities;
using Elsa.Activities.Primitives;
using Elsa.Activities.Scheduling;
using Elsa.Activities.Sequence;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class KernelSchedulePlacementTests
{
    [Theory]
    [InlineData(Types.Timer, "Interval", "PT10S")]
    [InlineData("Elsa.Cron", "Expression", "*/30 * * * * *")]
    public void Recurrence_preflight_identifies_the_exact_blocking_composite(string type, string input, string expression)
    {
        var collection = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(collection);
        new ActivitiesSequenceFeature().ConfigureServices(collection);
        new WorkflowsRuntimeScheduleCalculationFeature().ConfigureServices(collection);
        new KernelActivitiesSchedulingFeature().ConfigureServices(collection);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(collection);
        using var services = collection.BuildServiceProvider();
        var indexes = services.GetKeyedServices<ITriggerIndex>(TriggerReach.Recurrence).ToArray();
        var serving = new KernelServing(null, null, [], indexes);
        var extractor = new KernelTriggerBindingExtractor(serving, services.GetRequiredService<IServiceScopeFactory>());
        var trigger = Node("recurring-trigger", type, [Literal(input, expression, "String")]);
        var preparation = WriteLine("first", Literal("text", "preparation", "String"));
        var invalid = ExecutableOf("invalid", "definition", Sequence("outer", Sequence("inner", preparation, trigger)));

        var refused = Assert.Throws<WorkflowTriggerPreflightException>(() => extractor.Extract(invalid));
        Assert.Equal(WorkflowTriggerPreflightException.PlacementFacet, refused.Facet);
        Assert.Equal("recurring-trigger", refused.ExecutableNodeId);
        Assert.Equal("inner", refused.CompositeNodeId);
        Assert.Equal(type, refused.ActivityType);
        Assert.Contains("cannot start this workflow", refused.Message, StringComparison.Ordinal);
        Assert.Contains("workflow's start path", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Use Delay", refused.Message, StringComparison.Ordinal);
        using var scope = services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<IActivityRegistry>();
        Assert.Empty(serving.SchedulesOf(NativeExecutableMapper.Map(invalid, KernelHostCapabilities.All, definition: null, activityRegistry: registry)));

        var valid = ExecutableOf("valid", "definition", Sequence("outer", Sequence("inner", trigger, preparation)));
        Assert.Empty(extractor.Extract(valid));
        Assert.Empty(serving.Slots);
    }
}
