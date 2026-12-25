using System.Text.Json;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Xunit;
using Timer = Elsa.Activities.Scheduling.Activities.Timer;

namespace Elsa.Activities.Scheduling.Tests;

/// <summary>
/// Timer and Cron take their trigger identity from an authored literal, so that it is fixed when the workflow is
/// published.
/// </summary>
public sealed class TimerCronProviderTests
{
    private readonly TimerTriggerStimulusProvider _timerTrigger = new();
    private readonly CronTriggerStimulusProvider _cronTrigger = new();

    [Fact]
    public void TriggerProviderIds_AreExplicitAndStable()
    {
        Assert.Equal("Elsa.Timer", ((IActivityTriggerStimulusProvider)_timerTrigger).ProviderId);
        Assert.Equal("Elsa.Cron", ((IActivityTriggerStimulusProvider)_cronTrigger).ProviderId);
    }

    [Fact]
    public void Timer_DescribesItsStimulus()
    {
        var node = Node(Timer.ActivityType, nameof(Timer.Interval), "PT5M");

        var trigger = Assert.Single(_timerTrigger.Describe(node).Descriptors);

        Assert.Equal("Timer", trigger.StimulusType);
        Assert.Equal(TimerStimulus.Hash("PT5M"), trigger.StimulusHash);
    }

    [Fact]
    public void Cron_DescribesItsStimulus()
    {
        var node = Node(Cron.ActivityType, nameof(Cron.Expression), "0 * * * *");

        var trigger = Assert.Single(_cronTrigger.Describe(node).Descriptors);

        Assert.Equal("Cron", trigger.StimulusType);
        Assert.Equal(CronStimulus.Hash("0 * * * *"), trigger.StimulusHash);
    }

    [Fact]
    public void Providers_ReturnEmpty_ForForeignActivityType()
    {
        var node = Node("Elsa.WriteLine", nameof(Timer.Interval), "PT5M");

        Assert.False(_timerTrigger.Describe(node).IsRecognized);
        Assert.False(_cronTrigger.Describe(node).IsRecognized);
    }

    [Fact]
    public void Providers_Throw_WhenLiteralMissing()
    {
        var timerNode = Node(Timer.ActivityType, nameof(Timer.Interval), literal: null);
        var cronNode = Node(Cron.ActivityType, nameof(Cron.Expression), literal: null);

        Assert.Throws<ArgumentException>(() => _timerTrigger.Describe(timerNode));
        Assert.Throws<ArgumentException>(() => _cronTrigger.Describe(cronNode));
    }

    [Theory]
    [InlineData(Timer.ActivityType, nameof(Timer.Interval), "   ")]
    [InlineData(Cron.ActivityType, nameof(Cron.Expression), "   ")]
    public void Providers_Throw_WhenLiteralIsBlank(string activityType, string inputName, string literal)
    {
        var node = Node(activityType, inputName, literal);

        if (activityType == Timer.ActivityType)
        {
            Assert.Throws<ArgumentException>(() => _timerTrigger.Describe(node));
        }
        else
        {
            Assert.Throws<ArgumentException>(() => _cronTrigger.Describe(node));
        }
    }

    [Theory]
    [InlineData(Timer.ActivityType, nameof(Timer.Interval))]
    [InlineData(Cron.ActivityType, nameof(Cron.Expression))]
    public void Providers_Throw_WhenInputIsNonLiteral(string activityType, string inputName)
    {
        var node = Node(activityType, inputName, literal: null, inputBinding: ExpressionBinding(inputName));

        if (activityType == Timer.ActivityType)
        {
            Assert.Throws<ArgumentException>(() => _timerTrigger.Describe(node));
        }
        else
        {
            Assert.Throws<ArgumentException>(() => _cronTrigger.Describe(node));
        }
    }

    [Fact]
    public void TimerHash_IsDeterministic_TrimInsensitive_AndPrefixed()
    {
        Assert.Equal(TimerStimulus.Hash("PT5M"), TimerStimulus.Hash("  PT5M  "));
        Assert.NotEqual(TimerStimulus.Hash("PT5M"), TimerStimulus.Hash("PT6M"));
        Assert.StartsWith("sha256:", TimerStimulus.Hash("PT5M"));
    }

    [Fact]
    public void CronHash_CollapsesInternalWhitespace()
    {
        Assert.Equal(CronStimulus.Hash("0 * * * *"), CronStimulus.Hash("0   *  * * *"));
        Assert.NotEqual(CronStimulus.Hash("0 * * * *"), CronStimulus.Hash("5 * * * *"));
        Assert.StartsWith("sha256:", CronStimulus.Hash("0 * * * *"));
    }

    private static ExecutableNode Node(string activityType, string inputName, string? literal, RuntimeInputBinding? inputBinding = null)
    {
        using var document = JsonDocument.Parse("""{"type":"test"}""");
        var bindings = new Dictionary<string, RuntimeInputBinding>(StringComparer.OrdinalIgnoreCase);
        if (inputBinding is not null)
            bindings[inputName] = inputBinding;
        else if (literal is not null)
        {
            using var value = JsonDocument.Parse(JsonSerializer.Serialize(literal));
            bindings[inputName] = LiteralBinding(inputName, value.RootElement);
        }

        return new ExecutableNode(
            executableNodeId: "node-1",
            authoredActivityId: "authored-node-1",
            activityType: activityType,
            activityTypeVersion: "1.0.0",
            descriptor: new RuntimeActivityDescriptor("test", RuntimeActivityDescriptor.InitialSchemaVersion, document.RootElement.Clone()),
            inputBindings: bindings,
            metadata: new Dictionary<string, string>());
    }

    private static RuntimeInputBinding ExpressionBinding(string name) =>
        new(
            name,
            new ValueTypeDescriptor("String"),
            ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.Expression,
            expression: new RuntimeExpressionBinding("JavaScript", "input.value"));

    private static RuntimeInputBinding LiteralBinding(string name, JsonElement value)
    {
        var type = new ValueTypeDescriptor("String");
        return new RuntimeInputBinding(
            name,
            type,
            ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(type, value, ValueProtectionPolicy.InstanceInline));
    }
}
