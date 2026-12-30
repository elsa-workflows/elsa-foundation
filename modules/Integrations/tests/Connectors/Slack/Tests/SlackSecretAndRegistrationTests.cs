using Elsa.Activities;
using Elsa.Integrations.Connectors.Slack.Activities;
using Elsa.Integrations.Sdk;
using Elsa.Integrations.Sdk.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Connectors.Slack.Tests;

public sealed class SlackSecretAndRegistrationTests
{
    [Fact]
    public async Task Token_is_absent_from_logs_outputs_and_faults()
    {
        await using var harness = SlackTestSupport.CreateHarness();
        harness.Http.ResponseContent = """{"ok":false,"error":"not_in_channel"}""";
        var activity = SlackTestSupport.Activity<SendMessage>(harness, send =>
        {
            send.Channel = "C1";
            send.Text = "hello";
        });

        var fault = await activity.FaultAsync();
        Assert.DoesNotContain(SlackTestSupport.Token, fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SlackTestSupport.Token, fault.Code, StringComparison.Ordinal);
        Assert.DoesNotContain(harness.LogMessages, message => message.Contains(SlackTestSupport.Token, StringComparison.Ordinal));
    }

    [Fact]
    public void Connector_registers_every_activity()
    {
        var services = new ServiceCollection();
        services.AddSlackConnector();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var activities = scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All.Select(activity => activity.Descriptor).ToArray();

        Assert.Equal(
            [
                "Slack.AddReaction", "Slack.ListChannels", "Slack.LookupChannel", "Slack.LookupUserByEmail",
                "Slack.ReplyInThread", "Slack.SendMessage", "Slack.UpdateMessage", "Slack.UploadFile"
            ],
            activities.Select(activity => activity.Type).Order(StringComparer.Ordinal));
        Assert.All(activities, activity =>
        {
            // A background activity has another contract than the inline one that it was in 1.0.0.
            Assert.Equal(activity.Background is null ? "1.0.0" : "2.0.0", activity.Version);
            Assert.False(string.IsNullOrWhiteSpace(activity.Presentation.Icon));
            Assert.False(activity.IsTrigger);
            Assert.Contains(activity.Inputs, input => input is { Key: "Connection", DisplayName: "Connection", ConnectionType: "http" });
        });
        Assert.Equal(["Slack.ReplyInThread", "Slack.SendMessage"],
            activities.Where(activity => activity.Background is not null).Select(activity => activity.Type).Order(StringComparer.Ordinal));
        Assert.Equal("Message ts", DisplayName("Slack.UpdateMessage", "Ts"));
        Assert.Equal("Message ts", DisplayName("Slack.AddReaction", "Ts"));
        Assert.Equal("Thread ts", DisplayName("Slack.ReplyInThread", "ThreadTs"));

        string? DisplayName(string type, string input) =>
            activities.Single(activity => activity.Type == type).Inputs.Single(candidate => candidate.Key == input).DisplayName;
    }

    [Fact]
    public void Package_is_activities_only()
    {
        var types = typeof(SendMessage).Assembly.GetTypes();
        Assert.DoesNotContain(types, type => Implements(type, "IShellFeature"));
        Assert.DoesNotContain(types, type => Implements(type, "IHostedService"));
        Assert.DoesNotContain(types, type => type.Name.EndsWith("DbContext", StringComparison.Ordinal) || type.BaseType?.Name == "DbContext");
        Assert.DoesNotContain(types, type => typeof(DelegatingHandler).IsAssignableFrom(type));
        Assert.DoesNotContain(types, type => type.Name.Contains("Valence", StringComparison.OrdinalIgnoreCase));

        var names = typeof(SendMessage).Assembly.GetReferencedAssemblies().Select(name => name.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(names, name => name is not null && name.StartsWith("Elsa3.", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name is "Elsa.Integrations.Connectors.OAuth2");
    }

    [Fact]
    public void Sdk_activities_only_loading_still_passes_for_the_sdk()
    {
        var types = typeof(ConnectorActivity<>).Assembly.GetTypes();
        Assert.DoesNotContain(types, type => Implements(type, "IShellFeature"));
        Assert.DoesNotContain(types, type => Implements(type, "IHostedService"));
    }

    private static bool Implements(Type type, string interfaceName) =>
        type is { IsClass: true, IsAbstract: false } && type.GetInterfaces().Any(candidate => candidate.Name == interfaceName);
}
