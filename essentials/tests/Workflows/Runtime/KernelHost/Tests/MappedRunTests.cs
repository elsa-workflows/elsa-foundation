using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Serialization.Core;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.KernelHost.TestSupport;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Activities = Elsa.Activities;
using Contract = Kernel.Foundation.Contracts;
using Native = Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Mapped workflows run on the Native model, and a Dispatch starts the artifact the host serves for its definition.</summary>
public sealed class MappedRunTests
{
    [Fact]
    public async Task A_declared_activity_runs_an_earlier_minor_pin_and_refuses_an_unregistered_major()
    {
        const string key = "Elsa.WriteLine";
        var descriptor = new Activities.ActivityDescriptor(key, "1.4.0", Activities.ActivityKind.Leaf,
            [new("text", "String", false)], [], ["Done"], [], null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Write Line"));
        var registration = LegacyActivitySource.Register(new Activities.ActivityRegistration(descriptor,
            PrimitiveRegistrations[key].Create), typeof(Elsa.Activities.Primitives.Activities.WriteLine));
        var registry = new Activities.ActivityRegistry([registration]);

        var earlier = Executable(Node("line", key, [Literal("text", "earlier minor")], version: "1.2.0"));
        var workflow = NativeExecutableMapper.Map(earlier, KernelHostCapabilities.All, null, activityRegistry: registry);
        using var output = new StringWriter();
        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { ConsoleOutput = output });
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("earlier minor" + Environment.NewLine, output.ToString());

        var differentMajor = Executable(Node("line", key, [Literal("text", "different major")], version: "2.0.0"));
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(differentMajor, KernelHostCapabilities.All, null, activityRegistry: registry));
        Assert.Equal("line", refused.Node);
        Assert.Contains("pinned version 2.0.0", refused.Reason, StringComparison.Ordinal);

        var incompatible = Executable(Node("line", key, [Literal("retiredText", "incompatible")], version: "1.2.0"));
        var invalidPin = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(incompatible, KernelHostCapabilities.All, null, activityRegistry: registry));
        Assert.Contains("input 'retiredText'", invalidPin.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_compatible_minor_may_not_add_an_unbound_required_input(bool defaultDeclared)
    {
        var node = InstalledActivityTests.Installed("producer", version: "1.0.0");
        var descriptor = new Activities.ActivityDescriptor(InstalledActivityTests.Alias, "1.1.0", Activities.ActivityKind.Leaf,
            [new("customerId", "String", false) { IsNullable = true }, new("currency", "String", true) { DefaultValue = defaultDeclared ? JsonSerializer.SerializeToElement("USD") : null }],
            [new("Customer", "Object", "customer")], ["Done", "Found"], [], null, false,
            Activities.SideEffectProfile.External, false, false, null, new("Get Customer")) { Result = new("Object") };
        var registry = new Activities.ActivityRegistry([new Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("A rejected pin cannot activate a class."))]);

        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(Executable(node), KernelHostCapabilities.All, null, activityRegistry: registry));

        Assert.Equal("producer", refused.Node);
        Assert.Contains("adds required input 'currency'", refused.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SideEffectProfile.ReplaySafe, Activities.SideEffectProfile.External, true)]
    [InlineData(SideEffectProfile.ReplaySafe, Activities.SideEffectProfile.ReplaySafe, false)]
    [InlineData(SideEffectProfile.External, Activities.SideEffectProfile.ReplaySafe, false)]
    public void A_compatible_minor_must_preserve_the_pinned_replay_safety(
        SideEffectProfile pinned, Activities.SideEffectProfile installed, bool refuses)
    {
        var node = InstalledActivityTests.Installed("producer", sideEffects: pinned, version: "1.0.0");
        var descriptor = new Activities.ActivityDescriptor(InstalledActivityTests.Alias, "1.1.0", Activities.ActivityKind.Leaf,
            [new("customerId", "String", false) { IsNullable = true }], [new("Customer", "Object", "customer")],
            ["Done", "Found"], [], null, false, installed, false, false, null, new("Get Customer")) { Result = new("Object") };
        var registration = LegacyActivitySource.Register(new Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Mapping must not activate the installed activity.")),
            typeof(InstalledActivityTests.GetCustomer));
        var registry = new Activities.ActivityRegistry([registration]);
        var executable = Executable(node);

        if (refuses)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() =>
                NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry));
            Assert.Equal("producer", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            Assert.Contains("pinned replay-safe guarantee", refusal.Reason, StringComparison.Ordinal);
            return;
        }

        var workflow = NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(pinned == SideEffectProfile.External, workflow.Root.Hosted!.External);
    }

    [Theory]
    [InlineData("200", "Done", true)]
    [InlineData("Done", null, true)]
    [InlineData("Done", null, false)]
    public void A_minor_registration_checks_the_pinned_outcomes_derived_from_inputs(string authored, string? declared, bool literal)
    {
        const string key = "Acme.Webhook";
        var payload = JsonSerializer.SerializeToElement(new { typeAlias = key });
        var activation = new ActivityActivationRequirement(typeof(ClrActivityDescriptor).FullName!, key);
        var binding = literal ? Literal("statusCodes", new[] { authored }) : Request("statusCodes", "codes");
        string[] outcomes = declared is null ? [authored, "Unmatched"] : [declared, authored, "Unmatched"];
        var contract = new ActivityContract(key, "1.0.0", activation.DescriptorKind, payload,
            [new("statusCodes", "Status codes", new ValueTypeDescriptor("String", CollectionKind.List), false, false, false, null, ActivityValuePolicy.Default)],
            new(new("String"), true, ActivityValuePolicy.Default, []), outcomes, activation);
        var node = new ExecutableNode("hook", "hook", key, "1.0.0", new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload),
            new Dictionary<string, RuntimeInputBinding> { [binding.InputKey] = binding }, new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), activityContract: contract);
        var descriptor = new Activities.ActivityDescriptor(key, "1.1.0", Activities.ActivityKind.Leaf,
            [new("statusCodes", "String", false) { CollectionKind = "List" }], [], declared is null ? [] : [declared], [], null, false,
            Activities.SideEffectProfile.External, false, false, null, new("Webhook"))
        {
            Result = new("String"),
            ValueOutcomes = new("statusCodes")
        };
        var registration = LegacyActivitySource.Register(new Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Mapping cannot activate a class.")), typeof(InstalledActivityTests.GetCustomer));
        var registry = new Activities.ActivityRegistry([registration]);

        if (!literal)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() =>
                NativeExecutableMapper.Map(Executable(node), KernelHostCapabilities.All, null, activityRegistry: registry));
            Assert.Equal("hook", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            Assert.Contains("requires an authored literal collection", refusal.Reason, StringComparison.Ordinal);
            return;
        }

        var workflow = NativeExecutableMapper.Map(Executable(node), KernelHostCapabilities.All, null, activityRegistry: registry);

        Assert.Equal(outcomes, workflow.Root.Hosted!.Outcomes);
        Assert.Equal("1.0.0", workflow.Root.Hosted.PinnedVersion);
    }

    [Theory]
    [InlineData(false, false, null, false)]
    [InlineData(true, false, null, false)]
    [InlineData(false, true, null, false)]
    [InlineData(true, true, null, false)]
    [InlineData(true, true, "Retired", false)]
    [InlineData(true, true, "Unmatched", false)]
    [InlineData(true, false, null, true)]
    public void The_installed_script_registration_preserves_declared_optional_outcomes(
        bool configured, bool earlierPin, string? missingOutcome, bool wrongClrCarrier)
    {
        const string key = Types.RunJavaScript;
        const string scriptInput = "script";
        const string outcomesInput = "possibleOutcomes";
        var services = new ServiceCollection();
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        new Elsa.Activities.Scripting.ActivitiesScriptingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var descriptor = Assert.Single(registry.All, registration => registration.Descriptor.Type == key).Descriptor;
        Assert.True(Elsa.Primitives.Versioning.SemVer.TryParse(descriptor.Version, out var installed));
        var pin = earlierPin ? $"{installed.Major}.0.0-rc.1" : descriptor.Version;
        var payload = JsonSerializer.SerializeToElement(new { typeAlias = wrongClrCarrier ? "Foreign.Carrier" : key });
        var activation = new ActivityActivationRequirement(typeof(ClrActivityDescriptor).FullName!, key);
        var bindings = new Dictionary<string, RuntimeInputBinding> { [scriptInput] = Literal(scriptInput, "return 1;") };
        if (configured)
            bindings.Add(outcomesInput, Literal(outcomesInput, new[] { "Approve", "Reject" }));
        string[] outcomes = configured ? ["Approve", missingOutcome ?? "Done", "Reject"] : ["Done"];
        var contract = new ActivityContract(key, pin, activation.DescriptorKind, payload,
            [new(scriptInput, "Script", new ValueTypeDescriptor("String"), true, false, false, null, ActivityValuePolicy.Default)],
            new(new(descriptor.Result!.Type), true, ActivityValuePolicy.Default, []), outcomes, activation);
        var node = new ExecutableNode("script", "script", key, pin,
            new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload), bindings,
            new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(), activityContract: contract);
        var executable = Executable(node);

        Native.Workflow Map() => NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);

        if (wrongClrCarrier)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() => Map());
            Assert.Equal("script", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            return;
        }

        if (missingOutcome is not null)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() => Map());
            Assert.Equal("script", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            Assert.Contains($"pinned outcome '{missingOutcome}'", refusal.Reason, StringComparison.Ordinal);
            return;
        }

        var mapped = Map().Root.Hosted!;
        Assert.Equal(pin, mapped.PinnedVersion);
        Assert.Equal(outcomes, mapped.Outcomes.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("customer", "customer", "nested")]
    [InlineData("customer", "$", null)]
    [InlineData("customer", null, null)]
    [InlineData("$", null, "top")]
    [InlineData("$", "$", "top")]
    [InlineData("$", "customer", null)]
    public async Task A_newer_minor_preserves_the_pinned_output_path(string pinnedPath, string? installedPath, string? expectedName)
    {
        const string key = "Acme.Contact";
        const string consumer = Activities.ActivityRegistry.CatalogConsumer;
        Activities.ActivityDescriptor Describe(string version, string? path) => new(key, version, Activities.ActivityKind.Leaf, [],
            [new("Customer", "Object", path)], ["Done"], [], null, false, Activities.SideEffectProfile.External, false, false, null,
            new("Contact")) { Result = new("Object") };

        var payload = JsonSerializer.SerializeToElement(Describe("1.0.0", pinnedPath), JsonBaseline.Options);
        var result = new ActivityResultContract(new ValueTypeDescriptor("Object"), true, ActivityValuePolicy.Default,
            [new("Customer", pinnedPath, new ValueTypeDescriptor("Object"), true, ActivityValuePolicy.Default)]);
        var contract = new ActivityContract(key, "1.0.0", consumer, payload, [], result, ["Done"], new(consumer, key));
        var leaf = new ExecutableNode("contact", "contact", key, "1.0.0", consumer, payload,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), activityContract: contract);
        var executable = Executable(Sequence("root", leaf, SetOutput("store", "observed", Result("Value", "contact", "Customer"))));

        var activations = 0;
        var registration = new Activities.ActivityRegistration(Describe("1.1.0", installedPath), _ =>
        {
            activations++;
            return new ContactResultLeaf();
        });
        var registry = new KernelActivityRegistry([.. FixtureActivityRegistry(KernelHostCapabilities.All).All, registration], []);
        Native.Workflow Map() => NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);

        if (expectedName is null)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() => Map());
            Assert.Equal("contact", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            Assert.Contains("pinned output 'Customer'", refusal.Reason, StringComparison.Ordinal);
            Assert.Equal(0, activations);
            return;
        }

        var workflow = Map();
        Assert.Equal(0, activations);
        using var services = new ServiceCollection().BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation();
        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(services, call, token)
        });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(1, activations);
        Assert.Equal(expectedName, turn.Output?["observed"]?["name"]?.GetValue<string>());
    }

    private sealed class ContactResultLeaf : Activities.Activity<JsonElement>
    {
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(JsonSerializer.SerializeToElement(new { name = "top", customer = new { name = "nested" } })));
    }

    [Theory]
    [InlineData("exact", null)]
    [InlineData("same", null)]
    [InlineData("named enums", null)]
    [InlineData("empty descriptor", "Cannot read the pinned registered descriptor")]
    [InlineData("optional input", null)]
    [InlineData("additional outcome", null)]
    [InlineData("required input", "adds required input 'extra'")]
    [InlineData("removes input", "pinned input 'label'")]
    [InlineData("required label", "pinned input 'label'")]
    [InlineData("non-null label", "pinned input 'label'")]
    [InlineData("different type", "pinned input 'label'")]
    [InlineData("different shape", "pinned input 'label'")]
    [InlineData("drops outcome", "pinned outcome 'Sent'")]
    [InlineData("external", "pinned replay-safe guarantee")]
    public async Task A_resultless_registered_minor_preserves_the_pinned_declaration(string change, string? expectedRefusal)
    {
        const string key = "Acme.Notify";
        const string consumer = Activities.ActivityRegistry.CatalogConsumer;
        var label = new Activities.ActivityInputDescriptor("label", "String", false) { IsNullable = true };
        var pinned = new Activities.ActivityDescriptor(key, "1.0.0", Activities.ActivityKind.Leaf, [label],
            [], ["Done", "Sent"], [], null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Notify"));
        var options = JsonBaseline.CreateCopy();
        if (change == "named enums")
            options.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        var payload = change == "empty descriptor"
            ? JsonSerializer.SerializeToElement(new { })
            : JsonSerializer.SerializeToElement(pinned, options);
        // Keep the optional input unbound, so admission must read the stored descriptor to check it.
        var node = new ExecutableNode("notify", "notify", key, pinned.Version, consumer, payload,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>());
        Assert.Null(node.ActivityContract);
        var executable = Executable(node);

        var installed = pinned with { Version = change == "exact" ? "1.0.0" : "1.1.0" };
        installed = change switch
        {
            "optional input" => installed with { Inputs = [label, new("extra", "String", false)] },
            "additional outcome" => installed with { Outcomes = ["Done", "Sent", "Skipped"] },
            "required input" => installed with { Inputs = [label, new("extra", "String", true)] },
            "removes input" => installed with { Inputs = [] },
            "required label" => installed with { Inputs = [label with { Required = true }] },
            "non-null label" => installed with { Inputs = [label with { IsNullable = false }] },
            "different type" => installed with { Inputs = [label with { Type = "Boolean" }] },
            "different shape" => installed with { Inputs = [label with { CollectionKind = "List" }] },
            "drops outcome" => installed with { Outcomes = ["Done"] },
            "external" => installed with { SideEffects = Activities.SideEffectProfile.External },
            _ => installed
        };
        var calls = 0;
        var registration = new Activities.ActivityRegistration(installed, _ =>
        {
            calls++;
            return new NotifyLeaf();
        });
        var registry = new Activities.ActivityRegistry([registration]);
        Native.Workflow Map() => NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry);

        if (expectedRefusal is not null)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() => Map());
            Assert.Equal("notify", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            Assert.Contains(expectedRefusal, refusal.Reason, StringComparison.Ordinal);
            Assert.Equal(0, calls);
            return;
        }

        var workflow = Map();
        Assert.Equal("1.0.0", workflow.Root.Hosted!.PinnedVersion);
        Assert.Equal(0, calls);
        using var services = new ServiceCollection().BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation();
        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(services, call, token)
        });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(1, calls);
    }

    private sealed class NotifyLeaf : Activities.IActivity
    {
        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Activities.ActivityTransition(Activities.ActivityTransitionKind.Complete, null, "Sent"));
    }

    [Fact]
    public async Task A_newer_switch_minor_accepts_an_outcome_pinned_from_its_structure()
    {
        var payload = JsonSerializer.SerializeToElement(new { typeAlias = Types.Switch });
        var activation = new ActivityActivationRequirement(typeof(ClrActivityDescriptor).FullName!, Types.Switch);
        var value = Literal("Value", "Approved", "String");
        var contract = new ActivityContract(Types.Switch, "1.0.0", activation.DescriptorKind, payload,
            [new("Value", "Value", new ValueTypeDescriptor("String"), false, false, false, null, ActivityValuePolicy.Default)],
            new(new("Object"), true, ActivityValuePolicy.Default, []), ["Default", "Break", "Approved"], activation);
        var structure = Structure("elsa.switch.structure", new { cases = new[] { new { match = "Approved", activity = (string?)null } }, @default = (string?)null }, "2.0.0");
        var node = new ExecutableNode("switch", "switch", Types.Switch, "1.0.0", new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload),
            new Dictionary<string, RuntimeInputBinding> { [value.InputKey] = value }, new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), activityContract: contract, structure: structure);
        var descriptor = new Activities.ActivityDescriptor(Types.Switch, "1.1.0", Activities.ActivityKind.Composite,
            [new("Value", "String", false)], [], ["Default", "Break"], [], new("elsa.switch.structure", "2.0.0"), false,
            Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Switch")) { Result = new("Object") };
        var registration = PrototypeExecutableMapper.Register(new Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("The prototype executes the Switch.")), typeof(Native.Switch));
        var workflow = NativeExecutableMapper.Map(Executable(node), KernelHostCapabilities.All, null,
            activityRegistry: new Activities.ActivityRegistry([registration]));

        Assert.Equal("Approved", Assert.Single(workflow.Root.Cases).Label);
        Assert.Equal(Contract.ActorStatus.Finished, (await NativeTurn.StartAsync(workflow)).Status);
    }

    [Theory]
    [InlineData("definitionId", "activity-1", true)]
    [InlineData("definitionId", "another-activity", false)]
    [InlineData("unknown", "extra field", false)]
    public void A_placed_CLR_leaf_requires_an_exact_descriptor_stamp(string field, string value, bool admitted)
    {
        const string activity = "Acme.Invoice";
        const string version = "1.0.0";
        var stamps = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["definitionId"] = "activity-1",
            ["definitionVersionId"] = "version-1",
            ["version"] = version,
            ["templateHash"] = "template-1",
            ["sourceReferenceId"] = "source-1"
        };
        var metadata = stamps.ToDictionary(stamp => $"activity.{stamp.Key}", stamp => stamp.Value, StringComparer.Ordinal);
        stamps["typeAlias"] = activity;
        stamps[field] = value;
        var payload = JsonSerializer.SerializeToElement(stamps);
        var activation = new ActivityActivationRequirement(typeof(ClrActivityDescriptor).FullName!, activity);
        var contract = new ActivityContract(activity, version, activation.DescriptorKind, payload, [],
            new(new("Object"), false, ActivityValuePolicy.Default, []), ["Done"], activation);
        var node = new ExecutableNode("invoice", "invoice", activity, version,
            new RuntimeActivityDescriptor(WellKnownRuntimeActivityConsumers.ClrActivity, "1", payload),
            new Dictionary<string, RuntimeInputBinding>(), metadata, activityContract: contract);
        var descriptor = new Activities.ActivityDescriptor(activity, version, Activities.ActivityKind.Leaf,
            [], [], ["Done"], [], null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Invoice"));
        var registration = LegacyActivitySource.Register(new Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Mapping cannot activate a class.")), typeof(InstalledActivityTests.GetCustomer));
        var registry = new Activities.ActivityRegistry([registration]);

        if (!admitted)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() =>
                NativeExecutableMapper.Map(Executable(node), KernelHostCapabilities.All, null, activityRegistry: registry));
            Assert.True(refusal.IsRegistrationRefusal);
            return;
        }

        var workflow = NativeExecutableMapper.Map(Executable(node), KernelHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(typeof(Native.RegisteredLeaf), workflow.Root.Type);
        Assert.Equal(activity, workflow.Root.Hosted!.Activity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_registered_leaf_preserves_its_catalog_admission_refusal(bool forRun)
    {
        const string unavailable = "Compose invoice processing to use this activity.";
        var descriptor = new Activities.ActivityDescriptor("Acme.Invoice", "1.0.0", Activities.ActivityKind.Leaf,
            [], [], ["Done"], [], null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Invoice"));
        var registration = new Activities.ActivityRegistration(descriptor,
            _ => throw new InvalidOperationException("Admission cannot invoke an activity."), unavailable);
        var registry = new KernelActivityRegistry([registration], []);
        var entry = Assert.Single(registry.All);
        Assert.Equal(unavailable, entry.Unavailable);

        var executable = Executable(Node("invoice", "Acme.Invoice", descriptorType: Activities.ActivityRegistry.CatalogConsumer));
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => forRun
            ? NativeExecutableMapper.MapForRun(executable, KernelHostCapabilities.All, null, registry)
            : NativeExecutableMapper.Map(executable, KernelHostCapabilities.All, null, activityRegistry: registry));

        Assert.Equal(entry.Unavailable, refusal.Reason);
    }

    [Theory]
    [InlineData(Types.Timer, "Interval", "PT1M", "Timer", false)]
    [InlineData(Types.Timer, "Interval", "PT1M", "Timer", true)]
    [InlineData("Elsa.Cron", "Expression", "*/2 * * * * *", "Cron", false)]
    [InlineData("Elsa.Cron", "Expression", "*/2 * * * * *", "Cron", true)]
    public void Run_mapping_uses_the_installed_recurrence_factory_and_only_rechecks_schedule_capability(
        string type, string input, string value, string name, bool canSchedule)
    {
        var services = new ServiceCollection();
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature().ConfigureServices(services);
        var shell = KernelHostCapabilities.All with { Schedules = canSchedule, Timers = false };
        services.AddSingleton<IRuntimeActivityCapabilities>(shell);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var installed = Assert.Single(registry.All, entry => entry.Descriptor.Type == type);
        var executable = Executable(Node("trigger", type, [Literal(input, value)]));
        var reason = $"{name} triggers are unavailable on this host. Choose another workflow start.";
        Assert.Equal(canSchedule ? null : reason, installed.Unavailable);
        if (canSchedule)
            Assert.Same(installed, NativeExecutableMapper.Map(executable, shell, null, activityRegistry: registry).Root.Hosted!.ActivationRegistration);
        else
            Assert.Equal(reason, Assert.Throws<NativeMappingRefusedException>(() =>
                NativeExecutableMapper.Map(executable, shell, null, activityRegistry: registry)).Reason);

        var unavailableRun = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.MapForRun(executable, shell with { Schedules = false }, null, registry));
        Assert.Equal(reason, unavailableRun.Reason);

        var fireOnce = NativeExecutableMapper.MapForRun(executable, shell with { Schedules = true }, null, registry);
        Assert.Same(installed, fireOnce.Root.Hosted!.ActivationRegistration);
        Assert.Equal(canSchedule ? null : reason, installed.Unavailable);
        var missing = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.MapForRun(executable, shell with { Schedules = true }, null, new Activities.ActivityRegistry([])));
        Assert.True(missing.IsRegistrationRefusal);
    }

    [Fact]
    public async Task A_mapped_workflow_runs_to_its_end_on_the_native_model()
    {
        var root = Sequence("root",
            Set("set", "v-x", RequestMember("value", "Order", "amount")),
            Intrinsic("correlate", WorkflowIntrinsicKind.SetCorrelationId, null, RequestMember(WorkflowIntrinsicInputKeys.Value, "Order", "id")),
            Node("check", Types.If, [Literal("Condition", true, "Boolean")], Structure("elsa.if.structure", new { then = "yes", @else = "no" }),
                [Slot("If.Then", SetOutput("yes", "total", VariableRead("value", "v-x"))), Slot("If.Else", SetOutput("no", "total", Literal("value", 0)))]),
            StructureTestsGraph(),
            SetOutput("approved", "approved", VariableRead("value", "v-out")),
            Intrinsic("finish", WorkflowIntrinsicKind.Finish, null, Literal(WorkflowIntrinsicInputKeys.Outcome, "Approved", "String")));
        var workflow = MapPrototype(Executable(root, Variable("v-x", "x"), Variable("v-out", "out")));

        var turn = await NativeTurn.StartAsync(workflow, GraphOutputOptions(), input: new JsonObject { ["Order"] = new JsonObject { ["id"] = "order-42", ["amount"] = 12 } });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(12, turn.Output!["total"]!.GetValue<int>());
        // The GraphActivity's body set its variable from its input and assigned its output, which the capture read.
        Assert.Equal(7, turn.Output["approved"]!.GetValue<int>());
        Assert.Equal("order-42", turn.Labels[Native.NativeLabels.CorrelationId]);
    }

    [Theory]
    [InlineData(false, 34)]
    [InlineData(true, 12)]
    public async Task Reusable_JavaScript_defaults_and_outputs_run_in_the_closed_boundary(bool supplyNull, int expected)
    {
        var executable = ReusableExpressions("JavaScript", "args.seed * 2",
            "(args['computed-key'] ?? 0) + variables.local + (variables.outside === undefined ? 1 : 100)", supplyNull);
        var services = ExpressionServices();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(executable, provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(expected, turn.Output!["total"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("Int32", false)]
    [InlineData("Int32", true)]
    [InlineData("DateTime", false)]
    [InlineData("DateTime", true)]
    public async Task A_reusable_expression_default_preserves_null_for_an_authored_input(string alias, bool defaultOnNull)
    {
        var executable = ReusableExpressions("JavaScript", "null", "args['computed-key'] === null ? 17 : -1", defaultAlias: alias);
        var services = ExpressionServices();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(WithValuePolicies(executable, new(DefaultOnNull: defaultOnNull)), provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(17, turn.Output!["total"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("Int32", false)]
    [InlineData("Int32", true)]
    [InlineData("DateTime", false)]
    [InlineData("DateTime", true)]
    public async Task A_reusable_expression_mapping_preserves_null_for_an_authored_output(string alias, bool defaultOnNull)
    {
        var executable = ReusableExpressions("JavaScript", "17", "null", outputAlias: alias);
        var services = ExpressionServices();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(WithValuePolicies(executable, new(DefaultOnNull: defaultOnNull)), provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.True(Assert.IsType<JsonObject>(turn.Output).TryGetPropertyValue("total", out var value));
        Assert.Null(value);
    }

    [Fact]
    public async Task A_registered_test_language_runs_both_boundary_members_without_JavaScript()
    {
        var services = ExpressionServices();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        await using var provider = services.BuildServiceProvider();
        var executable = ReusableExpressions("boundary-test", "default", "output");

        var turn = await RunWithExpressions(executable, provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(33, turn.Output!["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_unused_default_does_not_require_its_language_to_be_installed()
    {
        var executable = ReusableExpressions("missing-default-language", "unused", "args['computed-key'] ?? 7",
            supplyNull: true, outputLanguage: "JavaScript");
        var services = ExpressionServices();
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(executable, provider);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(7, turn.Output!["total"]!.GetValue<int>());
    }

    [Fact]
    public async Task Duplicate_handler_registrations_fail_language_discovery()
    {
        var services = ExpressionServices();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        await using var provider = services.BuildServiceProvider();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunWithExpressions(ReusableExpressions("boundary-test", "default", "output"), provider));

        Assert.Contains("More than one portable expression handler is registered", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("boundary-test", "other", "sum")]
    [InlineData("other", "boundary-test", "computed-key")]
    public void A_missing_handler_refuses_publication_at_the_exact_boundary_member(string defaultLanguage, string outputLanguage, string member)
    {
        var executable = ReusableExpressions(defaultLanguage, "default", "output", outputLanguage: outputLanguage);
        var capabilities = KernelHostCapabilities.All with { SupportsExpressionLanguage = language => language == "boundary-test" };
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(executable, capabilities));

        Assert.Equal("calculator", refusal.Node);
        Assert.Equal(member, refusal.Input);
        Assert.Contains("no portable expression handler", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("boundary-test", "variable 'local' cannot use boundary-test on this host. Use a literal or an input.")]
    [InlineData("Variable", "The reusable activity's Variable binding is unsupported or invalid here.")]
    public void A_reusable_variables_initial_value_refuses_other_forms_and_says_why(string syntax, string reason)
    {
        var executable = ReusableExpressions("boundary-test", "default", "output", initialLanguage: syntax);
        var capabilities = KernelHostCapabilities.All with { SupportsExpressionLanguage = _ => true };
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapPrototype(executable, capabilities));

        Assert.Equal(("calculator", "local"), (refusal.Node, refusal.Input));
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("invalid", "output", "input default 'computed-key'")]
    [InlineData("default", "invalid", "output 'sum'")]
    public async Task An_incompatible_boundary_result_faults_the_named_member(string defaultSource, string outputSource, string member)
    {
        var services = ExpressionServices();
        services.AddScoped<IPortableExpressionHandler, BoundaryTestLanguage>();
        await using var provider = services.BuildServiceProvider();

        var turn = await RunWithExpressions(ReusableExpressions("boundary-test", defaultSource, outputSource), provider);

        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal("expression.failed", turn.Output!["Code"]!.GetValue<string>());
        Assert.Contains(member, turn.Output["Message"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private static ServiceCollection ExpressionServices()
    {
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        services.AddSingleton<IWellKnownTypeRegistry>(new NumberTypes());
        return services;
    }

    private static async Task<NativeTurn> RunWithExpressions(WorkflowExecutable executable, IServiceProvider services)
    {
        var adapter = new PortableNativeExpressions(() =>
        {
            var scope = services.CreateAsyncScope();
            return (scope.ServiceProvider, scope);
        });
        await adapter.LoadLanguagesAsync();
        var capabilities = KernelHostCapabilities.All with { SupportsExpressionLanguage = adapter.SupportsLanguage };
        return await NativeTurn.StartAsync(MapPrototype(executable, capabilities), new() { Expressions = adapter });
    }

    private static WorkflowExecutable ReusableExpressions(string language, string defaultSource, string outputSource, bool supplyNull = false,
        string? outputLanguage = null, string defaultAlias = "Int32", string outputAlias = "Int32", string? initialLanguage = null)
    {
        var type = new { alias = "Int32" };
        var descriptor = new
        {
            entryNodeId = "body",
            inputs = new object[]
            {
                new { referenceKey = "seed-key", name = "seed", type },
                new { referenceKey = "computed-key", name = "computed", type = new { alias = defaultAlias }, @default = new { syntax = language, value = defaultSource } },
            },
            variables = new[]
            {
                new { referenceKey = "local-key", name = "local", type, initialValue = new { syntax = initialLanguage ?? "Input", value = new { referenceKey = "seed-key" } } },
            },
            outputs = new[] { new { referenceKey = "sum", type = new { alias = outputAlias } } },
            outputMappings = new[]
            {
                new { outputReferenceKey = "sum", source = new { syntax = outputLanguage ?? language, value = new { inputBinding = "referenceKey", source = outputSource } } },
            },
        };
        var seed = Literal("seed-key", 11, "Int32");
        var graph = Node("calculator", "Acme.Calculator", supplyNull ? [seed, Literal("computed-key", null, "Int32")] : [seed],
            slots: [Slot("activity-graph", Sequence("body"))], captures: [Capture("sum", "result")],
            descriptorType: "elsa.graph-activity", descriptor: descriptor);
        return Executable(Sequence("root", graph, SetOutput("return", "total", VariableRead("value", "v-result"))),
            Variable("v-result", "result"), Variable("v-outside", "outside", 99, "Int32"));
    }

    private sealed class BoundaryTestLanguage : IPortableExpressionHandler, IAsyncDisposable
    {
        public string Language => "Boundary-Test";

        public async ValueTask DisposeAsync() => await Task.Yield();

        public ValueTask<JsonElement> EvaluateAsync(ExpressionEvaluationRequest request)
        {
            Assert.Equal("Int32", request.Definition.ResultType.Alias);
            Assert.True(request.Capabilities.IsBindingReadonly);
            var args = request.ArgumentValues();
            if (request.Definition.Source == "default")
            {
                Assert.Equal(["seed"], args.Keys);
                Assert.Null(request.VariableReader);
                return ValueTask.FromResult(JsonSerializer.SerializeToElement(args["seed"].GetInt32() * 2));
            }
            if (request.Definition.Source == "invalid")
                return ValueTask.FromResult(JsonSerializer.SerializeToElement("not an integer"));

            Assert.Equal(["local"], request.VariableReader!.CandidateNames);
            Assert.Equal(ExpressionVariableReadOutcome.Missing, request.VariableReader.Read("outside").Outcome);
            return ValueTask.FromResult(JsonSerializer.SerializeToElement(args["computed-key"].GetInt32() +
                request.VariableReader.Read("local").Value.GetInt32()));
        }
    }

    [Fact]
    public async Task A_script_in_a_reusable_activitys_body_reads_the_variables_the_body_sees()
    {
        // Spec 1222 FR-008: placement marks a body's script without candidates, and every read it makes, named or
        // computed, is served from the body's variables. The body sets total from its input (7). The workflow's own
        // variable is not visible in the body, so it reads undefined, with a VF-READ-001 warning (FR-011).
        var script = Expression("value", "JavaScript", "variables.total + variables['to' + 'tal'] + (variables.out === undefined ? 1 : 100)", "Int32",
            fallback: new VariableReadFallback([]));
        var root = Sequence("root", Set("seed", "v-out", Literal("value", 50, "Int32")),
            MappingStructureTests.Graph("approve", out _, assigned: script), SetOutput("approved", "approved", VariableRead("value", "v-out")));
        var workflow = MapPrototype(Executable(root, Variable("v-out", "out")));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var warnings = new Warnings();
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());

        var turn = await NativeTurn.StartAsync(workflow, new()
        {
            ValidateGraphOutput = (output, value) => KernelShellRuntime.IsValidGraphOutput(validator, output, value),
            Expressions = new PortableNativeExpressions(() => (provider, new NoLifetime()), warnings),
            UseStructuralJournal = true,
        });

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal(15, turn.Output!["approved"]!.GetValue<int>());
        Assert.Equal(["VF-READ-001:out"], warnings.Reported.Select(warning => $"{warning.Code}:{warning.Details!["variable"]}"));
        // #6795: the warning is also recorded on the execution of the step that evaluated the script.
        var recorded = Assert.Single(turn.Recorded, entry => entry.ValueKind == JsonValueKind.Object && entry.GetProperty("Kind").GetInt32() == 7);
        Assert.Equal(("VF-READ-001", "Warning", "out"), (recorded.GetProperty("Code").GetString(), recorded.GetProperty("Severity").GetString(),
            recorded.GetProperty("Details").GetProperty("variable").GetString()));
        Assert.False(string.IsNullOrEmpty(recorded.GetProperty("Frame").GetString()));
    }

    [Fact]
    public async Task A_placed_body_sets_its_own_variable_and_labels_the_calling_instance()
    {
        // Spec 1244 FR-005 and FR-008 (#6737): a body as placement leaves it. The Set's target, the pinned read
        // and the plain read carry the placed boundary's id as the scope of the body's own variable. The body sets total
        // from its input (7), doubles it, and correlates and names the instance that called it.
        var pinned = new Dictionary<string, ExpressionParameterBinding> { ["variables.total"] = new VariableExpressionParameterBinding("approve", "v-total", ExpressionParameterSurfaces.Variables) };
        var steps = Sequence("steps",
            Intrinsic("double", WorkflowIntrinsicKind.Set, new RuntimeVariableReference("v-total", "approve"),
                Expression(WorkflowIntrinsicInputKeys.Value, "JavaScript", "variables.total * 2", "Int32", parameters: pinned)),
            Intrinsic("correlate", WorkflowIntrinsicKind.SetCorrelationId, null, Literal(WorkflowIntrinsicInputKeys.Value, "order-7", "String")),
            Intrinsic("name", WorkflowIntrinsicKind.SetInstanceName, null, Literal(WorkflowIntrinsicInputKeys.Value, "Order 7", "String")));
        var root = Sequence("root",
            MappingStructureTests.Graph("approve", out _, assigned: VariableRead("value", "v-total", scope: "approve"), inner: steps),
            SetOutput("approved", "approved", VariableRead("value", "v-out")));
        var workflow = MapPrototype(Executable(root, Variable("v-out", "out")));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());

        var turn = await NativeTurn.StartAsync(workflow, new()
        {
            ValidateGraphOutput = (output, value) => KernelShellRuntime.IsValidGraphOutput(validator, output, value),
            Expressions = new PortableNativeExpressions(() => (provider, new NoLifetime()), new Warnings()),
        });

        Assert.True(turn.Status == Contract.ActorStatus.Finished, turn.Output?.ToJsonString());
        Assert.Equal(14, turn.Output!["approved"]!.GetValue<int>());
        Assert.Equal("order-7", turn.Labels[Native.NativeLabels.CorrelationId]);
        Assert.Equal("Order 7", turn.Labels[Native.NativeLabels.InstanceName]);
    }

    internal sealed class Warnings : IExecutionWarningSink
    {
        public List<ExecutionWarning> Reported { get; } = [];
        public void Report(ExecutionWarning warning) => Reported.Add(warning);
    }

    internal sealed class NoLifetime : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false, "null", "activity.graph.output-null")]
    [InlineData(false, "42.5", null)]
    [InlineData(true, "null", null)]
    [InlineData(false, "\"not a number\"", "activity.graph.output-invalid")]
    public async Task A_scoped_set_output_checks_the_evaluated_value(bool isNullable, string amountJson, string? faultCode)
    {
        var graph = MappingStructureTests.Graph("approve", out _, isNullable: isNullable, amount: Request("amount", "amount"), outputType: "Double");
        var root = Sequence("root", graph, SetOutput("approved", "approved", VariableRead("value", "v-out")),
            SetOutput("legacy", "legacy", Literal("value", null)));
        var workflow = MapPrototype(Executable(root, Variable("v-out", "out")));

        var turn = await NativeTurn.StartAsync(workflow, GraphOutputOptions(), input: new JsonObject { ["amount"] = JsonNode.Parse(amountJson) });

        if (faultCode is not null)
        {
            Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
            Assert.Equal(faultCode, turn.Output?["Code"]?.GetValue<string>());
            return;
        }

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        var output = Assert.IsType<JsonObject>(turn.Output);
        Assert.True(output.TryGetPropertyValue("approved", out var assigned));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(amountJson), assigned));
        Assert.True(output.TryGetPropertyValue("legacy", out var legacy));
        Assert.Null(legacy);
    }

    [Fact]
    public async Task Console_activities_write_to_their_own_model_output()
    {
        var workflow = Native.Wf.Workflow("console", Native.TestWf.Sequence("root",
            Native.TestWf.WriteLine("line", "first"), Native.TestWf.WriteLines("lines", Native.Binding.Literal(new[] { "second", "third" }))));
        using var first = new StringWriter();
        using var second = new StringWriter();

        await Task.WhenAll(NativeTurn.StartAsync(workflow, new FixtureNativeOptions { ConsoleOutput = first }),
            NativeTurn.StartAsync(workflow, new FixtureNativeOptions { ConsoleOutput = second }));

        var expected = string.Join(Environment.NewLine, ["first", "second", "third", ""]);
        Assert.Equal(expected, first.ToString());
        Assert.Equal(expected, second.ToString());
    }

    [Fact]
    public async Task A_loop_body_reads_its_item_and_index_on_the_native_model()
    {
        var root = Sequence("root",
            Node("each", Types.ForEach, [Literal("Collection", new[] { "a", "b", "c" })], Structure("elsa.foreach.structure", new { body = "item-body" }),
                [Slot("ForEach.Body", Sequence("item-body",
                    Set("item", "v-item", VariableRead("value", "currentItem", scope: "each")),
                    Set("position", "v-position", VariableRead("value", "currentIndex", scope: "each"))))]),
            Node("count", Types.For, [Literal("Start", 0, "Int32"), Literal("End", 4, "Int32")], Structure("elsa.for.structure", new { body = "pass" }),
                [Slot("For.Body", Set("pass", "v-index", VariableRead("value", "index", scope: "count")))]),
            SetOutput("item-out", "item", VariableRead("value", "v-item")),
            SetOutput("position-out", "position", VariableRead("value", "v-position")),
            SetOutput("index-out", "index", VariableRead("value", "v-index")));
        var workflow = MapPrototype(Executable(root, Variable("v-item", "item"), Variable("v-position", "position"), Variable("v-index", "lastIndex")));

        var turn = await NativeTurn.StartAsync(workflow);

        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("c", turn.Output!["item"]!.GetValue<string>());
        Assert.Equal(2, turn.Output["position"]!.GetValue<int>());
        Assert.Equal(3, turn.Output["index"]!.GetValue<int>());
    }

    private static ExecutableNode StructureTestsGraph() => MappingStructureTests.Graph("approve", out _);

    internal static Native.NativeExecutionOptions GraphOutputOptions()
    {
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());
        return new() { ValidateGraphOutput = (output, value) => KernelShellRuntime.IsValidGraphOutput(validator, output, value) };
    }

    private sealed class NumberTypes : IWellKnownTypeRegistry
    {
        private static readonly IReadOnlyDictionary<string, Type> Types = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["Int32"] = typeof(int),
            ["Double"] = typeof(double),
            ["DateTime"] = typeof(DateTime)
        };

        public void RegisterType(Type type, string alias) => throw new NotSupportedException();
        public bool TryGetAlias(Type type, out string alias) => throw new NotSupportedException();
        public bool TryGetType(string alias, out Type type) => Types.TryGetValue(alias, out type!);
        public IEnumerable<Type> ListTypes() => Types.Values;
        public string GetAliasOrDefault(Type type) => type.Name;
        public Type GetTypeOrDefault(string alias) => Types.GetValueOrDefault(alias, typeof(object));
        public bool TryGetTypeOrDefault(string alias, out Type type) => TryGetType(alias, out type);
    }

    [Fact]
    public async Task A_selected_turn_reloads_its_exact_plan_and_keeps_it_when_the_registry_changes_again()
    {
        var selected = ExactPlan("selected", "expected");
        var replacement = ExactPlan("replacement", "wrong");
        var child = Native.Wf.Workflow("child", Native.TestWf.Sequence("empty"));
        var registry = new Native.WorkflowRegistry().Add(replacement);
        var loads = new List<string>();
        var model = new Native.NativeExecutionModel(registry, new FixtureNativeOptions
        {
            ResolveWorkflow = (id, _) =>
            {
                loads.Add(id);
                return ValueTask.FromResult<Native.Workflow?>(selected);
            },
            ServedWorkflow = _ =>
            {
                registry.Add(replacement);
                return Native.ServedDefinition.FromWorkflow(child);
            }
        });

        var finished = await NativeTurn.StartAsync(model, selected);

        Assert.Equal([selected.Id], loads);
        Assert.Single(finished.Children);
        Assert.Same(replacement, registry.Get(selected.Id));
        Assert.Equal("expected", finished.Output?["value"]?.GetValue<string>());

        static Native.Workflow ExactPlan(string selection, string output) => new("same-id", Native.TestWf.Sequence("root",
            Native.TestWf.Dispatch("dispatch", "child", wait: false), Native.Wf.SetOutput("output", "value", output)))
            { ExecutableSelection = selection };
    }

    [Fact]
    public async Task A_same_id_resolver_result_cannot_run_a_different_selected_executable()
    {
        var selected = new Native.Workflow("artifact", Native.TestWf.WriteLine("out", "selected")) { ExecutableSelection = "selected" };
        var replacement = new Native.Workflow(selected.Id, Native.TestWf.WriteLine("out", "different")) { ExecutableSelection = "different" };
        var registry = new Native.WorkflowRegistry();
        var model = new Native.NativeExecutionModel(registry, new FixtureNativeOptions
        {
            ResolveWorkflow = (_, _) => ValueTask.FromResult<Native.Workflow?>(replacement)
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => NativeTurn.StartAsync(model, selected));

        Assert.Equal("The exact executable selected for this workflow is unavailable.", error.Message);
        Assert.False(registry.Contains(selected.Id));
    }

    [Fact]
    public async Task A_background_job_reloads_the_identity_in_its_retained_recipe()
    {
        var selected = new Native.Workflow("artifact", Native.TestWf.Call("call", "expected")) { ExecutableSelection = "selected" };
        var replacement = new Native.Workflow(selected.Id, Native.TestWf.Call("wrong-node", "wrong")) { ExecutableSelection = "different" };
        var first = await NativeTurn.StartAsync(selected);
        var recipe = Assert.Single(first.Native.Waits).Value.Job!;
        var args = JsonSerializer.Deserialize<Native.BackgroundArgs>(recipe.Arguments!)!;
        Assert.Equal(selected.ExecutableSelection, args.ExecutableSelection);
        var job = new BackgroundJob(first.Instance.Ref, recipe.Key, recipe.Arguments);
        var registry = new Native.WorkflowRegistry().Add(replacement);
        var model = new Native.NativeExecutionModel(registry, new FixtureNativeOptions
        {
            ResolveWorkflow = (_, _) => ValueTask.FromResult<Native.Workflow?>(selected)
        });

        var result = Assert.IsType<Native.BackgroundResult>(await model.ExecuteJobAsync(job, CancellationToken.None));

        Assert.Equal("answer of expected", result.Result?.GetValue<string>());
        Assert.Same(selected, registry.Get(selected.Id));
    }

    private sealed record BackgroundJob(Contract.ActorRef Actor, string Key, string? Arguments) : Contract.IJob
    {
        public string AttemptId => "attempt";
        public int AttemptNumber => 1;
        public long? Deadline => null;
    }

    [Fact]
    public async Task A_migration_uses_the_selected_runs_logical_definition_after_cold_material_resolution()
    {
        var source = new Native.Workflow("before", Native.TestWf.Event("wait", "ready"), definition: "logical")
            { ExecutableSelection = "first-material" };
        var canonical = new Native.Workflow(source.Id, source.Root, definition: "original-source")
            { ExecutableSelection = source.ExecutableSelection };
        var target = new Native.Workflow("after", Native.TestWf.Event("wait", "ready"), definition: source.Definition)
            { ExecutableSelection = "second-material" };
        var turn = await NativeTurn.StartAsync(source);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(canonical).Add(target));

        var refusal = model.ValidateMigration(turn.Instance with { Definition = source.Definition }, turn.State, target.Id, out var selection);

        Assert.Null(refusal);
        Assert.Equal(target.ExecutableSelection, selection);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_starts_the_artifact_the_host_serves_for_its_definition(bool wait)
    {
        var workflow = MapPrototype(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        // A publish lands between any two reads: a second read would see version 5.
        var reads = 0;
        var served = new FixtureNativeOptions
        {
            ServedWorkflow = id => id == "invoicing" ? Native.ServedDefinition.By(++reads == 1 ? "invoicing-artifact-4" : "invoicing-artifact-5") : Native.ServedDefinition.None,
        };

        var resolved = await NativeTurn.StartAsync(workflow, served);
        var unresolved = await NativeTurn.StartAsync(workflow);

        // Read once, and that answer checked and started the child.
        Assert.Equal(1, reads);
        var (start, detached) = Assert.Single(resolved.Children);
        Assert.Equal(("invoicing-artifact-4", !wait), (start.Workflow, detached));
        // A host that serves no publications starts the id itself.
        Assert.Equal("invoicing", Assert.Single(unresolved.Children).Start.Workflow);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_keeps_the_identity_from_its_exact_served_selection(bool wait)
    {
        var parent = MapPrototype(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoice", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        var selected = MapPrototype(ExecutableOf("invoice-id", "invoice", WriteLine("old", Literal("text", "old"))));
        var replacement = new Native.Workflow(selected.Id, new Native.Node("replacement", typeof(Native.WriteLine)), definition: selected.Definition)
            { ExecutableSelection = "different material" };
        var registry = new Native.WorkflowRegistry().Add(parent).Add(selected);
        var model = new Native.NativeExecutionModel(registry, new FixtureNativeOptions
        {
            ServedWorkflow = _ =>
            {
                registry.Add(replacement);
                return Native.ServedDefinition.FromWorkflow(selected);
            }
        });

        var (start, detached) = Assert.Single((await NativeTurn.StartAsync(model, parent)).Children);
        Assert.Equal((selected.Id, selected.Definition, selected.ExecutableSelection, !wait),
            (start.Workflow, start.Definition, start.ExecutableSelection, detached));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_of_a_definition_the_host_does_not_publish_faults_before_a_child_starts(bool wait)
    {
        var workflow = MapPrototype(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        var resolves = new List<string>();
        var publishing = new FixtureNativeOptions
        {
            ServedWorkflow = _ => Native.ServedDefinition.None,
            // A stored artifact of that id exists: the Dispatch still does not reach it.
            ResolveWorkflow = (id, _) =>
            {
                resolves.Add(id);
                return ValueTask.FromResult<Native.Workflow?>(MapPrototype(ExecutableOf(id, id, WriteLine("w", Literal("text", "stored")))));
            },
        };

        var unknown = await NativeTurn.StartAsync(workflow, publishing);

        Assert.Empty(unknown.Children);
        Assert.Empty(resolves);
        Assert.Equal(Contract.ActorStatus.Faulted, unknown.Status);
        Assert.Equal(("dispatch.unpublished", "Dispatch Workflow names definition 'invoicing', which is not published on this host. Publish it, then run the workflow again."),
            (unknown.Output?["Code"]?.GetValue<string>(), unknown.Output?["Message"]?.GetValue<string>()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_of_a_definition_several_channels_serve_without_a_default_faults(bool wait)
    {
        var workflow = MapPrototype(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { ServedWorkflow = _ => Native.ServedDefinition.SeveralServe });

        Assert.Empty(turn.Children);
        Assert.Equal(Contract.ActorStatus.Faulted, turn.Status);
        Assert.Equal(("dispatch.ambiguous", "Definition 'invoicing' is published in several channels and none is 'default'. Publish it to the default channel."),
            (turn.Output?["Code"]?.GetValue<string>(), turn.Output?["Message"]?.GetValue<string>()));
    }

    [Fact]
    public async Task A_dispatch_of_a_workflow_the_registry_holds_starts_it_on_a_publishing_host()
    {
        var workflow = MapPrototype(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "helper", "String"), Literal("WaitForCompletion", true, "Boolean")])));
        var helper = MapPrototype(ExecutableOf("helper", "helper", WriteLine("w", Literal("text", "help"))));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow).Add(helper),
            new FixtureNativeOptions { ServedWorkflow = _ => Native.ServedDefinition.None });

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Equal("helper", Assert.Single(turn.Children).Start.Workflow);
    }
}
