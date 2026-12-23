using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Legacy = Elsa.Activities.Runtime.Core.Models;
using LegacyAttributes = Elsa.Activities.Runtime.Core.Attributes;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class RegistrationBindingParityTests
{
    private const string Key = "payload-custom";
    private const string ActivityKey = "Tests.BindingParity";
    private const string Renamed = """{"member_name":"retained"}""";
    private const string InvalidRenamed = """{"member_name":[17]}""";
    private const string TypeNamed = """{"type_name":"retained"}""";

    [Theory]
    [InlineData(Renamed, null)]
    [InlineData(InvalidRenamed, "hosted.input-invalid")]
    public async Task The_selected_class_registration_owns_conversion_at_execution(string json, string? failure)
    {
        var services = Activities.ActivityServiceCollectionExtensions.AddActivity<RenamedInput>(new ServiceCollection());
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>().All);
        var registry = new Activities.ActivityRegistry([registration]);
        var receipt = await InvokeMappedAsync(scope.ServiceProvider, registry, registration, json);
        Assert.Equal(failure, receipt.Fault?.Code);
        if (failure is null) Assert.Equal("retained", receipt.Result?.GetValue<string>());
    }

    [Theory]
    [InlineData(true, false, null)]
    [InlineData(true, true, null)]
    [InlineData(false, true, "hosted.unavailable")]
    public async Task A_pinned_leaf_activates_only_through_its_selected_registration(bool selected, bool otherFactory, string? failure)
    {
        var registeredCalls = 0;
        var otherCalls = 0;
        var registration = new Activities.ActivityRegistration(typeof(RenamedInput), Descriptor("1.1.0"), _ =>
        {
            registeredCalls++;
            return new RenamedInput();
        });
        var call = new Native.NativeHostedCall(ActivityKey, new JsonObject { [Key] = JsonNode.Parse(Renamed) },
            "run", "f1", "body", 1, "effect")
        {
            PinnedVersion = "1.0.0",
            ActivationRegistration = selected ? registration : null,
            CreateActivity = otherFactory ? _ =>
            {
                otherCalls++;
                return new RenamedInput();
            } : null
        };

        var receipt = await new RegisteredLeafInvocation().RunAsync(Empty, call, CancellationToken.None);

        Assert.Equal(failure, receipt.Fault?.Code);
        if (selected) Assert.Equal("retained", receipt.Result?.GetValue<string>());
        Assert.Equal(selected ? 1 : 0, registeredCalls);
        Assert.Equal(0, otherCalls);
    }

    [Theory]
    [InlineData(nameof(RenamedInput.Unannotated))]
    [InlineData("legacy-only")]
    public async Task An_unregistered_wire_key_cannot_hydrate_a_CLR_property(string missingKey)
    {
        var registration = new Activities.ActivityRegistration(typeof(RenamedInput), Descriptor("1.0.0"),
            _ => new RenamedInput(RejectCallback));
        var receipt = await InvokeMappedAsync(Empty, new Activities.ActivityRegistry([registration]), registration, TypeNamed,
            wireKey: missingKey);
        Assert.Equal("hosted.input-unknown", receipt.Fault?.Code);
    }

    [Fact]
    public async Task A_newer_compatible_registration_does_not_inherit_the_old_conversion()
    {
        var selected = new Activities.ActivityRegistration(typeof(RenamedInput), Descriptor("1.0.0"), _ => new RenamedInput());
        var newer = new Activities.ActivityRegistration(typeof(PlainInput), Descriptor("1.1.0"), _ => new PlainInput());
        var registry = new Activities.ActivityRegistry([selected, newer]);

        var receipt = await InvokeMappedAsync(Empty, registry, newer, TypeNamed);
        Assert.Null(receipt.Fault);
        Assert.Equal("retained", receipt.Result?.GetValue<string>());
    }

    [Fact]
    public async Task The_selected_compatible_registration_cannot_drop_a_pinned_input()
    {
        var pinned = new Activities.ActivityRegistration(typeof(RenamedInput), Descriptor("1.0.0"), _ => new RenamedInput());
        var incompatible = new Activities.ActivityRegistration(Descriptor("1.1.0") with { Inputs = [] },
            _ => throw new InvalidOperationException("The refused activity entered."));
        var registry = new Activities.ActivityRegistry([pinned, incompatible]);

        var refusal = await Assert.ThrowsAsync<NativeMappingRefusedException>(
            () => InvokeMappedAsync(Empty, registry, incompatible, TypeNamed));
        Assert.Contains("does not preserve pinned input 'payload-custom'", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "hosted.input-conversion-unbound")]
    public async Task An_opaque_factory_may_use_a_type_rule_but_cannot_apply_a_hidden_member_override(bool custom, string? failure)
    {
        var calls = 0;
        var registration = new Activities.ActivityRegistration(Descriptor("1.0.0"), _ =>
        {
            calls++;
            return custom ? new RenamedInput(RejectCallback) : new PlainInput();
        });
        var receipt = await InvokeMappedAsync(Empty, new Activities.ActivityRegistry([registration]), registration, TypeNamed);

        Assert.Equal(1, calls);
        Assert.Equal(failure, receipt.Fault?.Code);
        if (failure is null) Assert.Equal("retained", receipt.Result?.GetValue<string>());
    }

    [Fact]
    public async Task A_class_bound_factory_cannot_substitute_another_implementation()
    {
        var registration = new Activities.ActivityRegistration(typeof(RenamedInput), Descriptor("1.0.0"),
            _ => new PlainInput(RejectCallback));
        var receipt = await InvokeMappedAsync(Empty, new Activities.ActivityRegistry([registration]), registration, Renamed);
        Assert.Equal("exception", receipt.Fault?.Code);
        Assert.Contains("did not create its declared implementation", receipt.Fault?.Message ?? "", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(KeyedDeclaration), false, TypeNamed, null, 1)]
    [InlineData(typeof(KeyedDeclaration), true, TypeNamed, "hosted.input-conversion-unbound", 1)]
    [InlineData(typeof(KeyedDeclarationWithPolicy), false, TypeNamed, "hosted.input-conversion-unbound", 0)]
    [InlineData(typeof(KeyedDeclarationWithPolicy), false, "null", "hosted.input-conversion-unbound", 0)]
    public async Task Legacy_keyed_factories_cannot_borrow_the_declaration_or_adapter_member_rule(Type declaration,
        bool customAdapter, string input, string? failure, int expectedFactoryCalls)
    {
        var calls = 0;
        var services = new ServiceCollection().AddKeyedSingleton<ObjectFactory<Activities.IActivity>>(declaration,
            (_, _) => (_, _) =>
            {
                calls++;
                return customAdapter ? new RenamedInput(RejectCallback) : new PlainInput();
            });
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();

        var registration = Assert.Single(new LegacyActivitySource([new RuntimeActivityRegistration(declaration)], scope.ServiceProvider).Activities());
        Assert.Same(declaration, registration.ImplementationType);
        Assert.False(registration.FactoryBindsDeclaredImplementation);
        var receipt = await InvokeMappedAsync(scope.ServiceProvider, new Activities.ActivityRegistry([registration]), registration, input);
        Assert.Equal(expectedFactoryCalls, calls);
        Assert.Equal(failure, receipt.Fault?.Code);
        if (failure is null) Assert.Equal("retained", receipt.Result?.GetValue<string>());
    }

    [Theory]
    [InlineData(false, Renamed, null)]
    [InlineData(false, InvalidRenamed, "hosted.input-invalid")]
    [InlineData(true, Renamed, "exception")]
    public async Task Keyed_adapter_with_exact_class_uses_its_bound_rule_and_rejects_a_different_class(bool wrongType,
        string input, string? failure)
    {
        var declaration = typeof(KeyedDeclarationWithPolicy);
        var options = new Activities.ActivityRegistrationOptions();
        options.BindInvocation<RenamedInput>();
        var services = new ServiceCollection()
            .AddKeyedSingleton<Activities.ActivityRegistrationOptions>(declaration, options)
            .AddKeyedSingleton<ObjectFactory<Activities.IActivity>>(declaration,
                (_, _) => (_, _) => wrongType ? new PlainInput(RejectCallback) : new RenamedInput());
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registration = Assert.Single(new LegacyActivitySource([new RuntimeActivityRegistration(declaration)], scope.ServiceProvider).Activities());

        Assert.Null(registration.Unavailable);
        Assert.Same(declaration, registration.ImplementationType);
        Assert.Same(typeof(RenamedInput), registration.BindingImplementationType);
        Assert.Same(typeof(RenamedInput), registration.FindInputMember(Key)?.DeclaringType);
        var receipt = await InvokeMappedAsync(scope.ServiceProvider, new Activities.ActivityRegistry([registration]), registration, input);

        Assert.Equal(failure, receipt.Fault?.Code);
        if (wrongType)
            Assert.Contains("did not create its declared implementation", receipt.Fault!.Message, StringComparison.Ordinal);
        else if (failure is null)
            Assert.Equal("retained", receipt.Result?.GetValue<string>());
    }

    [Fact]
    public async Task Exact_adapter_cannot_replace_the_catalog_member_rule_with_its_type_default()
    {
        var declaration = typeof(KeyedDeclarationWithPolicy);
        var options = new Activities.ActivityRegistrationOptions();
        options.BindInvocation<PlainInput>();
        var services = new ServiceCollection()
            .AddKeyedSingleton<Activities.ActivityRegistrationOptions>(declaration, options)
            .AddKeyedSingleton<ObjectFactory<Activities.IActivity>>(declaration,
                (_, _) => (_, _) => throw new InvalidOperationException("The refused factory ran."));
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registration = Assert.Single(new LegacyActivitySource([new RuntimeActivityRegistration(declaration)], scope.ServiceProvider).Activities());

        Assert.Contains("member conversion that the declared invocation does not preserve", registration.Unavailable);
        var refusal = await Assert.ThrowsAsync<NativeMappingRefusedException>(() =>
            InvokeMappedAsync(scope.ServiceProvider, new Activities.ActivityRegistry([registration]), registration, TypeNamed));
        Assert.Contains(registration.Unavailable!, refusal.Message, StringComparison.Ordinal);
    }

    private static async Task<Native.Transition> InvokeMappedAsync(IServiceProvider provider, Activities.IActivityRegistry registry,
        Activities.ActivityRegistration selected, string input, string wireKey = Key)
    {
        var descriptor = JsonSerializer.SerializeToElement(selected.Descriptor with { Version = "1.0.0" },
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var body = Node("body", selected.Descriptor.Type, [Literal(wireKey, JsonNode.Parse(input))],
            descriptorType: Activities.ActivityRegistry.CatalogConsumer, descriptor: descriptor, version: "1.0.0");
        var workflow = NativeExecutableMapper.Map(Executable(body), KernelHostCapabilities.All, null, activityRegistry: registry);
        var runner = new RegisteredLeafInvocation();
        Native.Transition? result = null;
        Exception? error = null;
        var options = new FixtureNativeOptions
        {
            RunRegisteredLeaf = async (call, token) =>
            {
                Assert.Same(selected, call.ActivationRegistration);
                Assert.Null(call.CreateActivity);
                try { return result = await runner.RunAsync(provider, call, token); }
                catch (InvalidOperationException exception)
                {
                    error = exception;
                    throw;
                }
            }
        };
        var turn = await NativeTurn.StartAsync(workflow, options);
        return result ?? new Native.Transition(Native.TransitionKind.Fault,
            Fault: new Native.ActivityFault(turn.SubStatus ?? "missing", error?.Message ?? "The invocation never ran."));
    }

    private static Activities.ActivityDescriptor Descriptor(string version) => new(ActivityKey, version, Activities.ActivityKind.Leaf,
        [new(Key, "Object", false)], [], ["Done"], [], null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Binding parity"));

    private static IServiceProvider Empty { get; } = new ServiceCollection().BuildServiceProvider();
    private static void RejectCallback() => throw new InvalidOperationException("The refused activity entered.");

    [JsonConversion(MemberMappings = ["type_name=Name"])]
    public sealed class Payload
    {
        public string Name { get; set; } = "";
    }

    [Activities.Activity(ActivityKey), Activities.Version("1.0.0")]
    public sealed class RenamedInput : Activities.Activity<string>
    {
        private readonly Action? _onCallback;
        public RenamedInput() { }
        internal RenamedInput(Action onCallback) => _onCallback = onCallback;

        [Activities.ActivityInput(Key = Key)]
        [JsonConversion(MemberMappings = ["member_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload? Value { get; set; }

        [JsonConversion(MemberMappings = ["unannotated_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload? Unannotated { get; set; }

        [LegacyAttributes.ActivityInput(Key = "legacy-only")]
        [JsonConversion(MemberMappings = ["legacy_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload? LegacyOnly { get; set; }

        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context)
        {
            _onCallback?.Invoke();
            return ValueTask.FromResult(Complete(Value?.Name ?? ""));
        }
    }

    public sealed class PlainInput(Action? onCallback = null) : Activities.Activity<string>
    {
        [Activities.ActivityInput(Key = Key)]
        public Payload? Value { get; set; }

        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context)
        {
            onCallback?.Invoke();
            return ValueTask.FromResult(Complete(Value?.Name ?? ""));
        }
    }

    [LegacyAttributes.Activity("Tests.KeyedPlain"), LegacyAttributes.Version("1.0.0")]
    public sealed class KeyedDeclaration : Legacy.Activity<string>, Activities.IActivity
    {
        [LegacyAttributes.ActivityInput(Key = Key)]
        public Payload? Value { get; set; }

        protected override ValueTask<Legacy.ActivityTransition<string>> ExecuteAsync(Legacy.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The declaration is not the keyed implementation.");

        ValueTask<Activities.ActivityTransition> Activities.IActivity.ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The declaration is not the keyed implementation.");
    }

    [LegacyAttributes.Activity("Tests.KeyedWithPolicy"), LegacyAttributes.Version("1.0.0")]
    public sealed class KeyedDeclarationWithPolicy : Legacy.Activity<string>, Activities.IActivity
    {
        [LegacyAttributes.ActivityInput(Key = Key)]
        [JsonConversion(MemberMappings = ["member_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload? Value { get; set; }

        protected override ValueTask<Legacy.ActivityTransition<string>> ExecuteAsync(Legacy.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The declaration is not the keyed implementation.");

        ValueTask<Activities.ActivityTransition> Activities.IActivity.ExecuteAsync(Activities.ActivityExecutionContext context) =>
            throw new InvalidOperationException("The declaration is not the keyed implementation.");
    }
}
