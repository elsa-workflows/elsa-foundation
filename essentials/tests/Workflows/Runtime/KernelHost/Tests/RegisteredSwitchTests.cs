using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;
using Switch = Elsa.Activities.Switch.Activities.Switch;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegisteredSwitchTests
{
    [Fact]
    public void The_registered_switch_does_not_expose_the_retired_runtime_callbacks()
    {
        Assert.False(typeof(IRuntimeStructuralActivity).IsAssignableFrom(typeof(Switch)));
        Assert.False(typeof(IRuntimeActivityChildCompletionHandler).IsAssignableFrom(typeof(Switch)));
        Assert.False(typeof(IRuntimeStructureInputConsumer).IsAssignableFrom(typeof(Switch)));
    }

    [Theory]
    [InlineData("first", "last")]
    [InlineData("last", "first")]
    public async Task A_reopened_registered_switch_keeps_its_ordered_selection_and_does_not_reschedule_a_body(string first, string last)
    {
        var node = Node("switch", "Elsa.Switch",
            [VariableRead("Case:a:Condition", "enabled"),
             Literal("Case:b:Condition", true, "Boolean"),
             VariableRead("Case:c:Condition", "enabled")],
            Structure(Switch.StructureKind, new
            {
                mode = "MatchAny",
                cases = new[]
                {
                    new { match = "First", conditionInputKey = "Case:a:Condition", activity = (string?)"change-then-wait" },
                    new { match = "Empty", conditionInputKey = "Case:b:Condition", activity = (string?)null },
                    new { match = "Last", conditionInputKey = "Case:c:Condition", activity = (string?)"last" }
                }
            }, Switch.StructureSchemaVersion),
            [Slot(Switch.CaseSlotName("First"), Sequence("change-then-wait", Set("change", "enabled", Literal("value", false, "Boolean")), Wait("first"))),
             Slot(Switch.CaseSlotName("Last"), Wait("last"))], version: "4.2.0");

        var observer = Node("observer", "Tests.ObserveOutcomes", descriptorType: Activities.ActivityRegistry.CatalogConsumer,
            slots: [Slot("Steps", node)]);
        var executable = ExecutableOf("switch-reopen", "switch-reopen", observer, Variable("enabled", "enabled", true, "Boolean"));
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        using var services = RegisteredParallelTests.Host.BuildServices();
        var registry = services.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.IsType<Activities.ActivityRegistration>(registry.Find("Elsa.Switch", "4.2.0"));
        Assert.Equal(Activities.ActivityKind.Composite, registration.Descriptor.Kind);
        Assert.Null(registration.Unavailable);

        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.HostedComposite), workflow.Nodes["switch"].Type);
        Native.NativeExecutionModel Reopen() => new(new Native.WorkflowRegistry(), new FixtureNativeOptions
        {
            ResolveWorkflow = (id, cancellationToken) => NativeExecutableMapper.MapStoredAsync(store, registry, id, cancellationToken),
            HostedComposites = new InstalledComposites(services.GetRequiredService<IServiceScopeFactory>())
        });

        var waiting = await NativeTurn.StartAsync(Reopen(), workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Equal(["event:first", "event:last"], waiting.Native.Waits.Values.Select(wait => wait.Key).Order(StringComparer.Ordinal));
        var selection = Assert.Single(waiting.Native.Frames.Values, frame => frame.Node == "switch");
        Assert.Equal(["First", "Empty", "Last"], selection.State!["state"]!["names"]!.AsArray().Select(value => value!.GetValue<string>()));
        Assert.Single(Completions(waiting, "change"));

        var partial = await waiting.DeliverAsync(Reopen(), Resume(first), Resume(first));
        Assert.Equal(Contract.ActorStatus.Running, partial.Status);
        Assert.Equal("event:" + last, Assert.Single(partial.Native.Waits).Value.Key);
        Assert.Empty(Completions(partial, "switch"));
        Assert.Empty(Completions(partial, "change"));

        var finished = await partial.DeliverAsync(Reopen(), Resume(first), Resume(last), Resume(last));
        Assert.Equal(waiting.Instance.Ref, finished.Instance.Ref);
        Assert.Equal(waiting.Instance.ExecutableSelection, finished.Instance.ExecutableSelection);
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Equal("First|Empty|Last", finished.Native.Results["observer"]!["selection"]!.GetValue<string>());
        Assert.Single(Completions(finished, "switch"));
        Assert.Empty(Completions(finished, "change"));
        Assert.Empty(finished.Native.Waits);
        Assert.Empty(finished.Native.Frames);
    }

    private static ExecutableNode Wait(string key) => Node(key, Types.Event, [Literal("EventName", key, "String")]);

    private static Contract.Message Resume(string key) =>
        new("resume-" + key, Native.NativeKinds.Resume, JsonSerializer.Serialize(new Native.ResumeStimulus(key, null)));

    private static IEnumerable<JsonElement> Completions(NativeTurn turn, string node) =>
        turn.Recorded.Where(item => item.ValueKind == JsonValueKind.String && item.GetString() is { } value &&
            value.StartsWith("c:", StringComparison.Ordinal) && value.EndsWith(":" + node, StringComparison.Ordinal));
}
