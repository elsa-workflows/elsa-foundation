using System.Text.Json;
using Elsa.Activities.Bpmn;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Design.Reconciliation.Clr.Contracts;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Graph.Runtime;
using Elsa.Activities.Graph.Runtime.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using Activities = Elsa.Activities;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class ClassRegistrationPublicationTests
{
    [Fact]
    public async Task The_class_owned_catalog_preserves_Complete_and_the_two_disabled_BPMN_entries()
    {
        var services = new ServiceCollection().AddLogging();
        new GraphActivitiesRuntimeHostingFeature().ConfigureServices(services);
        new ActivitiesBpmnFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        new ClrActivityReconciliationFeature().ConfigureServices(services);
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var provider = scope.ServiceProvider;
        var registry = provider.GetRequiredService<Activities.IActivityRegistry>();
        var declarations = provider.GetServices<RuntimeActivityRegistration>().ToArray();
        var actual = (await provider.GetRequiredService<ClrActivityReconciliationSource>().Read(default)).ToArray();

        Assert.Equal(3, actual.Length);
        Assert.DoesNotContain(declarations, declaration => declaration.ActivityType == typeof(Complete));
        Assert.Equal(2, declarations.Length);
        Assert.Single(provider.GetServices<IActivityTriggerStimulusProvider>());
        Assert.Single(provider.GetServices<IRecurringTriggerScheduleProvider>());
        var withoutLegacyDeclarations = await ReadCatalog(registry);
        Assert.Equal(RowJson(actual), RowJson(withoutLegacyDeclarations));

        var baselineServices = new ServiceCollection().AddLogging();
        baselineServices.AddSingleton(new RuntimeActivityRegistration(typeof(Complete)));
        new ActivitiesBpmnFeature().ConfigureServices(baselineServices);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(baselineServices);
        using var baselineRoot = baselineServices.BuildServiceProvider();
        using var baselineScope = baselineRoot.CreateScope();
        var legacyRegistry = baselineScope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        Assert.Equal(RowJson(await ReadCatalog(legacyRegistry)), RowJson(actual));

        // Use the real composed declarations and descriptors with factories that fail if the projector calls them.
        var withForbiddenFactories = new Activities.ActivityRegistry(registry.All.Select(entry =>
            new Activities.ActivityRegistration(entry.ImplementationType!, entry.Descriptor, _ => throw new InvalidOperationException("Catalog activation."),
                entry.Unavailable, entry.KeyPrefix)));
        Assert.Equal(RowJson(actual), RowJson(await ReadCatalog(withForbiddenFactories)));

        var complete = Assert.Single(registry.All, item => item.Descriptor.Type == "Elsa.Complete");
        var process = Assert.Single(registry.All, item => item.Descriptor.Type == "Elsa.BpmnProcess");
        var decision = Assert.Single(registry.All, item => item.Descriptor.Type == "Elsa.BpmnDecision");
        Assert.Same(typeof(Complete), complete.ImplementationType);
        Assert.Equal(nameof(Complete.ComputedOutcome), complete.FindInputMember("computedOutcome")?.Name);
        Assert.Equal(Activities.ActivityKind.Leaf, complete.Descriptor.Kind);
        Assert.Null(complete.Descriptor.Structure);
        Assert.Null(complete.Unavailable);
        Assert.Equal(["Done"], complete.Descriptor.Outcomes);
        Assert.Equal(["activity-definition-graph"], complete.Descriptor.Presentation.Palette?.ResourceKinds);
        var computed = Assert.Single(complete.Descriptor.Inputs, input => input.Key == "computedOutcome");
        Assert.True(computed.OmitNullLiteral);
        Assert.Equal("Computed outcome", computed.DisplayName);

        const string bpmnReason = "This host cannot execute BPMN activities on the workflow kernel. Choose a workflow activity instead.";
        Assert.Equal(bpmnReason, process.Unavailable);
        Assert.Equal(bpmnReason, decision.Unavailable);
        Assert.Equal("elsa.bpmn.structure", process.Descriptor.Structure?.Kind);
        Assert.Null(decision.Descriptor.Structure);

        Assert.All(actual, row =>
        {
            Assert.Equal(WellKnownRuntimeActivityConsumers.ClrActivity, row.ProviderKey);
            Assert.Equal("2", row.ProviderSchemaVersion);
            Assert.Equal(WellKnownRuntimeActivityConsumers.ClrActivity, row.ConsumerKey);
            Assert.Equal("1", row.ConsumerSchemaVersion);
            Assert.IsType<ClrActivityDescriptor>(row.Descriptor);
        });
        Assert.Equal(["Outcome", "Outcomes", "ComputedOutcome"],
            actual.Single(row => row.ActivityTypeKey == "Elsa.Complete").Inputs.Select(input => input.Name));
        Assert.Equal(["CanStartWorkflow"],
            actual.Single(row => row.ActivityTypeKey == "Elsa.BpmnProcess").Inputs.Select(input => input.Name));
        Assert.Equal(["Outcome"],
            actual.Single(row => row.ActivityTypeKey == "Elsa.BpmnDecision").Inputs.Select(input => input.Name));

        var opaque = new Activities.ActivityRegistration(complete.Descriptor, _ => throw new InvalidOperationException("Catalog activation."));
        var lookalike = Assert.Single(await ReadCatalog(new Activities.ActivityRegistry([opaque]), declarations));
        Assert.Equal(Activities.ActivityRegistry.CatalogConsumer, lookalike.ConsumerKey);
        Assert.Equal("1", lookalike.ProviderSchemaVersion);

        async Task<ActivityVersionReconciliationModel[]> ReadCatalog(Activities.IActivityRegistry registrations,
            RuntimeActivityRegistration[]? installed = null)
        {
            var scanner = provider.GetRequiredService<IClrAssemblyScanner>();
            var options = provider.GetRequiredService<IOptions<ClrReconciliationOptions>>();
            var source = new ClrActivityReconciliationSource(scanner, options, installed, registrations);
            return (await source.Read(default)).ToArray();
        }

        static string RowJson(IEnumerable<ActivityVersionReconciliationModel> rows) =>
            JsonSerializer.Serialize(rows.OrderBy(row => row.ActivityTypeKey), JsonBaseline.Options);
    }

    [Fact]
    public async Task Class_owned_Complete_keeps_the_inline_hash_and_original_structural_placement_refusal()
    {
        var activity = typeof(Complete);
        var services = new ServiceCollection().AddLogging();
        new GraphActivitiesRuntimeHostingFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registered = Assert.Single(scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>().All);
        // The existing compiler fixture deliberately freezes the published pin at 1.0.0.
        var frozen = new Activities.ActivityRegistration(activity, registered.Descriptor with { Version = "1.0.0" },
            _ => throw new InvalidOperationException("Publication activation."));
        var newer = new Activities.ActivityRegistration(frozen.Descriptor with { Version = "1.0.1" },
            _ => throw new InvalidOperationException("Publication activation."));
        var registry = new Activities.ActivityRegistry([frozen, newer]);
        Assert.Same(newer, registry.Find(registered.Descriptor.Type, "1.0.0"));
        var node = SecretBindingCompilerFixture.Node(activity);
        var baseline = await SecretBindingCompilerFixture.CompileAsync(node, [activity]);

        // Supply the class-backed catalog separately so no well-known CLR type alias of Complete is installed in this compiler.
        var catalogRow = SecretBindingCompilerFixture.ClrActivityVersion(activity);
        catalogRow.Definition = new Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition
        {
            Id = catalogRow.DefinitionId, ActivityTypeKey = registered.Descriptor.Type, Category = "Test"
        };
        var exact = await SecretBindingCompilerFixture.CompileAsync(node, [], otherVersions: [catalogRow], installedRegistry: registry);
        Assert.Equal("sha256:2a0fb48013c1ce5775fb4bb5af6920a4a377507478d5189e146da7adaa50b50d", exact.Identity.ArtifactHash);
        Assert.Equal(baseline.Identity.ArtifactHash, exact.Identity.ArtifactHash);
        Assert.Null(exact.RootActivity.Structure);

        var background = node with { ExecutionPlacement = ActivityExecutionPlacement.Background };
        var baselineRefusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => SecretBindingCompilerFixture.CompileAsync(background, [activity]));
        var exactRefusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => SecretBindingCompilerFixture.CompileAsync(background, [], otherVersions: [catalogRow], installedRegistry: registry));
        Assert.Equal(baselineRefusal.Message, exactRefusal.Message);
        Assert.Contains("VF-BG-001 (C1)", exactRefusal.Message, StringComparison.Ordinal);

        var opaque = new Activities.ActivityRegistration(frozen.Descriptor, _ => throw new InvalidOperationException("Publication activation."));
        var noFacts = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => SecretBindingCompilerFixture.CompileAsync(background, [], otherVersions: [catalogRow],
                installedRegistry: new Activities.ActivityRegistry([opaque])));
        Assert.NotEqual(exactRefusal.Message, noFacts.Message);
    }

    [Fact]
    public void The_ordinary_publishing_feature_passes_the_composed_registry_to_the_compiler()
    {
        var services = Activities.ActivityServiceCollectionExtensions.AddActivity<RenamedInput>(new ServiceCollection());
        new Elsa.Workflows.Publishing.WorkflowsPublishingFeature().ConfigureServices(services);
        services.AddSingleton<IWellKnownTypeRegistry>(TestWellKnownTypeRegistry.Create());
        services.AddSingleton<Elsa.Workflows.Design.Core.Contracts.IActivityStructureService>(
            new Elsa.Workflows.Design.Core.Services.DefaultActivityStructureService([]));
        services.AddSingleton<IRuntimeDurableValueStorageDriverRegistry>(
            new Elsa.Workflows.Runtime.Services.Values.RuntimeDurableValueStorageDriverRegistry(
                [new Elsa.Workflows.Runtime.Services.Values.JsonRuntimeDurableValueStorageDriver()]));
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();

        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var compiler = scope.ServiceProvider.GetRequiredService<Elsa.Workflows.Publishing.Services.ExecutableNodeCompiler>();
        Assert.Same(registry, compiler.InstalledRegistry);
    }

    [Fact]
    public async Task Ordinary_registered_input_uses_the_class_member_rule_before_activation()
    {
        var services = Activities.ActivityServiceCollectionExtensions.AddActivity<RenamedInput>(new ServiceCollection());
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All);
        var input = Assert.Single(registration.Descriptor.Inputs);
        var catalog = SecretBindingCompilerFixture.ActivityVersion(registration.Descriptor.Type, Activities.ActivityRegistry.CatalogConsumer,
            JsonSerializer.SerializeToElement(registration.Descriptor, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            [new InputDefinition(input.Key, input.Key, TypeReferenceFactory.FromClrType(typeof(Payload), TypeAliasConvention.CanonicalAlias),
                null, input.Key, null, true)]);
        var property = registration.FindInputMember(input.Key);
        Assert.Equal(nameof(RenamedInput.Value), property?.Name);

        var executable = await CompileAsync(registry, """{"member_name":"preserved"}""");
        var value = executable.RootActivity.InputBindings[input.Key].Literal!.InlineValue!.Value;
        Assert.Equal("preserved", Assert.IsType<Payload>(JsonConversionContract.For(typeof(Payload), property).Read(value, typeof(Payload))).Name);

        const string invalid = """{"member_name":[17]}""";
        var refusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(registry, invalid));
        Assert.Contains("VF-COER-001", refusal.Message, StringComparison.Ordinal);
        var opaque = new Activities.ActivityRegistry([new Activities.ActivityRegistration(registration.Descriptor,
            _ => throw new InvalidOperationException("Publication activation."))]);
        await CompileAsync(opaque, invalid);

        // A live same-major replacement supplies its own type-only input policy, even when the pinned class remains installed.
        var newer = new Activities.ActivityRegistration(typeof(PlainReplacement), registration.Descriptor with { Version = "1.1.0" },
            _ => throw new InvalidOperationException("Publication activation."));
        var compatible = new Activities.ActivityRegistry([registration, newer]);
        Assert.Same(newer, compatible.Find(registration.Descriptor.Type, registration.Descriptor.Version));
        var replaced = await CompileAsync(compatible, """{"type_name":"replacement"}""");
        Assert.Equal("replacement", replaced.RootActivity.InputBindings[input.Key].Literal!.InlineValue!.Value.GetProperty("type_name").GetString());

        var droppingInput = new Activities.ActivityRegistration(newer.Descriptor with { Inputs = [] },
            _ => throw new InvalidOperationException("Publication activation."));
        var pinRefusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(
            new Activities.ActivityRegistry([registration, droppingInput]), """{"type_name":"replacement"}"""));
        Assert.Contains("does not preserve pinned input 'payload-custom'", pinRefusal.Message, StringComparison.Ordinal);

        var keyedPolicy = new Activities.ActivityRegistration(typeof(RenamedInput), registration.Descriptor,
            _ => throw new InvalidOperationException("Publication activation."), hasOpaqueFactory: true);
        var keyedRefusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => CompileAsync(new Activities.ActivityRegistry([keyedPolicy]), """{"member_name":"cannot bind"}"""));
        Assert.Contains("VF-COER-001", keyedRefusal.Message, StringComparison.Ordinal);
        Assert.Contains("has member conversion without a class-bound factory", keyedRefusal.ToString(), StringComparison.Ordinal);
        var keyedNullRefusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(
            () => CompileAsync(new Activities.ActivityRegistry([keyedPolicy]), "null"));
        Assert.Contains("has member conversion without a class-bound factory", keyedNullRefusal.ToString(), StringComparison.Ordinal);

        async Task<WorkflowExecutable> CompileAsync(Activities.IActivityRegistry installed, string json) =>
            await SecretBindingCompilerFixture.CompileAsync(
                new ActivityNode("renamed-member", catalog.Id,
                    [new ArgumentState(input.Key, ArgumentValue.FromClr(JsonSerializer.Deserialize<JsonElement>(json), "Literal"), null, null, null, null)], []),
                [typeof(Payload)], otherVersions: [catalog], installedRegistry: installed);
    }

    [Theory]
    [InlineData(nameof(RenamedInput.Unannotated))]
    [InlineData("legacy-only")]
    public void Missing_declared_input_members_do_not_fall_back_to_CLR_aliases(string key)
    {
        var services = Activities.ActivityServiceCollectionExtensions.AddActivity<RenamedInput>(new ServiceCollection());
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>().All);
        var types = TestWellKnownTypeRegistry.Create();
        types.RegisterType(typeof(Payload), TypeAliasConvention.CanonicalAlias(typeof(Payload)));
        var compiler = new Elsa.Workflows.Publishing.Services.RuntimeInputBindingCompiler(types)
            .WithConversionBoundary(typeof(RenamedInput), null, "alias-fixture", registration);
        var input = new InputDefinition(key, key, TypeReferenceFactory.FromClrType(typeof(Payload), TypeAliasConvention.CanonicalAlias),
            null, key, null, true);
        var literal = new ArgumentState(key, ArgumentValue.FromClr(
            JsonSerializer.Deserialize<JsonElement>("""{"type_name":"kept"}"""), "Literal"), null, null, null, null);

        Assert.Null(registration.FindInputMember(key));
        var result = compiler.CompileAll("alias-fixture", [input], [literal]);
        var value = result[key].Literal!.InlineValue!.Value;
        Assert.Equal("kept", value.GetProperty("type_name").GetString());
    }

    [Activities.Activity("Tests.RenamedInput")]
    [Activities.Version("1.0.0")]
    public sealed class RenamedInput : Activities.Activity<string>
    {
        public RenamedInput() => throw new InvalidOperationException("Publication activation.");

        [Activities.ActivityInput(Key = "payload-custom")]
        [JsonConversion(MemberMappings = ["member_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload? Value { get; set; }

        [JsonConversion(MemberMappings = ["unannotated_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload? Unannotated { get; set; }

        [Elsa.Activities.Runtime.Core.Attributes.ActivityInput(Key = "legacy-only")]
        [JsonConversion(MemberMappings = ["legacy_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload? LegacyOnly { get; set; }

        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    public sealed class PlainReplacement : Activities.Activity<string>
    {
        [Activities.ActivityInput(Key = "payload-custom")]
        public Payload? Value { get; set; }
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    [JsonConversion(MemberMappings = ["type_name=Name"])]
    public sealed class Payload
    {
        public string Name { get; set; } = "";
    }
}
