using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ForActivity = Elsa.Activities.For.Activities.For;

namespace Elsa.Activities.For.Tests;

public sealed class ForDesignMetadataTests
{
    [Fact]
    public void Registration_describes_inputs_in_presentation_order_with_the_step_default()
    {
        using var module = new ServiceCollection().AddActivity<ForActivity>().BuildServiceProvider();
        var inputs = module.GetRequiredService<ActivityRegistration>().Descriptor.Inputs.OrderBy(input => input.Order).ToArray();

        Assert.Equal([("Start", 0f), ("End", 10f), ("Step", 20f), ("EndInclusive", 30f)], inputs.Select(input => (input.Key, input.Order)));
        var step = inputs[2];
        Assert.Equal(1, step.DefaultValue?.GetInt32());
        Assert.Equal("Literal", step.DefaultSyntax);
    }
}
