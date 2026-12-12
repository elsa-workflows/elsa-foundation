using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Activities.Scripting.Tests;

/// <summary>
/// Feature-registration coverage for <see cref="ActivitiesScriptingFeature"/>. The
/// <c>RunJavaScript</c> activity is transiently DI-activated and constructor-injected with the isolated script
/// evaluator, so the feature contributes a single activity declaration; its manifest dependency on the
/// JavaScript Jint engine supplies that evaluator when the shell is composed.
/// </summary>
public sealed class ActivitiesScriptingFeatureTests
{
    [Fact]
    public void ConfigureServices_DeclaresRunJavaScript()
    {
        var services = new ServiceCollection();

        new ActivitiesScriptingFeature().ConfigureServices(services);

        var registration = Assert.IsType<RuntimeActivityRegistration>(Assert.Single(services).ImplementationInstance);
        Assert.Equal(typeof(Activities.RunJavaScript), registration.ActivityType);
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
