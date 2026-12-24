using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Primitives;
using Elsa.Activities.Primitives.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;
using Publisher = Elsa.Activities.Primitives.Activities.PublishEvent;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class PublishEventRegistrationTests
{
    [Fact]
    public void The_null_guard_requires_an_exact_class_backed_leaf()
    {
        using var provider = Services().BuildServiceProvider();
        using var scope = provider.CreateScope();
        var legacy = Legacy(scope.ServiceProvider);
        var descriptor = legacy.Descriptor;
        var executable = Executable(Node("send", Types.PublishEvent, [Literal("EventName", null, "String")]));
        var exact = new Activities.ActivityRegistration(typeof(Publisher), descriptor, NoActivation);

        Assert.Contains("EventName", Map(executable, legacy).Root.Hosted!.RequiredNullRefusals.Keys);
        Assert.Contains("EventName", Map(executable, exact).Root.Hosted!.RequiredNullRefusals.Keys);
        Assert.Empty(Map(executable, new(descriptor, NoActivation)).Root.Hosted!.RequiredNullRefusals);
        Assert.Empty(Map(executable, new(typeof(Publisher), descriptor, NoActivation, hasOpaqueFactory: true))
            .Root.Hosted!.RequiredNullRefusals);
        Assert.Empty(Map(executable, new(typeof(Publisher), descriptor, NoActivation, invocationType: typeof(InputPolicies)))
            .Root.Hosted!.RequiredNullRefusals);
        Assert.Empty(Map(executable, new(typeof(Publisher), descriptor with { Kind = Activities.ActivityKind.Waiting }, NoActivation))
            .Root.Hosted!.RequiredNullRefusals);
    }

    [Fact]
    public void The_exact_leaf_keeps_nullable_default_and_member_converter_policies()
    {
        const string key = "Tests.InputPolicies";
        var descriptor = new Activities.ActivityDescriptor(key, "1.0.0", Activities.ActivityKind.Leaf,
            [
                new(nameof(InputPolicies.EventName), "String", true),
                new(nameof(InputPolicies.Optional), "String", true) { IsNullable = true },
                new(nameof(InputPolicies.Flag), "Boolean", true),
                new(nameof(InputPolicies.Converted), "String", true)
            ], [], ["Done"], [], null, false, Activities.SideEffectProfile.ReplaySafe, true, false, null, new("Input policies"));
        var registration = new Activities.ActivityRegistration(typeof(InputPolicies), descriptor, NoActivation);
        var executable = Executable(Node("leaf", key, descriptorType: Activities.ActivityRegistry.CatalogConsumer));

        Assert.Equal(["EventName", "Flag"], Map(executable, registration).Root.Hosted!.RequiredNullRefusals.Keys);
        Assert.Equal(["EventName"], Map(WithValuePolicies(executable, new WorkflowValuePolicies(DefaultOnNull: true)), registration)
            .Root.Hosted!.RequiredNullRefusals.Keys);
    }

    [Fact]
    public async Task PublishEvent_refuses_null_before_the_callback_and_publishes_from_its_scope()
    {
        IServiceProvider? resolvedFrom = null;
        var services = Services();
        services.AddScoped<IPublishStimulusStager>(scope =>
        {
            resolvedFrom = scope;
            return scope.GetRequiredService<PublishStimulusStagingBuffer>();
        });
        using var provider = services.BuildServiceProvider();
        using var registryScope = provider.CreateScope();
        var registration = Assert.Single(registryScope.ServiceProvider.GetServices<Activities.ActivityRegistration>(),
            item => item.Descriptor.Type == Types.PublishEvent);
        var previous = Legacy(registryScope.ServiceProvider);
        Assert.Null(LegacyActivitySource.BridgeFor(registration));
        Assert.Equal(typeof(Publisher), registration.BindingImplementationType);
        Assert.Equal(previous.KeyPrefix, registration.KeyPrefix);
        Assert.Equal(JsonSerializer.Serialize(previous.Descriptor), JsonSerializer.Serialize(registration.Descriptor));
        var duplicate = Assert.Throws<ArgumentException>(() => new Activities.ActivityRegistry([registration, previous]));
        Assert.Contains("registered more than once", duplicate.Message, StringComparison.Ordinal);

        var valid = Executable(Node("send", Types.PublishEvent, [Literal("EventName", "paid", "String")]));
        var invalid = WithValuePolicies(Executable(Node("send", Types.PublishEvent, [Literal("EventName", null, "String")])),
            new WorkflowValuePolicies(DefaultOnNull: true));
        var validWorkflow = Map(valid, registration);
        var invalidWorkflow = Map(invalid, registration);
        Assert.Null(resolvedFrom);
        var called = 0;
        IServiceProvider? invocation = null;
        var invoker = new RegisteredLeafInvocation();
        var options = new Native.NativeExecutionOptions
        {
            RunRegisteredLeaf = (call, token) =>
            {
                called++;
                var scope = provider.CreateAsyncScope();
                invocation = scope.ServiceProvider;
                return invoker.RunInScopeAsync(scope, call, token, appliesConnections: false);
            }
        };

        var refused = await NativeTurn.StartAsync(invalidWorkflow, options);
        Assert.Equal("VF-ACT-004", refused.SubStatus);
        Assert.Equal(0, called);
        Assert.Empty(refused.Published);

        var completed = await NativeTurn.StartAsync(validWorkflow, options);
        Assert.Equal(Contract.ActorStatus.Finished, completed.Status);
        Assert.Equal("event:paid", Assert.Single(completed.Published).Key);
        Assert.Equal(1, called);
        Assert.NotNull(invocation);
        Assert.Same(invocation, resolvedFrom);
    }

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        return services;
    }

    private static Activities.ActivityRegistration Legacy(IServiceProvider provider) =>
        Assert.Single(new LegacyActivitySource([new(typeof(Publisher)) { KeyPrefix = "event" }], provider).Activities());

    private static Native.Workflow Map(WorkflowExecutable executable, Activities.ActivityRegistration registration) =>
        NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null,
            activityRegistry: new KernelActivityRegistry([registration], []));

    private static Activities.IActivityImplementation NoActivation(IServiceProvider _) =>
        throw new InvalidOperationException("Mapping must not activate a registration.");

    private sealed class InputPolicies : Activities.IActivity
    {
        [Activities.ActivityInput]
        public string EventName { get; set; } = "";

        [Activities.ActivityInput]
        public string? Optional { get; set; }

        [Activities.ActivityInput]
        public bool Flag { get; set; }

        [Activities.ActivityInput]
        [JsonConverter(typeof(HandleNullConverter))]
        public string Converted { get; set; } = "";

        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The input-policy fixture must not run.");
    }

    public sealed class HandleNullConverter : JsonConverter<string>
    {
        public override bool HandleNull => true;

        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? "" : reader.GetString()!;

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }
}
