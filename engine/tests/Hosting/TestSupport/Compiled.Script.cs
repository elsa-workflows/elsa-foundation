using Elsa.Workflows.Engine.Serving;
using Elsa.Activities.Scripting;
using Elsa.Activities.Scripting.Activities;
using Elsa.Expressions.JavaScript.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Activities = Elsa.Activities;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.TestSupport;

public static partial class Compiled
{
    public static ServiceProvider ScriptFixtureServices(IJavaScriptScriptEvaluator evaluator)
    {
        var services = new ServiceCollection().AddSingleton(evaluator);
        new ActivitiesScriptingFeature().ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    public static Activities.ActivityRegistration ScriptRegistration(IServiceProvider services) =>
        services.GetServices<Activities.ActivityRegistration>().Single(registration =>
            registration.Descriptor.Type == RunJavaScript.ActivityType && registration.ImplementationType == typeof(RunJavaScript));

    public static Native.Workflow MapRegisteredScript(WorkflowExecutable executable, IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var registry = FixtureActivityRegistry(KernelHostCapabilities.All, additional: [ScriptRegistration(scope.ServiceProvider)]);
        return NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, definition: null, activityRegistry: registry);
    }

    public static Func<Native.NativeHostedCall, CancellationToken, ValueTask<Native.Transition>> ScriptFixtureRunner(IServiceProvider services)
    {
        var invocation = new RegisteredLeafInvocation();
        return (call, token) => invocation.RunInScopeAsync(services.CreateAsyncScope(), call, token, appliesConnections: false);
    }
}
