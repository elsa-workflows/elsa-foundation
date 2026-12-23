extern alias ActivityContracts;

using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Scripting.Tests;

/// <summary>
/// Feature-registration coverage for <see cref="ActivitiesScriptingFeature"/>. The
/// Run JavaScript uses one direct declaration and the evaluator supplied by the JavaScript Jint engine.
/// </summary>
public sealed class ActivitiesScriptingFeatureTests
{
    [Fact]
    public void ConfigureServices_DeclaresRunJavaScript()
    {
        var services = new ServiceCollection();

        new ActivitiesScriptingFeature().ConfigureServices(services);

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(RuntimeActivityRegistration));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<Contract.IActivityRegistry>().All);
        Assert.Same(typeof(Activities.RunJavaScript), registration.ImplementationType);
        Assert.True(registration.UsesInvocationVariables);
        Assert.NotNull(registration.BindingImplementationType);
    }

    [Fact]
    public void DeclaresJavaScriptJintEngineDependency()
    {
        var attribute = Assert.Single(
            typeof(ActivitiesScriptingFeature).GetCustomAttributes(typeof(ShellFeatureAttribute), inherit: false)
                .Cast<ShellFeatureAttribute>());

        Assert.Equal("ActivitiesScripting", attribute.Name);
        var dependencies = attribute.DependsOn.Select(d => d?.ToString()).ToArray();
        Assert.Contains("JavaScriptJintEngine", dependencies);
    }
}
