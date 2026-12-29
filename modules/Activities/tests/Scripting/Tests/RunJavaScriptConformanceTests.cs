using System.Text.Json;
using Elsa.Activities.Scripting.Activities;
using Elsa.Activities.Testing;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Scripting.Tests;

public sealed class RunJavaScriptConformanceTests
{
    [Theory]
    [InlineData("""{"factor":7}""", 42)]
    [InlineData("7", null)]
    public async Task The_installed_script_replays_its_typed_result_or_argument_refusal(string args, int? expected)
    {
        using var document = JsonDocument.Parse(args);
        var services = new ServiceCollection().AddMemoryCache()
            .AddSingleton<IActivityExecutionSettings, ScriptServices>()
            .AddSingleton<IExecutionWarningSink, ScriptServices>();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        new ActivitiesScriptingFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All);
        await ActivityConformance.Check(new ActivityScenario<IActivity>(
            () => (IActivity)registration.Create(scope.ServiceProvider), async run =>
            {
                var transition = await run.ExecuteAsync(new("run", "script", "-", 0, "effect"));
                if (expected is { } value)
                {
                    Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
                    Assert.Equal(value, transition.Result!.Value.GetProperty("value").GetInt32());
                }
                else
                {
                    Assert.Equal(ActivityTransitionKind.Fault, transition.Kind);
                    Assert.Equal("javascript.arguments.invalid", transition.Fault?.Code);
                    Assert.Null(transition.Result);
                }

                Assert.Null(transition.Waits);
                Assert.Null(transition.Effects);
            }, (activity, _) =>
            {
                var script = (RunJavaScript)activity;
                script.Script = "return 6 * args.factor;";
                script.Arguments = document.RootElement;
            }));
    }
}
