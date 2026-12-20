extern alias ActivityContracts;

using CShells.Features;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Scripting.Tests;

/// <summary>
/// Feature-registration coverage for <see cref="ActivitiesScriptingFeature"/>. The
/// <c>RunJavaScript</c> activity has one declaration, with invocation options and a factory that receives the
/// evaluator supplied by the JavaScript Jint engine.
/// </summary>
public sealed class ActivitiesScriptingFeatureTests
{
    [Fact]
    public void ConfigureServices_DeclaresRunJavaScript()
    {
        var services = new ServiceCollection();

        new ActivitiesScriptingFeature().ConfigureServices(services);

        var activity = typeof(Activities.RunJavaScript);
        Assert.Equal(3, services.Count);
        var declaration = Assert.Single(services, descriptor => descriptor.ServiceType == typeof(RuntimeActivityRegistration));
        var registration = Assert.IsType<RuntimeActivityRegistration>(declaration.ImplementationInstance);
        Assert.Equal(activity, registration.ActivityType);

        using var provider = services.BuildServiceProvider();
        Assert.True(provider.GetRequiredKeyedService<Contract.ActivityRegistrationOptions>(activity).UsesInvocationVariables);
        Assert.NotNull(provider.GetRequiredKeyedService<ObjectFactory<Contract.IActivity>>(activity));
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
