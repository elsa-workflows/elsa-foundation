using System.Text.Json;
using Elsa.Activities.Http.Receiving;
using Elsa.Primitives.Models;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Activities.Http;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Cron = Elsa.Activities.Scheduling.Activities.Cron;
using Timer = Elsa.Activities.Scheduling.Activities.Timer;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class TriggerStimulusSecretReadTests
{
    public static TheoryData<IActivityTriggerStimulusProvider, string, string> SecretReadBackstops => new()
    {
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.Path) },
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.SupportedMethods) },
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.CanStartWorkflow) },
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.Authorize) },
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.Policy) },
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.RequestTimeout) },
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.RequestSizeLimit) },
        { HttpEndpointProvider, HttpEndpoint.ActivityType, nameof(HttpEndpoint.ResponseMode) },
        { new CronTriggerStimulusProvider(), Cron.ActivityType, nameof(Cron.Expression) },
        { new TimerTriggerStimulusProvider(), Timer.ActivityType, nameof(Timer.Interval) }
    };

    private static readonly IActivityTriggerStimulusProvider HttpEndpointProvider = CreateHttpEndpointProvider();

    private static IActivityTriggerStimulusProvider CreateHttpEndpointProvider()
    {
        var services = new ServiceCollection();
        new ActivitiesHttpFeature().ConfigureServices(services);
        return services.BuildServiceProvider().GetServices<IActivityTriggerStimulusProvider>().Single(provider => provider.ProviderId == "Elsa.HttpEndpoint");
    }

    /// <summary>
    /// Publication refuses a secret reference on these inputs before any reader runs (their activities declare them);
    /// this backstop keeps an artifact that skipped publication from reading a secret as unauthored or as a generic
    /// non-literal.
    /// </summary>
    [Theory]
    [MemberData(nameof(SecretReadBackstops))]
    public void A_publish_time_literal_reader_refuses_a_secret_read_with_the_fixed_code(
        IActivityTriggerStimulusProvider provider,
        string activityType,
        string inputName)
    {
        var bindings = new Dictionary<string, RuntimeInputBinding>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(HttpEndpoint.CanStartWorkflow)] = LiteralBinding(nameof(HttpEndpoint.CanStartWorkflow), "Boolean", true),
            [nameof(HttpEndpoint.Path)] = LiteralBinding(nameof(HttpEndpoint.Path), "String", "orders")
        };
        bindings[inputName] = SecretBindingCompilerFixture.SecretReadBinding(inputName);
        var node = new ExecutableNode(
            executableNodeId: "trigger-node",
            authoredActivityId: "trigger-node",
            activityType: activityType,
            activityTypeVersion: "1.0.0",
            descriptorType: "test",
            descriptorPayload: JsonSerializer.SerializeToElement(new { }),
            inputBindings: bindings,
            metadata: new Dictionary<string, string>());

        SecretBindingCompilerFixture.AssertReaderRefusesSecretRead(() => provider.Describe(node), "trigger-node", inputName);
    }

    private static RuntimeInputBinding LiteralBinding(string name, string typeAlias, object value)
    {
        var type = new ValueTypeDescriptor(typeAlias);
        return new RuntimeInputBinding(
            name,
            type,
            ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(type, JsonSerializer.SerializeToElement(value), ValueProtectionPolicy.InstanceInline));
    }
}
