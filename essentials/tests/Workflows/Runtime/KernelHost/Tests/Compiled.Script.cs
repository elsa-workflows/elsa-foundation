using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scripting;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static partial class Compiled
{
    internal static ServiceProvider ScriptFixtureServices() =>
        new ServiceCollection()
            .AddSingleton<IJavaScriptScriptEvaluator, UnusedScriptEvaluator>()
            .BuildServiceProvider();

    internal static LegacyActivitySource ScriptSource(IServiceProvider services)
    {
        var module = new ServiceCollection();
        new ActivitiesScriptingFeature().ConfigureServices(module);
        return new LegacyActivitySource(module.Select(entry => entry.ImplementationInstance).OfType<RuntimeActivityRegistration>(), services);
    }

    internal static Native.Workflow MapRegisteredScript(WorkflowExecutable executable, IServiceProvider services) =>
        NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null,
            activityRegistry: FixtureActivityRegistry(KernelHostCapabilities.All, [ScriptSource(services)]));

    internal static Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>> ScriptFixtureRunner(IServiceProvider services)
    {
        var invocation = new RegisteredLeafInvocation(null);
        return (call, token) => invocation.RunInScopeAsync(services.CreateAsyncScope(), call, token, appliesConnections: false);
    }

    // The Native turn tests supply their own INativeScripts port; construction of the registered class still resolves its usual dependency.
    private sealed class UnusedScriptEvaluator : IJavaScriptScriptEvaluator
    {
        public ValueTask<JavaScriptScriptEvaluationResult> EvaluateAsync(JavaScriptScriptEvaluationRequest request) =>
            throw new InvalidOperationException("The test uses the host's script evaluator port.");
    }
}
