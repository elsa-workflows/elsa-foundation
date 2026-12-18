using Elsa.Activities;
using Elsa.Activities.Http;
using Elsa.Activities.Http.Activities;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Elsa.Workflows.Runtime.KernelHosting;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelHttpServedRequestTests
{
    [Fact]
    public async Task Replacing_host_owned_same_id_does_not_accept_old_binding()
    {
        using var services = ModuleServices();
        var index = services.GetRequiredService<ITriggerIndex>();
        var serving = new KernelServing(null, null, null, [index]);
        var old = Workflow("host-flow", "orders", 1_000);
        var replacement = Workflow("host-flow", "orders", 2_000);
        Assert.Null(old.ExecutableSelection);
        Assert.Null(replacement.ExecutableSelection);
        await serving.ServeHostWorkflowAsync(old);
        var (token, key) = Binding(serving, index, "host:host-flow");
        Assert.Same(old, serving.ResolveRequestStart(token, key)!.Value.Slot.Workflow);
        await serving.ServeHostWorkflowAsync(replacement);
        var (next, _) = Binding(serving, index, "host:host-flow");
        Assert.Equal(0, serving.Find("host:host-flow")!.Revision);
        Assert.NotEqual(token, next);
        var stale = serving.ResolveRequestStart(token, key);
        Assert.Same(replacement, serving.ResolveRequestStart(next, key)!.Value.Slot.Workflow);
        Assert.Null(stale);
        var keys = services.GetRequiredService<ActivityKeyRegistry>();
        // An unavailable runtime proves this lookup rejects the old request before accessing ingress.
        var events = new KernelWorkflowEvents(null!, default!, keys, serving);
        foreach (var asyncStart in new[] { false, true })
        {
            var reply = await events.RequestAsync(key, null, new("stale", DateTimeOffset.UtcNow.AddSeconds(5), ServedStart: token)
            {
                StartWithoutReply = asyncStart
            });
            Assert.Equal(EventReplyStatus.NoReceiver, reply.Status);
            Assert.Null(reply.RunId);
        }
    }

    [Fact]
    public void Same_revision_retarget_refuses_old_binding_and_unrelated_slot_preserves_binding()
    {
        using var services = ModuleServices();
        var index = services.GetRequiredService<ITriggerIndex>();
        var serving = new KernelServing(null, null, null, [index]);
        var old = Workflow("version-1", "orders", 1_000);
        var replacement = Workflow("version-2", "orders", 2_000);
        serving.Apply(serving.Plan("selected", new("selected", "orders", "default", "activation-1", old, 7)));
        var (token, key) = Binding(serving, index, "selected");
        Assert.Same(old, serving.ResolveRequestStart(token, key)!.Value.Slot.Workflow);
        serving.Apply(serving.Plan("unrelated", new("unrelated", "other", "default", "unrelated-1", Workflow("other-1", "other", 1_000), 7)));
        var (afterUnrelated, _) = Binding(serving, index, "selected");
        Assert.Equal(token, afterUnrelated);
        Assert.Same(old, serving.ResolveRequestStart(token, key)!.Value.Slot.Workflow);
        serving.Apply(serving.Plan("selected", new("selected", "orders", "default", "activation-2", replacement, 7)));
        var (afterRetarget, newKey) = Binding(serving, index, "selected");
        Assert.Equal(key, newKey);
        Assert.NotEqual(token, afterRetarget);
        Assert.Null(serving.ResolveRequestStart(token, key));
        Assert.Same(replacement, serving.ResolveRequestStart(afterRetarget, newKey)!.Value.Slot.Workflow);
    }

    [Fact]
    public async Task Revision_zero_host_slot_conflicts_with_a_new_route_on_the_same_key()
    {
        using var services = ModuleServices();
        var index = services.GetRequiredService<ITriggerIndex>();
        var serving = new KernelServing(null, null, null, [index]);
        var old = Workflow("host-flow", "orders", 1_000);
        await serving.ServeHostWorkflowAsync(old);
        var (token, key) = Binding(serving, index, "host:host-flow");
        var next = Workflow("publication", "orders", 2_000);

        Assert.Throws<ServedTriggerConflictException>(() =>
            serving.Plan("selected", new("selected", next.Definition, "default", "activation", next, 7)));

        Assert.Same(old, serving.ResolveRequestStart(token, key)!.Value.Slot.Workflow);
        Assert.Null(serving.Find("selected"));
    }

    internal static ServiceProvider ModuleServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new RuntimeTriggerCapabilities(true) { ServedRequestStarts = true, ServedRequestWaits = true });
        new KernelActivitiesHttpFeature().ConfigureServices(services);
        services.AddSingleton<ActivityKeyRegistry>();
        return services.BuildServiceProvider();
    }

    private static Native.Workflow Workflow(string id, string path, int timeoutMilliseconds)
    {
        var entry = new Native.Node("entry", typeof(Native.Finish)) { DeclaredActivityType = "Elsa.HttpEndpoint" };
        entry.Inputs["Outcome"] = Native.Binding.Literal("Done");

        entry.Inputs["Path"] = Native.Binding.Literal(path);
        entry.Inputs["CanStartWorkflow"] = Native.Binding.Literal(true);
        entry.Inputs["RequestTimeout"] = Native.Binding.Literal(TimeSpan.FromMilliseconds(timeoutMilliseconds));
        return Native.Wf.VersionOf(path, Native.Wf.Workflow(id, entry));
    }

    private static (string Token, string Key) Binding(KernelServing serving, ITriggerIndex index, string id)
    {
        var slot = serving.Find(id)!;
        var trigger = Assert.Single(KernelActivationCoordinator.DescribeTriggers(slot.Workflow, index.ActivityTypes, slot.PublishStarts, slot));
        return (Assert.IsType<string>(trigger.ServedStart), trigger.Start!.Key);
    }
}
