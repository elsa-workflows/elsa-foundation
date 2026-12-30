using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Expressions;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.JavaScript;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Serialization.Core;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Diagnostics;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Actors.Core;
using Native = Elsa.Workflows.Engine.Model;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Mapped workflows run on the Native model, and a Dispatch starts the artifact the host serves for its definition.</summary>
public sealed class MappedRunTests
{
    [Fact]
    public async Task A_declared_activity_runs_an_earlier_minor_pin_and_refuses_an_unregistered_major()
    {
        const string key = "Elsa.WriteLine";
        var descriptor = new Activities.ActivityDescriptor(key, "1.4.0", Activities.ActivityKind.Leaf,
            [new("text", "String", false)], [], ["Done"], [], null, false, Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Write Line"));
        var registration = new Activities.ActivityRegistration(typeof(Elsa.Activities.Primitives.Activities.WriteLine), descriptor, _ => new Elsa.Activities.Primitives.Activities.WriteLine());
        var registry = new Activities.ActivityRegistry([registration]);

        var earlier = Executable(Node("line", key, [Literal("text", "earlier minor")], version: "1.2.0"));
        var workflow = NativeExecutableMapper.Map(earlier, EngineHostCapabilities.All, null, activityRegistry: registry);
        using var output = new StringWriter();
        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions { ConsoleOutput = output });
        Assert.Equal(Contract.ActorStatus.Finished, turn.Status);
        Assert.Equal("earlier minor" + Environment.NewLine, output.ToString());

        var differentMajor = Executable(Node("line", key, [Literal("text", "different major")], version: "2.0.0"));
        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(differentMajor, EngineHostCapabilities.All, null, activityRegistry: registry));
        Assert.Equal("line", refused.Node);
        Assert.Contains("pinned version 2.0.0", refused.Reason, StringComparison.Ordinal);

        var incompatible = Executable(Node("line", key, [Literal("retiredText", "incompatible")], version: "1.2.0"));
        var invalidPin = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(incompatible, EngineHostCapabilities.All, null, activityRegistry: registry));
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
            (_, _) => throw new InvalidOperationException("A rejected pin cannot activate a class."))]);

        var refused = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(Executable(node), EngineHostCapabilities.All, null, activityRegistry: registry));

        Assert.Equal("producer", refused.Node);
        Assert.Contains("adds required input 'currency'", refused.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Elsa.Activities.SideEffectProfile.ReplaySafe, Activities.SideEffectProfile.External, true)]
    [InlineData(Elsa.Activities.SideEffectProfile.ReplaySafe, Activities.SideEffectProfile.ReplaySafe, false)]
    [InlineData(Elsa.Activities.SideEffectProfile.External, Activities.SideEffectProfile.ReplaySafe, false)]
    public void A_compatible_minor_must_preserve_the_pinned_replay_safety(
        Elsa.Activities.SideEffectProfile pinned, Activities.SideEffectProfile installed, bool refuses)
    {
        var node = InstalledActivityTests.Installed("producer", sideEffects: pinned, version: "1.0.0");
        var descriptor = new Activities.ActivityDescriptor(InstalledActivityTests.Alias, "1.1.0", Activities.ActivityKind.Leaf,
            [new("customerId", "String", false) { IsNullable = true }], [new("Customer", "Object", "customer")],
            ["Done", "Found"], [], null, false, installed, false, false, null, new("Get Customer")) { Result = new("Object") };
        var registration = new Activities.ActivityRegistration(descriptor,
            (_, _) => throw new InvalidOperationException("Mapping must not activate the installed activity."));
        var registry = new Activities.ActivityRegistry([registration]);
        var executable = Executable(node);

        if (refuses)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() =>
                NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry));
            Assert.Equal("producer", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            Assert.Contains("pinned replay-safe guarantee", refusal.Reason, StringComparison.Ordinal);
            return;
        }

        var workflow = NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry);
        Assert.Equal(installed == Activities.SideEffectProfile.External, workflow.Root.Hosted!.External);
    }

    [Theory]
    [InlineData("200", "Done", true)]
    [InlineData("Done", null, true)]
    [InlineData("Done", null, false)]
    public void A_minor_registration_checks_the_pinned_outcomes_derived_from_inputs(string authored, string? declared, bool literal)
    {
        const string key = "Acme.Webhook";
        var payload = JsonSerializer.SerializeToElement(new { type = key });
        var activation = new ActivityActivationRequirement(Elsa.Activities.ActivityRegistry.CatalogConsumer, key);
        var binding = literal ? Literal("statusCodes", new[] { authored }) : Request("statusCodes", "codes");
        string[] outcomes = declared is null ? [authored, "Unmatched"] : [declared, authored, "Unmatched"];
        var contract = new ActivityContract(key, "1.0.0", activation.DescriptorKind, payload,
            [new("statusCodes", "Status codes", new ValueTypeDescriptor("String", CollectionKind.List), false, false, false, null, ActivityValuePolicy.Default)],
            new(new("String"), true, ActivityValuePolicy.Default, []), outcomes, activation);
        var node = new ExecutableNode("hook", "hook", key, "1.0.0", new RuntimeActivityDescriptor(Elsa.Activities.ActivityRegistry.CatalogConsumer, "1", payload),
            new Dictionary<string, RuntimeInputBinding> { [binding.InputKey] = binding }, new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), activityContract: contract);
        var descriptor = new Activities.ActivityDescriptor(key, "1.1.0", Activities.ActivityKind.Leaf,
            [new("statusCodes", "String", false) { CollectionKind = "List" }], [], declared is null ? [] : [declared], [], null, false,
            Activities.SideEffectProfile.External, false, false, null, new("Webhook"))
        {
            Result = new("String"),
            ValueOutcomes = new("statusCodes", "Unmatched")
        };
        var registration = new Activities.ActivityRegistration(descriptor,
            (_, _) => throw new InvalidOperationException("Mapping cannot activate a class."));
        var registry = new Activities.ActivityRegistry([registration]);

        if (!literal)
        {
            var refusal = Assert.Throws<NativeMappingRefusedException>(() =>
                NativeExecutableMapper.Map(Executable(node), EngineHostCapabilities.All, null, activityRegistry: registry));
            Assert.Equal("hook", refusal.Node);
            Assert.True(refusal.IsRegistrationRefusal);
            Assert.Contains("requires an authored literal collection", refusal.Reason, StringComparison.Ordinal);
            return;
        }

        var workflow = NativeExecutableMapper.Map(Executable(node), EngineHostCapabilities.All, null, activityRegistry: registry);

        Assert.Equal(outcomes.Order(StringComparer.Ordinal), workflow.Root.Hosted!.Outcomes!.Order(StringComparer.Ordinal));
        Assert.Equal("1.0.0", workflow.Root.Hosted.PinnedVersion);
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, null)]
    [InlineData(false, true, null)]
    [InlineData(true, true, null)]
    [InlineData(true, true, "Retired")]
    [InlineData(true, true, "Unmatched")]
    public void The_installed_script_registration_preserves_declared_optional_outcomes(
        bool configured, bool earlierPin, string? missingOutcome)
    {
        const string key = Types.RunJavaScript;
        const string scriptInput = "script";
        const string outcomesInput = "possibleOutcomes";
        var services = new ServiceCollection();
        new WorkflowsEngineFeature().ConfigureServices(services);
        new Elsa.Activities.Scripting.ActivitiesScriptingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var descriptor = Assert.Single(registry.All, registration => registration.Descriptor.Type == key).Descriptor;
        Assert.True(Elsa.Primitives.Versioning.SemVer.TryParse(descriptor.Version, out var installed));
        var pin = earlierPin ? $"{installed.Major}.0.0-0" : descriptor.Version;
        const string consumer = Activities.ActivityRegistry.CatalogConsumer;
        var payload = JsonSerializer.SerializeToElement(descriptor with { Version = pin }, JsonBaseline.Options);
        var activation = new ActivityActivationRequirement(consumer, key);
        var bindings = new Dictionary<string, RuntimeInputBinding> { [scriptInput] = Literal(scriptInput, "return 1;") };
        if (configured)
            bindings.Add(outcomesInput, Literal(outcomesInput, new[] { "Approve", "Reject" }));
        string[] outcomes = configured ? ["Approve", missingOutcome ?? "Done", "Reject"] : ["Done"];
        var contract = new ActivityContract(key, pin, activation.DescriptorKind, payload,
            [new(scriptInput, "Script", new ValueTypeDescriptor("String"), true, false, false, null, ActivityValuePolicy.Default)],
            new(new(descriptor.Result!.Type), true, ActivityValuePolicy.Default, []), outcomes, activation);
        var node = new ExecutableNode("script", "script", key, pin,
            new RuntimeActivityDescriptor(consumer, "1", payload), bindings,
            new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(), activityContract: contract);
        var executable = Executable(node);

        Native.Workflow Map() => NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry);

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
        var registration = new Activities.ActivityRegistration(Describe("1.1.0", installedPath), (_, _) =>
        {
            activations++;
            return new ContactResultLeaf();
        });
        var registry = new EngineActivityRegistry([.. FixtureActivityRegistry(EngineHostCapabilities.All).All, registration], [], InstalledServices());
        Native.Workflow Map() => NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry);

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

    [Theory]
    [InlineData("Receipt", null, false, true)]
    [InlineData("$result", "receipt", false, true)]
    [InlineData("$result", "customer", false, false)]
    [InlineData("Customer", "receipt", false, false)]
    [InlineData("Receipt", null, true, true)]
    [InlineData("Customer", null, true, false)]
    public void An_older_class_is_refused_where_the_workflow_reads_an_output_that_it_lacks(string projection, string? member, bool isCaptured,
        bool isRefused)
    {
        const string key = "Acme.Contact";
        const string consumer = Activities.ActivityRegistry.CatalogConsumer;
        var older = new Activities.ActivityDescriptor(key, "1.0.0", Activities.ActivityKind.Leaf, [], [new("Customer", "Object", "customer")],
            ["Done"], [], null, false, Activities.SideEffectProfile.External, false, false, null, new("Contact")) { Result = new("Object") };
        var payload = JsonSerializer.SerializeToElement(older with { Version = "1.1.0" }, JsonBaseline.Options);
        var contract = new ActivityContract(key, "1.1.0", consumer, payload, [], new(new ValueTypeDescriptor("Object"), true, ActivityValuePolicy.Default,
            [new("Customer", "customer", new ValueTypeDescriptor("Object"), true, ActivityValuePolicy.Default),
             new("Receipt", "receipt", new ValueTypeDescriptor("Object"), true, ActivityValuePolicy.Default)]), ["Done"], new(consumer, key));
        // The workflow reads an output where a later node takes it as an input, or where the node itself saves it in a variable.
        var leaf = new ExecutableNode("contact", "contact", key, "1.1.0", consumer, payload,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), activityContract: contract,
            outputCaptures: isCaptured ? new Dictionary<string, RuntimeOutputCapture> { [projection] = Capture(projection, "kept") } : null);
        var read = isCaptured ? VariableRead("Value", "kept")
            : member is null ? Result("Value", "contact", projection) : ResultMember("Value", "contact", projection, member);
        var registry = new EngineActivityRegistry([.. FixtureActivityRegistry(EngineHostCapabilities.All).All, new(older, (_, _) => new ContactResultLeaf())], [], InstalledServices());

        var error = Record.Exception(() => NativeExecutableMapper.Map(
            Executable(Sequence("root", leaf, SetOutput("store", "observed", read)), Variable("kept", "kept")),
            EngineHostCapabilities.All, null, activityRegistry: registry));

        Assert.Equal(isRefused, error is not null);
        Assert.Equal(isRefused ? "Acme.Contact 1.0.0 has no output 'Receipt', which the workflow reads. Install a later version." : null,
            (error as NativeMappingRefusedException)?.Reason);
    }

    private sealed class ContactResultLeaf : Activities.Activity<JsonElement>
    {
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(JsonSerializer.SerializeToElement(new { name = "top", customer = new { name = "nested" } })));
    }

    [Theory]
    [InlineData("exact", null)]
    [InlineData("same", null)]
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
        var payload = JsonSerializer.SerializeToElement(pinned, JsonBaseline.Options);
        var contract = new ActivityContract(key, pinned.Version, consumer, payload,
            [new("label", "Label", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default)],
            new(new("Unit"), false, ActivityValuePolicy.Default, []), pinned.Outcomes, new(consumer, key), Elsa.Activities.SideEffectProfile.ReplaySafe);
        // Keep the optional input unbound, so admission must read the pinned contract to check it.
        var node = new ExecutableNode("notify", "notify", key, pinned.Version, consumer, payload,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), activityContract: contract);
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
        var registration = new Activities.ActivityRegistration(installed, (_, _) =>
        {
            calls++;
            return new NotifyLeaf();
        });
        var registry = new Activities.ActivityRegistry([registration]);
        Native.Workflow Map() => NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry);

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

    /// <summary>A refusal that another host doesn't share must not stop this one from starting.</summary>
    [Theory]
    [InlineData("1.0.0", false)]
    [InlineData("1.0.1", true)]
    public void What_an_older_host_refuses_is_for_a_host_with_the_later_release(string pinned, bool isForOtherHost)
    {
        var installed = new Activities.ActivityDescriptor("Acme.Notify", "1.0.0", Activities.ActivityKind.Leaf, [], [], ["Done"], [], null, false,
            Activities.SideEffectProfile.ReplaySafe, false, false, null, new("Notify"));
        var registry = new Activities.ActivityRegistry([new(installed, (_, _) => new NotifyLeaf())]);
        var executable = Executable(Node("notify", "Acme.Notify", captures: [Capture("$result", "missing")], version: pinned, displayName: "Notify"));

        var refusal = Assert.Throws<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry));

        Assert.Equal((isForOtherHost, "Notify"), (refusal.IsRegistrationRefusal, refusal.DisplayName));
    }

    /// <summary>
    /// While a cluster is upgraded host by host, an older class takes a workflow that a later release published, as long as every input
    /// that the release added has what publication writes for an input the author left out: its declared default, else
    /// nothing.
    /// </summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("priority", "does not preserve pinned input 'priority'")]
    [InlineData("urgent", "does not preserve pinned input 'urgent'")]
    [InlineData("retries", "does not preserve pinned input 'retries'")]
    public void An_older_class_takes_a_node_that_leaves_out_the_inputs_that_a_later_release_added(string? used, string? expectedRefusal)
    {
        const string key = "Acme.Notify";
        const string consumer = Activities.ActivityRegistry.CatalogConsumer;
        var text = new Activities.ActivityInputDescriptor("text", "String", false) { IsNullable = true };
        var later = new Activities.ActivityDescriptor(key, "1.1.0", Activities.ActivityKind.Leaf,
            [text, new("priority", "Int32", false) { IsNullable = true }, new("urgent", "Boolean", false), new("retries", "Int32", false)],
            [], ["Done"], [], null, false, Activities.SideEffectProfile.External, false, false, null, new("Notify"));
        var payload = JsonSerializer.SerializeToElement(later, JsonBaseline.Options);
        var contract = new ActivityContract(key, later.Version, consumer, payload,
            [
                new("text", "Text", new ValueTypeDescriptor("String"), false, true, false, null, ActivityValuePolicy.Default),
                new("priority", "Priority", new ValueTypeDescriptor("Int32"), false, true, false, null, ActivityValuePolicy.Default),
                new("urgent", "Urgent", new ValueTypeDescriptor("Boolean"), false, false, false, null, ActivityValuePolicy.Default),
                new("retries", "Retries", new ValueTypeDescriptor("Int32"), false, false, true, JsonSerializer.SerializeToElement(3), ActivityValuePolicy.Default)
            ],
            new(new("Unit"), false, ActivityValuePolicy.Default, []), later.Outcomes, new(consumer, key));
        var bindings = new Dictionary<string, RuntimeInputBinding>
        {
            ["text"] = LeftOut("text", "String"),
            ["priority"] = LeftOut("priority", "Int32"),
            ["urgent"] = LeftOut("urgent", "Boolean"),
            ["retries"] = Literal("retries", 3, "Int32")
        };
        if (used is not null) bindings[used] = used == "urgent" ? Literal(used, true, "Boolean") : Literal(used, 7, "Int32");
        var executable = Executable(new ExecutableNode("notify", "notify", key, later.Version, consumer, payload, bindings,
            new Dictionary<string, string>(), activityContract: contract));
        var older = new Activities.ActivityRegistry([new(later with { Version = "1.0.0", Inputs = [text] }, (_, _) => new NotifyLeaf())]);
        Native.Workflow Map() => NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: older);

        if (expectedRefusal is null)
        {
            Assert.Equal(["priority", "retries", "urgent"], Map().Root.Hosted!.UnusedInputs.Order(StringComparer.Ordinal));
            return;
        }

        var refusal = Assert.Throws<NativeMappingRefusedException>(Map);
        Assert.Contains(expectedRefusal, refusal.Reason, StringComparison.Ordinal);

        static RuntimeInputBinding LeftOut(string input, string alias) => new(input, new ValueTypeDescriptor(alias), SavedInline,
            RuntimeInputBindingSource.Literal, literal: ValueEnvelope.Absent(new ValueTypeDescriptor(alias), SavedInline));
    }

    /// <summary>During an upgrade, a run and its jobs go from a newer host to an older one with the inputs that the newer one saved.</summary>
    [Fact]
    public async Task An_older_host_runs_a_job_of_a_newer_host_without_the_input_that_it_lacks()
    {
        const string key = "Acme.Notify";
        const string consumer = Activities.ActivityRegistry.CatalogConsumer;
        var newer = new Activities.ActivityDescriptor(key, "1.1.0", Activities.ActivityKind.Leaf, [new("priority", "Int32", false) { IsNullable = true }], [],
            ["Done", "Sent"], [], null, false, Activities.SideEffectProfile.External, false, false, new(null, 0, null), new("Notify"));
        var payload = JsonSerializer.SerializeToElement(newer, JsonBaseline.Options);
        var contract = new ActivityContract(key, newer.Version, consumer, payload,
            [new("priority", "Priority", new ValueTypeDescriptor("Int32"), false, true, true, JsonSerializer.SerializeToElement(3), ActivityValuePolicy.Default)],
            new(new("Unit"), false, ActivityValuePolicy.Default, []), newer.Outcomes, new(consumer, key));
        var executable = Executable(new ExecutableNode("notify", "notify", key, newer.Version, consumer, payload,
            new Dictionary<string, RuntimeInputBinding> { ["priority"] = Literal("priority", 3, "Int32") }, new Dictionary<string, string>(), activityContract: contract));
        Native.Workflow MapOn(Activities.ActivityDescriptor installed) => NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null,
            activityRegistry: new Activities.ActivityRegistry([new(installed, (_, _) => new NotifyLeaf())]));
        var onNewer = MapOn(newer);
        var onOlder = MapOn(newer with { Version = "1.0.0", Inputs = [], Outcomes = ["Sent"] });
        var run = await NativeTurn.StartAsync(onNewer, new FixtureNativeOptions());
        var recipe = Assert.Single(run.Native.Waits).Value.Job!;
        Assert.Contains("priority", recipe.Arguments, StringComparison.Ordinal);
        using var services = new ServiceCollection().BuildServiceProvider();
        var invoker = new RegisteredLeafInvocation();
        var olderHost = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(onOlder), new FixtureNativeOptions
        {
            RunRegisteredLeaf = (call, token) => invoker.RunAsync(services, call, token)
        });

        var result = Assert.IsType<Native.BackgroundResult>(await olderHost.ExecuteJobAsync(
            new BackgroundJob(run.Instance.Ref, recipe.Key, recipe.Arguments), CancellationToken.None));

        Assert.Equal(("Sent", null), (result.Outcome, result.Fault));
        // A step that waits for a retry goes on only on the workflow that it was saved for.
        Assert.True(JsonNode.DeepEquals(Native.NativeRecoveryMaterial.Describe(onNewer), Native.NativeRecoveryMaterial.Describe(onOlder)));
    }

    private sealed class NotifyLeaf : Activities.IActivity
    {
        public ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(new Activities.ActivityTransition(Activities.ActivityTransitionKind.Complete, null, "Sent"));
    }

    [Fact]
    public void A_newer_switch_minor_accepts_an_outcome_pinned_from_its_structure()
    {
        var installed = FixtureActivityRegistry(EngineHostCapabilities.All).All.Single(registration => registration.Descriptor.Type == Types.Switch);
        var payload = JsonSerializer.SerializeToElement(new { type = Types.Switch });
        var activation = new ActivityActivationRequirement(Elsa.Activities.ActivityRegistry.CatalogConsumer, Types.Switch);
        var value = Literal("Value", "Approved", "String");
        var contract = new ActivityContract(Types.Switch, "1.0.0", activation.DescriptorKind, payload,
            [new("Value", "Value", new ValueTypeDescriptor("String"), false, false, false, null, ActivityValuePolicy.Default)],
            new(new(installed.Descriptor.Result!.Type), false, ActivityValuePolicy.Default, []), ["Default", "Break", "Approved"], activation);
        var structure = Structure("elsa.switch.structure", new { cases = new[] { new { match = "Approved", activity = (string?)null } }, @default = (string?)null }, "2.0.0");
        var node = new ExecutableNode("switch", "switch", Types.Switch, "1.0.0", new RuntimeActivityDescriptor(Elsa.Activities.ActivityRegistry.CatalogConsumer, "1", payload),
            new Dictionary<string, RuntimeInputBinding> { [value.InputKey] = value }, new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), activityContract: contract, structure: structure);
        var newer = new Activities.ActivityRegistration(installed.ImplementationType!, installed.Descriptor with { Version = "1.1.0" }, services => installed.Create(services));
        var workflow = NativeExecutableMapper.Map(Executable(node), EngineHostCapabilities.All, null,
            activityRegistry: new EngineActivityRegistry([newer], [], InstalledServices()));

        Assert.NotNull(workflow.Root.Hosted);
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
            (_, _) => throw new InvalidOperationException("Admission cannot invoke an activity."), unavailable);
        var registry = new EngineActivityRegistry([registration], []);
        var entry = Assert.Single(registry.All);
        Assert.Equal(unavailable, entry.Unavailable);

        var executable = Executable(Node("invoice", "Acme.Invoice", descriptorType: Activities.ActivityRegistry.CatalogConsumer));
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => forRun
            ? NativeExecutableMapper.MapForRun(executable, EngineHostCapabilities.All, null, registry)
            : NativeExecutableMapper.Map(executable, EngineHostCapabilities.All, null, activityRegistry: registry));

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
        new WorkflowsEngineFeature().ConfigureServices(services);
        new Elsa.Activities.Scheduling.ActivitiesSchedulingFeature().ConfigureServices(services);
        var shell = EngineHostCapabilities.All with { Schedules = canSchedule, Timers = false };
        services.AddSingleton(shell.ForActivities);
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
        var workflow = MapShipped(Executable(root, Variable("v-x", "x"), Variable("v-out", "out")));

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
        var capabilities = EngineHostCapabilities.All with { SupportsExpressionLanguage = language => language == "boundary-test" };
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(executable, capabilities));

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
        var capabilities = EngineHostCapabilities.All with { SupportsExpressionLanguage = _ => true };
        var refusal = Assert.Throws<NativeMappingRefusedException>(() => MapShipped(executable, capabilities));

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
        var capabilities = EngineHostCapabilities.All with { SupportsExpressionLanguage = adapter.SupportsLanguage };
        return await NativeTurn.StartAsync(MapShipped(executable, capabilities), new FixtureNativeOptions { Expressions = adapter });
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
        var workflow = MapShipped(Executable(root, Variable("v-out", "out")));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var warnings = new Warnings();
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            ValidateGraphOutput = (output, value) => EngineShellRuntime.IsValidGraphOutput(validator, output, value),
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
        var workflow = MapShipped(Executable(root, Variable("v-out", "out")));
        var services = new ServiceCollection();
        new ExpressionsFeature().ConfigureServices(services);
        new JavaScriptFeature().ConfigureServices(services);
        new JintFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var validator = new WorkflowExecutableInputValidator(new NumberTypes());

        var turn = await NativeTurn.StartAsync(workflow, new FixtureNativeOptions
        {
            ValidateGraphOutput = (output, value) => EngineShellRuntime.IsValidGraphOutput(validator, output, value),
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
    [InlineData("42.5", null)]
    [InlineData("null", null)]
    [InlineData("\"not a number\"", "activity.graph.output-invalid")]
    public async Task A_scoped_set_output_checks_the_evaluated_value(string amountJson, string? faultCode)
    {
        var graph = MappingStructureTests.Graph("approve", out _, amount: Request("amount", "amount"), outputType: "Double");
        var root = Sequence("root", graph, SetOutput("approved", "approved", VariableRead("value", "v-out")),
            SetOutput("legacy", "legacy", Literal("value", null)));
        var workflow = MapShipped(Executable(root, Variable("v-out", "out")));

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
        var workflow = MapShipped(Executable(root, Variable("v-item", "item"), Variable("v-position", "position"), Variable("v-index", "lastIndex")));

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
        return new FixtureNativeOptions { ValidateGraphOutput = (output, value) => EngineShellRuntime.IsValidGraphOutput(validator, output, value) };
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
        var child = MapShipped(ExecutableOf("child", "child", Sequence("empty")));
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
                return Native.ServedDefinition.By(child);
            }
        });

        var finished = await NativeTurn.StartAsync(model, selected);

        Assert.Equal([selected.Id], loads);
        Assert.Single(finished.Children);
        Assert.Same(replacement, registry.Get(selected.Id));
        Assert.Equal("expected", finished.Output?["value"]?.GetValue<string>());

        static Native.Workflow ExactPlan(string hash, string output)
        {
            var plan = Executable(Sequence("root", Node("dispatch", Types.Dispatch,
                [Literal("WorkflowDefinitionId", "child", "String"), Literal("WaitForCompletion", false, "Boolean")]), SetOutput("output", "value", Literal("value", output))));
            return MapShipped(new WorkflowExecutable(plan.Identity with { ArtifactHash = hash }, plan.RootActivity, plan.CreatedAt, plan.CompatibilityMetadata, plan.IncidentStrategy));
        }
    }

    [Fact]
    public async Task A_same_id_resolver_result_cannot_run_a_different_selected_executable()
    {
        var selected = new Native.Workflow("artifact", Native.Wf.SetOutput("out", "value", "selected")) { ExecutableSelection = "selected" };
        var replacement = new Native.Workflow(selected.Id, Native.Wf.SetOutput("out", "value", "different")) { ExecutableSelection = "different" };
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
        var selected = new Native.Workflow("artifact", Background("call")) { ExecutableSelection = "selected" };
        var replacement = new Native.Workflow(selected.Id, Background("wrong-node")) { ExecutableSelection = "different" };
        var first = await NativeTurn.StartAsync(selected, new FixtureNativeOptions());
        var recipe = Assert.Single(first.Native.Waits).Value.Job!;
        var args = JsonSerializer.Deserialize<Native.BackgroundArgs>(recipe.Arguments!)!;
        Assert.Equal(selected.ExecutableSelection, args.ExecutableSelection);
        var job = new BackgroundJob(first.Instance.Ref, recipe.Key, recipe.Arguments);
        var registry = new Native.WorkflowRegistry().Add(replacement);
        var model = new Native.NativeExecutionModel(registry, new FixtureNativeOptions
        {
            ResolveWorkflow = (_, _) => ValueTask.FromResult<Native.Workflow?>(selected),
            RunRegisteredLeaf = (call, _) => ValueTask.FromResult(new Native.Transition(Native.TransitionKind.Complete, call.Node))
        });

        var result = Assert.IsType<Native.BackgroundResult>(await model.ExecuteJobAsync(job, CancellationToken.None));

        Assert.Equal("call", result.Result?.GetValue<string>());
        Assert.Same(selected, registry.Get(selected.Id));

        static Native.Node Background(string id) => new(id, typeof(Native.RegisteredLeaf)) { Hosted = new Native.HostedActivityRef("Tests.Background") { Background = new() } };
    }

    private sealed record BackgroundJob(Contract.ActorRef Actor, string Key, string? Arguments) : Contract.IJob
    {
        public string AttemptId => "attempt";
        public int AttemptNumber => 1;
        public int FailedAttempts => 0;
        public long? Deadline => null;
    }

    [Fact]
    public async Task A_migration_uses_the_selected_runs_logical_definition_after_cold_material_resolution()
    {
        var source = new Native.Workflow("before", Wait(), definition: "logical")
            { ExecutableSelection = "first-material" };
        var canonical = new Native.Workflow(source.Id, source.Root, definition: "original-source")
            { ExecutableSelection = source.ExecutableSelection };
        var target = new Native.Workflow("after", Wait(), definition: source.Definition)
            { ExecutableSelection = "second-material" };
        var turn = await NativeTurn.StartAsync(source);
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(canonical).Add(target), new FixtureNativeOptions());

        var refusal = model.ValidateMigration(turn.Instance with { Definition = source.Definition }, turn.State, target.Id, out var selection);

        Assert.Null(refusal);
        Assert.Equal(target.ExecutableSelection, selection);

        static Native.Node Wait() => MapShipped(Executable(Node("wait", Types.Event,
            [Literal("EventName", "ready", "String"), Literal("CanStartWorkflow", false, "Boolean")]))).Root;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dispatch_starts_the_artifact_the_host_serves_for_its_definition(bool wait)
    {
        var workflow = MapShipped(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        // A publish lands between any two reads: a second read would see version 5.
        var reads = 0;
        var served = new FixtureNativeOptions
        {
            ServedWorkflow = id => id == "invoicing" ? Served(++reads == 1 ? "invoicing-artifact-4" : "invoicing-artifact-5") : Refused(id),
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
        var parent = MapShipped(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoice", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        var selected = MapShipped(ExecutableOf("invoice-id", "invoice", WriteLine("old", Literal("text", "old"))));
        var replacement = new Native.Workflow(selected.Id, Native.Wf.SetOutput("replacement", "value", "replaced"), definition: selected.Definition)
            { ExecutableSelection = "different material" };
        var registry = new Native.WorkflowRegistry().Add(parent).Add(selected);
        var model = new Native.NativeExecutionModel(registry, new FixtureNativeOptions
        {
            ServedWorkflow = _ =>
            {
                registry.Add(replacement);
                return Native.ServedDefinition.By(selected);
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
        var workflow = MapShipped(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "invoicing", "String"), Literal("WaitForCompletion", wait, "Boolean")])));
        var resolves = new List<string>();
        var publishing = new FixtureNativeOptions
        {
            ServedWorkflow = Refused,
            // A stored artifact of that id exists: the Dispatch still does not reach it.
            ResolveWorkflow = (id, _) =>
            {
                resolves.Add(id);
                return ValueTask.FromResult<Native.Workflow?>(MapShipped(ExecutableOf(id, id, WriteLine("w", Literal("text", "stored")))));
            },
        };

        var unknown = await NativeTurn.StartAsync(workflow, publishing);

        Assert.Empty(unknown.Children);
        Assert.Empty(resolves);
        Assert.Equal(Contract.ActorStatus.Faulted, unknown.Status);
        Assert.Equal((WorkflowTargetFault.Code, WorkflowTargetFault.NotPublished("invoicing")),
            (unknown.Output?["Code"]?.GetValue<string>(), unknown.Output?["Message"]?.GetValue<string>()));
    }

    [Fact]
    public async Task A_dispatch_of_an_artifact_the_registry_still_holds_faults_when_no_publication_serves_it()
    {
        var workflow = MapShipped(Executable(Node("dispatch", Types.Dispatch,
            [Literal("WorkflowDefinitionId", "helper@1", "String"), Literal("WaitForCompletion", true, "Boolean")])));
        var superseded = MapShipped(ExecutableOf("helper@1", "helper", WriteLine("w", Literal("text", "help"))));
        var model = new Native.NativeExecutionModel(new Native.WorkflowRegistry().Add(workflow).Add(superseded),
            new FixtureNativeOptions { ServedWorkflow = Refused });

        var turn = await NativeTurn.StartAsync(model, workflow);

        Assert.Empty(turn.Children);
        Assert.Equal((Contract.ActorStatus.Faulted, WorkflowTargetFault.Code), (turn.Status, turn.SubStatus));
    }

    private static Native.ServedDefinition Served(string artifact) =>
        Native.ServedDefinition.By(MapShipped(ExecutableOf(artifact, "invoicing", WriteLine("w", Literal("text", "served")))));

    private static Native.ServedDefinition Refused(string definition) =>
        Native.ServedDefinition.Refused(new(WorkflowTargetFault.Code, WorkflowTargetFault.NotPublished(definition)));
}
