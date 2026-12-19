using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scripting;
using Elsa.Activities.Scripting.Activities;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static partial class Compiled
{
    internal static ServiceProvider ScriptFixtureServices(IJavaScriptScriptEvaluator evaluator)
    {
        var services = new ServiceCollection().AddSingleton(evaluator);
        AddFixtureScripting(services);
        return services.BuildServiceProvider();
    }

    internal static void AddFixtureScripting(IServiceCollection services)
    {
        if (!services.Any(entry => entry.ImplementationInstance is RuntimeActivityRegistration registration &&
                registration.ActivityType == typeof(RunJavaScript)))
            new ActivitiesScriptingFeature().ConfigureServices(services);
    }

    internal static LegacyActivitySource ScriptSource(IServiceProvider services) =>
        new(services.GetServices<RuntimeActivityRegistration>().Where(registration => registration.ActivityType == typeof(RunJavaScript)), services);

    internal static Native.Workflow MapRegisteredScript(WorkflowExecutable executable, IServiceProvider services) =>
        NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null,
            activityRegistry: FixtureActivityRegistry(KernelHostCapabilities.All, [ScriptSource(services)]));

    internal static Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>> ScriptFixtureRunner(IServiceProvider services)
    {
        var invocation = new RegisteredLeafInvocation();
        return (call, token) => invocation.RunInScopeAsync(services.CreateAsyncScope(), call, token, appliesConnections: false);
    }
}
