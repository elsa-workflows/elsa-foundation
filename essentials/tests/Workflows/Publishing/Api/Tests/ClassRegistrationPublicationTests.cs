using System.Text.Json;
using Elsa.Activities.Bpmn;
using Elsa.Activities.Compensation;
using Elsa.Activities.Compensation.Activities;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Flowchart;
using Elsa.Activities.Sequence;
using Elsa.Activities.Primitives;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Design.Reconciliation.Clr.Contracts;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Graph.Runtime;
using Elsa.Activities.Graph.Runtime.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Scheduling;
using Elsa.Activities.Scripting;
using Elsa.Activities.Scripting.Activities;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using Activities = Elsa.Activities;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;
using Do = Elsa.Activities.Do.Activities.Do;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using For = Elsa.Activities.For.Activities.For;
using ForEach = Elsa.Activities.ForEach.Activities.ForEach;
using If = Elsa.Activities.If.Activities.If;
using Parallel = Elsa.Activities.Parallel.Activities.Parallel;
using SequenceActivity = Elsa.Activities.Sequence.Activities.Sequence;
using Switch = Elsa.Activities.Switch.Activities.Switch;
using While = Elsa.Activities.While.Activities.While;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class ClassRegistrationPublicationTests
{
    [Fact]
    public async Task Class_owned_Parallel_preserves_the_CLR_catalog_row_and_hash()
    {
        var legacy = await CatalogRow(collection => collection.AddSingleton(new RuntimeActivityRegistration(typeof(Parallel))));
        var current = await CatalogRow(collection => new ActivitiesControlFlowFeature().ConfigureServices(collection));

        Assert.IsType<ClrActivityDescriptor>(current.Descriptor);
        Assert.Equal(ClrAssemblyScanner.ProviderKey, current.ConsumerKey);
        Assert.Equal(JsonSerializer.Serialize(legacy, JsonBaseline.Options), JsonSerializer.Serialize(current, JsonBaseline.Options));
        Assert.Equal(CatalogHash(legacy), CatalogHash(current));

        static async Task<ActivityVersionReconciliationModel> CatalogRow(Action<IServiceCollection> configure)
        {
            var services = new ServiceCollection().AddLogging();
            configure(services);
            new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
            new ClrActivityReconciliationFeature().ConfigureServices(services);
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<ClrActivityReconciliationSource>();
            return Assert.Single(await catalog.Read(default), row => row.ActivityTypeKey == "Elsa.Parallel");
        }

        static string CatalogHash(ActivityVersionReconciliationModel row)
        {
            var definition = new ActivityDefinitionModel("parallel", row.ActivityTypeKey, row.Category ?? string.Empty,
                row.DisplayName, row.Description);
            var version = new ActivityDefinitionVersionModel("parallel-version", row.Version, definition.Id, row.ProviderKey,
                row.ProviderSchemaVersion, row.ConsumerKey, row.ConsumerSchemaVersion,
                JsonSerializer.SerializeToElement(row.Descriptor, JsonBaseline.Options), "CLR", "parallel-catalog",
                definition, row.Inputs, row.Outputs, row.DesignFacets, row.ExecutionType, string.Empty);
            return new DefaultActivityDefinitionHasher().Hash(definition, version);
        }
    }

    [Theory]
    [InlineData(typeof(If), "Elsa.If")]
    [InlineData(typeof(While), "Elsa.While")]
    [InlineData(typeof(Do), "Elsa.Do")]
    [InlineData(typeof(For), "Elsa.For")]
    [InlineData(typeof(Switch), "Elsa.Switch")]
    [InlineData(typeof(ForEach), "Elsa.ForEach")]
    [InlineData(typeof(SequenceActivity), "Elsa.Sequence")]
    [InlineData(typeof(FlowchartActivity), "Elsa.Flowchart")]
    [InlineData(typeof(RunJavaScript), RunJavaScript.ActivityType)]
    public async Task Class_owned_activity_keeps_its_CLR_catalog_row_and_hash(Type activity, string key)
    {
        var previous = await ReadCatalog(services => services.AddSingleton(new RuntimeActivityRegistration(activity)));
        var current = await ReadCatalog(ConfigureInstalled);

        Assert.IsType<ClrActivityDescriptor>(current.Descriptor);
        Assert.Equal(ClrAssemblyScanner.ProviderKey, current.ConsumerKey);
        Assert.Equal(JsonSerializer.Serialize(previous, JsonBaseline.Options), JsonSerializer.Serialize(current, JsonBaseline.Options));
        Assert.Equal(Hash(previous), Hash(current));

        static void ConfigureInstalled(IServiceCollection services)
        {
            new ActivitiesControlFlowFeature().ConfigureServices(services);
            new ActivitiesSequenceFeature().ConfigureServices(services);
            new ActivitiesFlowchartFeature().ConfigureServices(services);
            new ActivitiesPrimitivesFeature().ConfigureServices(services);
            new KernelActivitiesSchedulingFeature().ConfigureServices(services);
            new ActivitiesScriptingFeature().ConfigureServices(services);
        }

        async Task<ActivityVersionReconciliationModel> ReadCatalog(Action<IServiceCollection> configure)
        {
            var services = new ServiceCollection().AddLogging();
            configure(services);
            new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
            new ClrActivityReconciliationFeature().ConfigureServices(services);
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var catalog = scope.ServiceProvider.GetRequiredService<ClrActivityReconciliationSource>();
            return Assert.Single(await catalog.Read(default), row => row.ActivityTypeKey == key);
        }
    }

    [Fact]
    public async Task An_activity_the_host_cannot_run_keeps_its_catalog_row()
    {
        var available = await ReadDelay(new());
        var unavailable = await ReadDelay(new(Timers: false));

        Assert.Null(available.Refusal);
        Assert.Equal("Delay is unavailable on this host. Wait for an event or an HTTP request instead.", unavailable.Refusal);
        Assert.Equal(Hash(available.Row), Hash(unavailable.Row));

        static async Task<(ActivityVersionReconciliationModel Row, string? Refusal)> ReadDelay(Activities.ActivityRuntimeCapabilities capabilities)
        {
            var services = new ServiceCollection().AddLogging().AddSingleton(capabilities);
            new KernelActivitiesSchedulingFeature().ConfigureServices(services);
            new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
            new ClrActivityReconciliationFeature().ConfigureServices(services);
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var row = Assert.Single(await scope.ServiceProvider.GetRequiredService<ClrActivityReconciliationSource>().Read(default),
                row => row.ActivityTypeKey == "Elsa.Delay");
            var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
            return (row, registry.Find(row.ActivityTypeKey, row.Version)?.Unavailable);
        }
    }

    [Theory]
    [InlineData(typeof(Confirm), "Elsa.Confirm")]
    [InlineData(typeof(Compensate), "Elsa.Compensate")]
    [InlineData(typeof(CompensationScope), "Elsa.CompensationScope")]
    public async Task Compensation_declarations_keep_their_CLR_catalog_and_refuse_kernel_execution(Type activity, string key)
    {
        const string reason = "Compensation is unavailable on the workflow kernel. Replace this activity to publish the workflow.";
        using var baselineRoot = Build(services => services.AddSingleton(new RuntimeActivityRegistration(activity, _ => reason)));
        using var installedRoot = Build(services => new ActivitiesCompensationFeature().ConfigureServices(services));
        using var baseline = baselineRoot.CreateScope();
        using var installed = installedRoot.CreateScope();
        var provider = installed.ServiceProvider;
        var registry = provider.GetRequiredService<Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, entry => entry.Descriptor.Type == key);
        var previousRegistry = baseline.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var previous = Assert.Single(previousRegistry.All);
        Assert.DoesNotContain(provider.GetServices<RuntimeActivityRegistration>(), declaration => declaration.ActivityType == activity);
        Assert.Same(activity, registration.ImplementationType);
        Assert.Null(registration.BindingImplementationType);
        Assert.Equal(previous.Descriptor.Version, registration.Descriptor.Version);
        Assert.Equal(JsonSerializer.Serialize(previous.Descriptor), JsonSerializer.Serialize(registration.Descriptor));
        Assert.Equal(reason, registration.Unavailable);

        var oldRow = await ReadRow(baseline.ServiceProvider);
        var newRow = await ReadRow(provider);
        Assert.IsType<ClrActivityDescriptor>(newRow.Descriptor);
        Assert.Equal(JsonSerializer.Serialize(oldRow, JsonBaseline.Options), JsonSerializer.Serialize(newRow, JsonBaseline.Options));
        Assert.Equal(Hash(oldRow), Hash(newRow));

        var catalogRow = SecretBindingCompilerFixture.ClrActivityVersion(activity, version: registration.Descriptor.Version);
        catalogRow.DescriptorPayload = JsonSerializer.SerializeToElement(newRow.Descriptor, JsonBaseline.Options);
        catalogRow.Definition = new Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition
        {
            Id = catalogRow.DefinitionId, ActivityTypeKey = key, Category = "Test"
        };
        var executable = await SecretBindingCompilerFixture.CompileAsync(SecretBindingCompilerFixture.Node(activity), [],
            otherVersions: [catalogRow], installedRegistry: registry);
        var store = new InMemoryWorkflowExecutableStore();
        await store.SaveAsync(executable);
        var refusal = await Assert.ThrowsAsync<NativeMappingRefusedException>(() =>
            NativeExecutableMapper.MapStoredAsync(store, registry, executable.Identity.ArtifactId).AsTask());
        Assert.Equal((executable.RootActivity.ExecutableNodeId, reason), (refusal.Node, refusal.Reason));
        Assert.Equal(reason, Assert.Throws<InvalidOperationException>(() => registration.Create(provider)).Message);

        static ServiceProvider Build(Action<IServiceCollection> configure)
        {
            var services = new ServiceCollection().AddLogging();
            configure(services);
            new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
            new ClrActivityReconciliationFeature().ConfigureServices(services);
            return services.BuildServiceProvider();
        }

        async Task<ActivityVersionReconciliationModel> ReadRow(IServiceProvider services) =>
            Assert.Single(await services.GetRequiredService<ClrActivityReconciliationSource>().Read(default),
                row => row.ActivityTypeKey == key);
    }

    private static string Hash(ActivityVersionReconciliationModel row)
    {
        var definition = new ActivityDefinitionModel("control-flow", row.ActivityTypeKey, row.Category ?? string.Empty,
            row.DisplayName, row.Description);
        var version = new ActivityDefinitionVersionModel("control-flow-version", row.Version, definition.Id, row.ProviderKey,
            row.ProviderSchemaVersion, row.ConsumerKey, row.ConsumerSchemaVersion,
            JsonSerializer.SerializeToElement(row.Descriptor, JsonBaseline.Options), "CLR", "control-flow-catalog",
            definition, row.Inputs, row.Outputs, row.DesignFacets, row.ExecutionType, string.Empty);
        return new DefaultActivityDefinitionHasher().Hash(definition, version);
    }

    [Theory]
    [InlineData(nameof(For.Start))]
    [InlineData(nameof(For.End))]
    [InlineData(nameof(For.Step))]
    public async Task The_installed_For_refuses_secret_bindings_on_its_persisted_inputs(string input)
    {
        var services = new ServiceCollection().AddLogging();
        new ActivitiesControlFlowFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var provider = scope.ServiceProvider;
        var registry = provider.GetRequiredService<Activities.IActivityRegistry>();
        var structures = new DefaultActivityStructureService(provider.GetServices<IActivityStructureHandler>());
        var row = SecretBindingCompilerFixture.ClrActivityVersion(typeof(For), includeDeclaredInputDefaults: true,
            registry.All.Single(registration => registration.Descriptor.Type == "Elsa.For").Descriptor.Version);
        row.Definition = new Elsa.Activities.Design.Persistence.Core.Entities.ActivityDefinition
        {
            Id = row.DefinitionId, ActivityTypeKey = "Elsa.For", Category = "Test"
        };
        var node = SecretBindingCompilerFixture.Node(typeof(For), SecretBindingCompilerFixture.Secret(input)) with
        {
            Structure = new(For.StructureKind, For.StructureSchemaVersion, JsonSerializer.SerializeToElement(new { }))
        };
        Assert.NotNull(registry.Find("Elsa.For", row.Version));

        var refusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() =>
            SecretBindingCompilerFixture.CompileAsync(node, [], otherVersions: [row], structures: structures,
                installedRegistry: registry));

        Assert.Contains(SecretBindingDiagnostics.SecretBindingRefused(node.NodeId, input,
            Elsa.Activities.Runtime.Core.Attributes.SecretBindingRefusalReason.PersistedByActivity).Message,
            refusal.Message, StringComparison.Ordinal);
    }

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
        Assert.Equal(RowJson(actual), RowJson(await ReadCatalog(registry)));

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
        var lookalike = Assert.Single(await ReadCatalog(new Activities.ActivityRegistry([opaque])));
        Assert.Equal(Activities.ActivityRegistry.CatalogConsumer, lookalike.ConsumerKey);
        Assert.Equal("1", lookalike.ProviderSchemaVersion);

        async Task<ActivityVersionReconciliationModel[]> ReadCatalog(Activities.IActivityRegistry registrations)
        {
            var scanner = provider.GetRequiredService<IClrAssemblyScanner>();
            var options = provider.GetRequiredService<IOptions<ClrReconciliationOptions>>();
            var source = new ClrActivityReconciliationSource(scanner, options, registrations);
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
    public async Task A_registered_background_activity_still_meets_every_background_criterion()
    {
        var services = Activities.ActivityServiceCollectionExtensions.AddActivity<BackgroundToken>(new ServiceCollection());
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var descriptor = Assert.Single(registry.All).Descriptor;
        var catalog = SecretBindingCompilerFixture.ActivityVersion(descriptor.Type, Activities.ActivityRegistry.CatalogConsumer,
            JsonSerializer.SerializeToElement(descriptor, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            [new InputDefinition("Token", "Token", new Elsa.Primitives.Models.TypeReference("String"), null, "Token", null, true)]);

        var executable = await CompileAsync(isSensitive: false);
        Assert.Equal(ActivityExecutionPlacement.Background, executable.RootActivity.ExecutionPlacement);

        var refusal = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(isSensitive: true));
        Assert.Contains("VF-BG-001 (C10)", refusal.Message, StringComparison.Ordinal);

        Task<WorkflowExecutable> CompileAsync(bool isSensitive) => SecretBindingCompilerFixture.CompileAsync(
            new ActivityNode("background", catalog.Id,
                [new ArgumentState("Token", ArgumentValue.FromClr("p@ss", "Literal"), null, null, null, IsSensitive: isSensitive)], [])
            {
                ExecutionPlacement = ActivityExecutionPlacement.Background
            },
            [], otherVersions: [catalog], installedRegistry: registry);
    }

    [Fact]
    public async Task A_registered_script_activity_pins_its_variable_access()
    {
        var services = Activities.ActivityServiceCollectionExtensions.AddActivity<ScriptToken>(new ServiceCollection());
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Activities.IActivityRegistry>();
        var descriptor = Assert.Single(registry.All).Descriptor;
        var catalog = SecretBindingCompilerFixture.ActivityVersion(descriptor.Type, Activities.ActivityRegistry.CatalogConsumer,
            JsonSerializer.SerializeToElement(descriptor, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            [new InputDefinition("Script", "Script", new Elsa.Primitives.Models.TypeReference("String"), null, "Script", null, true)]);

        var executable = await SecretBindingCompilerFixture.CompileAsync(new ActivityNode("script", catalog.Id,
            [new ArgumentState("Script", ArgumentValue.FromClr("return 1;", "Literal"), null, null, null, null)], []),
            [], otherVersions: [catalog], installedRegistry: registry);

        var contract = executable.RootActivity.ActivityContract!;
        Assert.True(contract.AccessesUndeclaredVariables);
        Assert.True(contract.AccessesWorkflowState);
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

    [Fact]
    public async Task A_registered_result_and_its_outputs_keep_a_nested_collection_type()
    {
        var executable = await SecretBindingCompilerFixture.CompileAsync(
            new ActivityNode("nested", typeof(NestedOutput).FullName!, [], []), [typeof(NestedOutput)]);

        var contract = executable.RootActivity.ActivityContract!;
        var rows = ValueTypeDescriptor.FromTypeReference(
            TypeReferenceFactory.FromClrType(typeof(List<List<int>>), TypeAliasConvention.CanonicalAlias));
        Assert.NotNull(rows.Element);
        Assert.Equal(rows, contract.Result.Projections["Rows"].Type);

        executable = await SecretBindingCompilerFixture.CompileAsync(
            new ActivityNode("nested", typeof(NestedResult).FullName!, [], []), [typeof(NestedResult)]);
        Assert.Equal(rows, executable.RootActivity.ActivityContract!.Result.Type);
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

    [Activities.Activity("Tests.ScriptToken"), Activities.Version("1.0.0"), Activities.ActivityScriptOutcomes(nameof(Script))]
    private sealed class ScriptToken : Activities.Activity<int>
    {
        [Activities.ActivityInput]
        public string? Script { get; set; }

        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(1));
    }

    [Activities.Activity("Tests.BackgroundToken"), Activities.Version("1.0.0"), Activities.Background]
    private sealed class BackgroundToken : Activities.Activity<int>
    {
        [Activities.ActivityInput]
        public string? Token { get; set; }

        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(1));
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

    public sealed record NestedRows([property: Activities.Output] List<List<int>> Rows);

    [Activities.Activity("Tests.NestedOutput")]
    [Activities.Version("1.0.0")]
    public sealed class NestedOutput : Activities.Activity<NestedRows>
    {
        protected override ValueTask<Activities.ActivityTransition> ExecuteAsync(Activities.ActivityExecutionContext context) => throw new NotSupportedException();
    }

    [Activities.Activity("Tests.NestedResult")]
    [Activities.Version("1.0.0")]
    public sealed class NestedResult : Activities.Activity<List<List<int>>>
    {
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
