using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Declared = Elsa.Activities;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class InvocationVariablesKernelTests
{
    [Theory]
    [InlineData(true, "complete", ActorStatus.Finished, 7)]
    [InlineData(false, "complete", ActorStatus.Finished, 7)]
    [InlineData(false, "refuse", ActorStatus.Faulted, 3)]
    [InlineData(false, "fault", ActorStatus.Faulted, 3)]
    [InlineData(false, "cancel", ActorStatus.Cancelled, 3)]
    public async Task Published_variables_use_only_their_pinned_writes_and_expire(bool undefinedAsNull, string action,
        ActorStatus expected, int total)
    {
        var probe = new Probe();
        var services = new ServiceCollection().AddSingleton(probe);
        Declared.ActivityServiceCollectionExtensions.AddActivity<VariableConsumer>(services);
        using var provider = services.BuildServiceProvider();
        var metadata = new Dictionary<string, string>
        {
            [RuntimeMetadataKeys.ScriptResultInputKey] = "action",
            [RuntimeMetadataKeys.MayWriteVariables] = """[{"scopeId":"workflow","variableKey":"count","name":"Count"}]"""
        };
        var node = Node("consumer", VariableConsumer.Key, [Literal("action", action)],
            descriptorType: Declared.ActivityRegistry.CatalogConsumer, metadata: metadata);
        var executable = WithValuePolicies(Executable(node, Variable("count", "Count", 3, "Int32"), Variable("other", "Other", 11, "Int32")),
            new WorkflowValuePolicies(UndefinedAsNull: undefinedAsNull));
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Declared.IActivityRegistry>();
        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null, activityRegistry: registry);
        var invocation = new RegisteredLeafInvocation();
        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invocation.RunInScopeAsync(provider.CreateAsyncScope(), call, token, appliesConnections: false)
        });

        Assert.Equal(expected, turn.Status);
        Assert.Equal(total, turn.Native.Variables["Count"]!.GetValue<int>());
        Assert.Equal(11, turn.Native.Variables["Other"]!.GetValue<int>());
        Assert.Equal(undefinedAsNull, probe.UndefinedAsNull);
        Assert.Null(probe.WorkflowState);
        Assert.Throws<InvalidOperationException>(() => probe.Variables!.Read("Count"));
        Assert.Throws<InvalidOperationException>(() => probe.Variables!.Write("Count", JsonSerializer.SerializeToElement(9)));
        Assert.Throws<InvalidOperationException>(() => probe.Settings!.UndefinedAsNull);
    }

    private sealed class Probe
    {
        internal Declared.IActivityVariables? Variables { get; set; }
        internal Declared.IActivityExecutionSettings? Settings { get; set; }
        internal Declared.IActivityWorkflowState? WorkflowState { get; set; }
        internal bool UndefinedAsNull { get; set; }
    }

    [Declared.Activity(VariableConsumer.Key)]
    [Declared.ActivityScriptOutcomes("action")]
    private sealed class VariableConsumer(Probe probe, Declared.IActivityExecutionSettings settings,
        Declared.IActivityVariables? variables = null, Declared.IActivityWorkflowState? workflowState = null) : Declared.IActivity
    {
        internal const string Key = "Tests.VariableConsumer";
        [Declared.ActivityInput(Key = "action")]
        public string Action { get; set; } = "complete";

        public ValueTask<Declared.ActivityTransition> ExecuteAsync(Declared.ActivityExecutionContext context)
        {
            var session = Assert.IsAssignableFrom<Declared.IActivityVariables>(variables);
            probe.Variables = session;
            probe.Settings = settings;
            probe.UndefinedAsNull = settings.UndefinedAsNull;
            probe.WorkflowState = workflowState;
            Assert.Contains("Count", session.Names);
            Assert.True(session.Read("Count").Found);
            Assert.False(session.Read("Missing").Found);
            Assert.False(session.IsReadOnly("Count"));
            Assert.True(session.IsReadOnly("Other"));
            session.Write("Count", JsonSerializer.SerializeToElement(7));
            Assert.Equal(7, session.Read("Count").Value.GetInt32());
            if (Action == "refuse")
                Assert.Throws<InvalidOperationException>(() => session.Write("Other", JsonSerializer.SerializeToElement(99)));
            return ValueTask.FromResult(Action switch
            {
                "fault" => new Declared.ActivityTransition(Declared.ActivityTransitionKind.Fault,
                    Fault: new Declared.ActivityFault("test.failure", "Requested failure")),
                "cancel" => new Declared.ActivityTransition(Declared.ActivityTransitionKind.Cancel,
                    Fault: new Declared.ActivityFault("cancelled", "Requested cancellation")),
                _ => new Declared.ActivityTransition(Declared.ActivityTransitionKind.Complete)
            });
        }
    }
}
