using System.Text.Json;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Http;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Primitives;
using Elsa.Serialization.Core;
using Elsa.Activities.Sequence;
using Elsa.Activities.Sequence.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Entities;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Authoring;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.CodeGeneration.Generated;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using ArgumentValue = Elsa.Expressions.Core.Models.ArgumentValue;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class CodeFirstDynamicConformanceTests
{
    private const string ProducerVersionId = "actver_L_fnSHOvU1fBt1DIPoBkEOI3idvorapeGRYQMbhDXkE";
    private const string ConsumerVersionId = "actver_Y5CcEH_PHxAHMVlKY8akaR3uJhPUUhRg30v4Rtppyk0";
    private const string MemberVersionId = "member-scoped@1";
    private static readonly DateTimeOffset CompiledAt = new(2026, 7, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Generated_public_activity_call_uses_the_installed_catalog_version_and_input_key()
    {
        var services = Elsa.Activities.ActivityServiceCollectionExtensions.AddActivity<RegisteredNoteActivity>(new ServiceCollection());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);
        var source = new ClrActivityReconciliationSource(scanner, Options.Create(new ClrReconciliationOptions()), activityRegistry: registry);
        var entry = Assert.Single(await source.Read(CancellationToken.None));

        var state = new RegisteredNoteWorkflow().Compile();
        var child = Assert.Single(Assert.Single(CreateStructureService().ProjectChildren(state.RootActivity)).Activities);
        Assert.Equal("note", child.NodeId);
        Assert.Equal("Acme.Note", entry.ActivityTypeKey);
        Assert.Equal("3.4.5-rc.2+local", entry.Version);
        Assert.Equal(ActivityCatalogStableIds.VersionId(entry.ActivityTypeKey, entry.Version), child.ActivityVersionId);
        var input = Assert.Single(child.Inputs);
        Assert.Equal("note-text", Assert.Single(entry.Inputs).ReferenceKey);
        Assert.Equal("note-text", input.ReferenceKey);
        Assert.Equal("hello", input.Value.Value!.Value.GetString());
    }

    [Fact]
    public async Task Generated_stock_calls_match_the_composed_catalog_and_preserve_typed_sources()
    {
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new ActivitiesControlFlowFeature().ConfigureServices(services);
        new KernelActivitiesHttpFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);
        var source = new ClrActivityReconciliationSource(scanner, Options.Create(new ClrReconciliationOptions()),
            scope.ServiceProvider.GetServices<RuntimeActivityRegistration>(), registry);
        var versions = (await source.Read(CancellationToken.None)).ToDictionary(entry => entry.ActivityTypeKey, StringComparer.Ordinal);

        var state = new StockActivityWorkflow().Compile();
        var nodes = Assert.Single(CreateStructureService().ProjectChildren(state.RootActivity)).Activities
            .ToDictionary(node => node.NodeId, StringComparer.Ordinal);

        Assert.All(new[] { ("line", "Elsa.WriteLine"), ("lines", "Elsa.WriteLines"), ("fault", "Elsa.Fault"), ("event", "Elsa.Event") }, expected =>
        {
            var (node, key) = expected;
            var entry = versions[key];
            Assert.Equal(ClrAssemblyScanner.ProviderKey, entry.ConsumerKey);
            Assert.Equal(ActivityCatalogStableIds.VersionId(key, entry.Version), nodes[node].ActivityVersionId);
        });

        var text = Assert.Single(versions["Elsa.WriteLine"].Inputs);
        Assert.Equal("text", text.ReferenceKey);
        Assert.True(text.IsRequired);
        Assert.True(text.IsNullable);
        Assert.Null(text.DefaultValue);
        var lines = Assert.Single(versions["Elsa.WriteLines"].Inputs);
        Assert.Equal("Lines", lines.ReferenceKey);
        Assert.False(lines.IsRequired);
        Assert.True(lines.IsNullable);
        Assert.Null(lines.DefaultValue);
        Assert.Empty(nodes["lines"].Inputs);

        var http = versions["Elsa.SendHttpRequest"];
        var request = nodes["request"];
        Assert.Equal(ActivityCatalogStableIds.VersionId(http.ActivityTypeKey, http.Version), request.ActivityVersionId);
        Assert.Equal(new[] { "Method", "Url" }, request.Inputs.Select(input => input.ReferenceKey).Order(StringComparer.Ordinal));
        Assert.All(request.Inputs, input => Assert.Contains(http.Inputs, declared => declared.ReferenceKey == input.ReferenceKey));
        Assert.Contains(http.Outputs, output => output.ReferenceKey == "ResponseBody");
        Assert.Contains(http.Outputs, output => output.ReferenceKey == "StatusCode");
        Assert.Contains("Timeout", DeclaredPortKeys(http.DesignFacets));

        var branch = versions["Elsa.Switch"];
        var switchNode = nodes["switch"];
        Assert.Equal(ActivityCatalogStableIds.VersionId(branch.ActivityTypeKey, branch.Version), switchNode.ActivityVersionId);
        var selector = Assert.Single(switchNode.Inputs);
        Assert.Equal("Value", selector.ReferenceKey);
        Assert.Contains(branch.Inputs, input => input.ReferenceKey == selector.ReferenceKey);
        Assert.Contains("Default", DeclaredPortKeys(branch.DesignFacets));

        Assert.Equal("ActivityResult", selector.Value.ExpressionType);
        var binding = selector.Value.Value!.Value;
        Assert.Equal("request", binding.GetProperty("producerNodeId").GetString());
        Assert.Equal("ResponseBody", binding.GetProperty("projectionKey").GetString());
        Assert.Equal("root", binding.GetProperty("producerScopeId").GetString());
    }

    [Fact]
    public async Task Stock_Break_keeps_its_catalog_and_published_result_contract_with_a_direct_registration()
    {
        const string key = "Elsa.Break";
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var installed = scope.ServiceProvider;
        var registry = installed.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, item => item.Descriptor.Type == key);
        var breakType = typeof(Elsa.Activities.Primitives.Activities.Break);
        Assert.DoesNotContain(installed.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == breakType);
        Assert.Contains(registration, installed.GetServices<Elsa.Activities.ActivityRegistration>());
        Assert.Equal(breakType, registration.ImplementationType);
        Assert.Equal(breakType, registration.BindingImplementationType);
        Assert.True(registration.FactoryBindsDeclaredImplementation);
        var unit = TypeAliasConvention.CanonicalAlias(typeof(ActivityUnit));
        Assert.Equal(unit, registration.Descriptor.Result!.Type);
        Assert.Equal(Elsa.Activities.SideEffectProfile.ReplaySafe, registration.Descriptor.SideEffects);
        Assert.Equal(new[] { "Break" }, registration.Descriptor.Outcomes);
        Assert.Equal("LogOut", registration.Descriptor.Presentation.Icon);
        Assert.True(registration.Descriptor.Presentation.IsDiscoverable);
        Assert.Null(registration.Unavailable);
        Assert.Null(registration.Descriptor.Background);

        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);
        var source = new ClrActivityReconciliationSource(scanner, Options.Create(new ClrReconciliationOptions()), activityRegistry: registry);
        var entry = Assert.Single(await source.Read(CancellationToken.None), item => item.ActivityTypeKey == key);
        Assert.Equal(ClrAssemblyScanner.ProviderKey, entry.ConsumerKey);
        Assert.Equal(registration.Descriptor.Version, entry.Version);
        Assert.Equal(new[] { "Break" }, DeclaredPortKeys(entry.DesignFacets));
        var versionId = ActivityCatalogStableIds.VersionId(key, entry.Version);
        var state = new StockBreakWorkflow().Compile();
        var authored = Assert.Single(Assert.Single(CreateStructureService().ProjectChildren(state.RootActivity)).Activities);
        Assert.Equal(versionId, authored.ActivityVersionId);
        var version = new ActivityDefinitionVersion(entry.Version, "break-definition")
        {
            Id = versionId,
            Definition = new ActivityDefinition { Id = "break-definition", ActivityTypeKey = key },
            ProviderKey = entry.ProviderKey,
            ProviderSchemaVersion = entry.ProviderSchemaVersion,
            ConsumerKey = entry.ConsumerKey,
            ConsumerSchemaVersion = entry.ConsumerSchemaVersion,
            DescriptorPayload = JsonConversionContract.SerializeToElement(entry.Descriptor),
            DesignFacets = entry.DesignFacets.ToArray()
        };
        var executable = await CompileAsync(state, [ActivityVersions().First(), version], registry);
        var pinned = executable.NodesById[authored.NodeId];
        Assert.Equal(entry.Version, pinned.ActivityTypeVersion);
        Assert.True(pinned.ActivityContract!.Result.IsRequired);
        Assert.Equal(unit, pinned.ActivityContract.Result.Type.Alias);
        Assert.Equal(new[] { "Break" }, pinned.ActivityContract.Outcomes);
        Assert.Equal(SideEffectProfile.ReplaySafe, pinned.ActivityContract.SideEffectProfile);
        Assert.True(pinned.ActivityContract.SupportsBackgroundExecution);

        var activity = Assert.IsAssignableFrom<Elsa.Activities.IActivity>(registration.Create(installed));
        var invocation = new Elsa.Activities.ActivityExecutionContext("run", "break", "iteration", 0, "effect");
        var first = await activity.ExecuteAsync(invocation);
        var replay = await ((Elsa.Activities.IActivity)registration.Create(installed)).ExecuteAsync(invocation);
        Assert.Equal(Elsa.Activities.ActivityTransitionKind.Complete, first.Kind);
        Assert.Equal("Break", first.Outcome);
        Assert.Equal(first.Outcome, replay.Outcome);
        Assert.Equal(first.Kind, replay.Kind);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(ActivityUnit.Value), first.Result!.Value));
        Assert.True(JsonElement.DeepEquals(first.Result.Value, replay.Result!.Value));
    }

    private static IEnumerable<string?> DeclaredPortKeys(IEnumerable<ActivityDesignFacet> facets) =>
        facets.Where(facet => facet.Payload.ValueKind == JsonValueKind.Object &&
                              facet.Payload.TryGetProperty("ports", out var ports) && ports.ValueKind == JsonValueKind.Array)
            .SelectMany(facet => facet.Payload.GetProperty("ports").EnumerateArray())
            .Select(port => (port.TryGetProperty("referenceKey", out var key) ? key : port.GetProperty("name")).GetString());

    [Theory]
    [InlineData("null")]
    [InlineData("2.25")]
    [InlineData("{\"MixedCase\":[false,7]}")]
    public async Task Stock_Inline_publishes_the_required_whole_result_from_a_direct_registration(string json)
    {
        const string key = "Elsa.Inline";
        const string inputKey = "Expression";
        const string nodeId = "inline";
        var type = typeof(Elsa.Activities.Primitives.Activities.Inline);
        var services = new ServiceCollection();
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var installed = scope.ServiceProvider;
        var registry = installed.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, item => item.Descriptor.Type == key);
        Assert.Equal(type, registration.ImplementationType);
        Assert.Equal(type, registration.BindingImplementationType);
        Assert.IsType<Elsa.Activities.Primitives.Activities.Inline>(registration.Create(installed));
        var declared = Assert.Single(registration.Descriptor.Inputs);
        Assert.Equal(inputKey, declared.Key);
        Assert.Equal("Any", declared.Type);
        Assert.True(declared.IsNullable);
        Assert.False(declared.Required);
        Assert.Null(declared.DefaultValue);
        Assert.Equal(Elsa.Activities.SecretBindingRefusalReason.EchoedToOutput, declared.SecretBindingRefusal);
        Assert.Equal("Braces", registration.Descriptor.Presentation.Icon);
        Assert.True(registration.Descriptor.Presentation.IsDiscoverable);
        Assert.False(registration.Descriptor.EffectFree);
        Assert.Null(registration.Descriptor.Background);

        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);
        var source = new ClrActivityReconciliationSource(scanner, Options.Create(new ClrReconciliationOptions()), activityRegistry: registry);
        var entry = Assert.Single(await source.Read(CancellationToken.None), item => item.ActivityTypeKey == key);
        Assert.Equal(ClrAssemblyScanner.ProviderKey, entry.ConsumerKey);
        Assert.Equal(ActivityTypeMetadata.GetRegisteredVersion(type), entry.Version);
        var versionId = ActivityCatalogStableIds.VersionId(key, entry.Version);
        var version = new ActivityDefinitionVersion(entry.Version, "inline-definition")
        {
            Id = versionId,
            Definition = new ActivityDefinition { Id = "inline-definition", ActivityTypeKey = key },
            ProviderKey = entry.ProviderKey,
            ProviderSchemaVersion = entry.ProviderSchemaVersion,
            ConsumerKey = entry.ConsumerKey,
            ConsumerSchemaVersion = entry.ConsumerSchemaVersion,
            DescriptorPayload = JsonConversionContract.SerializeToElement(entry.Descriptor),
            DesignFacets = entry.DesignFacets.ToArray(),
            Inputs = entry.Inputs.ToArray()
        };
        var literal = JsonSerializer.Deserialize<JsonElement>(json);
        var state = new WorkflowDefinitionState([], Node(nodeId, versionId, Input(inputKey, literal, "Literal")), [], [], null);
        var executable = await CompileAsync(state, [version], registry);
        var pinned = executable.NodesById[nodeId];
        Assert.Equal(entry.Version, pinned.ActivityTypeVersion);
        Assert.True(JsonElement.DeepEquals(literal, pinned.InputBindings[inputKey].LiteralValue!.Value));
        var contract = pinned.ActivityContract;
        Assert.NotNull(contract);
        Assert.True(contract.Result.IsRequired);
        Assert.Equal("Any", contract.Result.Type.Alias);
        Assert.Empty(contract.Result.Projections);
        Assert.Equal(["Done"], contract.Outcomes);
        Assert.Equal(SideEffectProfile.ReplaySafe, contract.SideEffectProfile);
        Assert.False(contract.SupportsBackgroundExecution);

        Assert.DoesNotContain(installed.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == type);
        Assert.Contains(registration, installed.GetServices<Elsa.Activities.ActivityRegistration>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Typed_authoring_and_publication_use_the_same_input_member_contract(bool sourceLiteral)
    {
        var state = new MemberScopedWorkflow(sourceLiteral).Compile("version-1");
        var child = Assert.Single(Assert.Single(CreateStructureService().ProjectChildren(state.RootActivity)).Activities);
        var authored = Assert.Single(child.Inputs).Value.Value!.Value;
        Assert.Equal("retained name", authored.GetProperty("member_name").GetString());
        Assert.False(authored.TryGetProperty("type_name", out _));

        var executable = await CompileAsync(state);
        var literal = executable.NodesById["member-consumer"].InputBindings["payload-custom"].Literal!.InlineValue!.Value;
        var member = typeof(MemberScopedActivity).GetProperty(nameof(MemberScopedActivity.Payload))!;
        var value = (MemberScopedLiteral)JsonConversionContract.For(typeof(MemberScopedLiteral), member).Read(literal, typeof(MemberScopedLiteral))!;
        Assert.Equal("retained name", value.Name);
    }

    [Fact]
    public async Task EquivalentGeneratedCodeFirstAndDynamicDefinitionsCompileToTheSameCanonicalBindingsAndHash()
    {
        // Declare the same canonical request boundary on both fixture states. This preserves the
        // generated-node/binding/hash comparison; it does not add a code-first builder input API.
        var codeFirstState = new ConformanceWorkflow().Compile("version-1") with
        {
            Inputs = [InputDefinition("customer-id", "Object")]
        };
        var dynamicState = DynamicState();

        var codeFirst = await CompileAsync(codeFirstState);
        var dynamic = await CompileAsync(dynamicState);

        var codeFirstBindings = codeFirst.NodesById["consumer"].InputBindings;
        var dynamicBindings = dynamic.NodesById["consumer"].InputBindings;
        Assert.All(new[] { codeFirstBindings["request"], dynamicBindings["request"] }, binding =>
        {
            Assert.Equal(RuntimeInputBindingSource.WorkflowRequest, binding.Source);
            var request = Assert.IsType<RuntimeWorkflowRequestReference>(binding.WorkflowRequest);
            Assert.Equal("customer-id", request.MemberKey);
            Assert.Null(request.Path);
            Assert.Null(binding.Selection);
        });
        Assert.Equal(CanonicalBindings(dynamicBindings), CanonicalBindings(codeFirstBindings));

        Assert.Equal(dynamic.NodesById.Keys.Order(StringComparer.Ordinal), codeFirst.NodesById.Keys.Order(StringComparer.Ordinal));
        foreach (var nodeId in dynamic.NodesById.Keys)
        {
            var dynamicNode = dynamic.NodesById[nodeId];
            var codeFirstNode = codeFirst.NodesById[nodeId];
            Assert.Equal(dynamicNode.ActivityType, codeFirstNode.ActivityType);
            Assert.Equal(dynamicNode.ActivityTypeVersion, codeFirstNode.ActivityTypeVersion);
            Assert.Equal(dynamicNode.Structure is null, codeFirstNode.Structure is null);
            if (dynamicNode.Structure is not null)
                Assert.True(JsonElement.DeepEquals(dynamicNode.Structure.Payload, codeFirstNode.Structure!.Payload), nodeId);
        }

        Assert.Equal(dynamic.Identity.ArtifactHash, codeFirst.Identity.ArtifactHash);
        Assert.Equal(dynamic.Identity.ArtifactId, codeFirst.Identity.ArtifactId);

        Assert.Equal(RuntimeInputBindingSource.VariableRead, codeFirstBindings["retry"].Source);
        Assert.Equal(RuntimeInputBindingSource.ActivityResult, codeFirstBindings["prior-result"].Source);
        Assert.Equal(RuntimeInputBindingSource.Expression, codeFirstBindings["formatted"].Source);
        Assert.Equal(RuntimeInputBindingSource.Literal, codeFirstBindings["literal"].Source);
        Assert.Equal("contract-default", codeFirstBindings["fallback"].Literal!.InlineValue!.Value.GetString());
    }

    [Fact]
    public async Task CodeFirstAndDynamicDefinitionsReceiveTheSamePublicationValidation()
    {
        var codeFirstState = new InvalidLiteralWorkflow().Compile("version-1");
        var dynamicState = InvalidLiteralDynamicState();

        var codeFirst = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(codeFirstState));
        var dynamic = await Assert.ThrowsAsync<WorkflowExecutableCompilationException>(() => CompileAsync(dynamicState));

        Assert.Equal(dynamic.Message, codeFirst.Message);
        Assert.Contains("cannot be converted to alias 'Int32'", codeFirst.Message, StringComparison.Ordinal);
    }

    private static async Task<WorkflowExecutable> CompileAsync(WorkflowDefinitionState state,
        List<ActivityDefinitionVersion>? activityVersions = null, Elsa.Activities.IActivityRegistry? installedRegistry = null)
    {
        var structureService = CreateStructureService();
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(GeneratedProducerActivity), TypeAliasConvention.CanonicalAlias(typeof(GeneratedProducerActivity)));
        registry.RegisterType(typeof(GeneratedConsumerActivity), TypeAliasConvention.CanonicalAlias(typeof(GeneratedConsumerActivity)));
        registry.RegisterType(typeof(MemberScopedActivity), TypeAliasConvention.CanonicalAlias(typeof(MemberScopedActivity)));
        registry.RegisterType(typeof(MemberScopedLiteral), TypeAliasConvention.CanonicalAlias(typeof(MemberScopedLiteral)));
        var compiler = TestCompiler.Create(
            new UnusedWorkflowVersionStore(),
            new FakeActivityVersionStore(activityVersions ?? ActivityVersions().ToList()),
            structureService,
            registry,
            installedRegistry: installedRegistry);

        return await compiler.CompileAsync(new WorkflowExecutableCompileRequest(
            VersionId: "version-1",
            Scope: WorkflowExecutableReferenceScope.Published,
            CreatedAt: CompiledAt,
            PublishedAt: CompiledAt,
            ExpiresAt: null,
            ArtifactIdPrefix: "artifact-")
        {
            Source = new WorkflowExecutableCompileSource(
                DefinitionId: "definition-1",
                DefinitionVersionId: "version-1",
                ArtifactVersion: "1.0.0",
                State: state,
                SourceKind: "Conformance",
                SourceId: "version-1",
                SourceVersion: "1.0.0")
        });
    }

    private static WorkflowDefinitionState DynamicState()
    {
        var retry = RetryVariable();
        var producer = Node("producer", ProducerVersionId);
        var consumer = Node(
            "consumer",
            ConsumerVersionId,
            Input("request", new { memberKey = "customer-id" }, "WorkflowRequest"),
            Input("retry", new
            {
                referenceKey = retry.ReferenceKey,
                declaringScopeId = VariableReference.WorkflowScopeId
            }, "Variable"),
            Input("prior-result", new
            {
                producerNodeId = "producer",
                projectionKey = "$result",
                producerScopeId = "root"
            }, "ActivityResult"),
            Input("formatted", "request.customerId", "JavaScript"),
            Input("literal", "fixed", "Literal"),
            Input("fallback", null, "Default"));

        return State([producer, consumer], [retry]) with { Inputs = [InputDefinition("customer-id", "Object")] };
    }

    private static WorkflowDefinitionState InvalidLiteralDynamicState() =>
        State([Node("consumer", ConsumerVersionId, Input("retry", "not-an-integer", "Literal"))], []);

    private static WorkflowDefinitionState State(
        IReadOnlyCollection<ActivityNode> activities,
        IReadOnlyCollection<VariableDefinition> variables)
    {
        var root = new ActivityNode(
            "root",
            "elsa.sequence@1",
            Inputs: [],
            Outputs: [],
            new ActivityNodeStructure(
                "elsa.sequence.structure",
                "1.0.0",
                Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(new SequenceAuthoredStructure(activities, variables))));
        return new WorkflowDefinitionState(variables, root, [], [], null);
    }

    private static ActivityNode Node(string nodeId, string activityVersionId, params ArgumentState[] inputs) =>
        new(nodeId, activityVersionId, inputs, Outputs: []);

    private static ArgumentState Input(string key, object? value, string expressionType) =>
        new(key, ArgumentValue.FromClr(value, expressionType), null, null, null, null);

    private static VariableDefinition RetryVariable() =>
        new(
            "retry-count",
            "RetryCount",
            TypeReferenceFactory.FromClrType(typeof(int), TypeAliasConvention.CanonicalAlias),
            StorageDriverType: null,
            Default: ArgumentValue.FromClr(3, "Literal"));

    private static IReadOnlyCollection<ActivityDefinitionVersion> ActivityVersions() =>
    [
        ActivityVersion("elsa.sequence@1", "Elsa.Sequence", []),
        ActivityVersion(ProducerVersionId, typeof(GeneratedProducerActivity).FullName!, []),
        ActivityVersion(MemberVersionId, typeof(MemberScopedActivity).FullName!,
            [InputDefinition("payload-custom", TypeAliasConvention.CanonicalAlias(typeof(MemberScopedLiteral)))]),
        ActivityVersion(ConsumerVersionId, typeof(GeneratedConsumerActivity).FullName!,
        [
            InputDefinition("request", "String"),
            InputDefinition("retry", "Int32"),
            InputDefinition("prior-result", "String"),
            InputDefinition("formatted", "String"),
            InputDefinition("literal", "String"),
            InputDefinition(
                "fallback",
                "String",
                defaultValue: JsonSerializer.SerializeToElement("contract-default"),
                defaultSyntax: "Literal")
        ])
    ];

    private static ActivityDefinitionVersion ActivityVersion(
        string id,
        string activityTypeKey,
        IReadOnlyCollection<InputDefinition> inputs) =>
        new("1.0.0", $"{id}-definition")
        {
            Id = id,
            Definition = new ActivityDefinition
            {
                Id = $"{id}-definition",
                ActivityTypeKey = activityTypeKey,
                Category = "Tests"
            },
            ProviderKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            ConsumerKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            DescriptorPayload = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(new ClrActivityDescriptor(
                id switch
                {
                    // Producer/consumer catalog keys already carry the generated CLR type's full name.
                    "elsa.sequence@1" => TypeAliasConvention.CanonicalAlias(typeof(Elsa.Activities.Sequence.Activities.Sequence)),
                    _ => activityTypeKey
                })),
            Inputs = inputs
        };

    private static InputDefinition InputDefinition(
        string key,
        string alias,
        JsonElement? defaultValue = null,
        string? defaultSyntax = null) =>
        new(
            key,
            key,
            new TypeReference(alias),
            StorageDriverType: null,
            DisplayName: key,
            Category: null,
            IsNullable: false,
            DefaultValue: defaultValue,
            DefaultSyntax: defaultSyntax);

    private static string CanonicalBindings(IReadOnlyDictionary<string, RuntimeInputBinding> bindings) =>
        JsonSerializer.Serialize(bindings.OrderBy(binding => binding.Key, StringComparer.Ordinal));

    private static IActivityStructureService CreateStructureService()
    {
        var services = new ServiceCollection();
        services.AddScoped<IActivityStructureService, DefaultActivityStructureService>();
        new ActivitiesSequenceFeature().ConfigureServices(services);
        return services.BuildServiceProvider().GetRequiredService<IActivityStructureService>();
    }

    private sealed class MemberScopedWorkflow(bool sourceLiteral) : WorkflowDefinition<ConformanceRequest, string>
    {
        protected override void Build(IWorkflowBuilder<ConformanceRequest, string> workflow)
        {
            var value = new MemberScopedLiteral { Name = "retained name" };
            workflow.Sequence.Add<MemberScopedActivity, string>(MemberVersionId, inputs =>
            {
                if (sourceLiteral) inputs.From("payload-custom", workflow.Value(value));
                else inputs.Value("payload-custom", value);
            }, "member-consumer");
        }
    }

    private sealed class RegisteredNoteWorkflow : WorkflowDefinition<ConformanceRequest, string>
    {
        protected override void Build(IWorkflowBuilder<ConformanceRequest, string> workflow)
        {
            var call = workflow.Sequence.RegisteredNoteActivity(inputs: "hello", nodeId: "note");
            ActivityResultSource<string> result = call.Result;
            Assert.Equal("note", call.Node.NodeId);
            Assert.Equal("Written", call.Outcomes.Written.OutcomeKey);
            Assert.NotNull(result);
        }
    }

    private sealed class StockBreakWorkflow : WorkflowDefinition<ConformanceRequest, string>
    {
        protected override void Build(IWorkflowBuilder<ConformanceRequest, string> workflow)
        {
            var call = workflow.Sequence.Break(nodeId: "break");
            ActivityResultSource<ActivityUnit> result = call.Result;
            Assert.Equal("$result", result.ProjectionKey);
            Assert.Equal("Break", call.Outcomes.Break.OutcomeKey);
        }
    }

    private sealed class StockActivityWorkflow : WorkflowDefinition<ConformanceRequest, string>
    {
        protected override void Build(IWorkflowBuilder<ConformanceRequest, string> workflow)
        {
            workflow.Sequence.WriteLine(text: "ready", nodeId: "line");
            workflow.Sequence.WriteLines(nodeId: "lines");
            workflow.Sequence.Fault(nodeId: "fault");
            workflow.Sequence.Event(eventName: "wake", nodeId: "event");

            var request = workflow.Sequence.SendHttpRequest(
                url: new Uri("https://example.invalid/"), method: "GET", nodeId: "request");
            ActivityResultSource<int?> status = request.Outputs.StatusCode;
            ActivityResultSource<string> body = request.Outputs.ResponseBody;
            var branch = workflow.Sequence.Switch(value: body, nodeId: "switch");

            Assert.Equal("request", request.Node.NodeId);
            Assert.Equal(("request", "$result"), (request.Result.ProducerNodeId, request.Result.ProjectionKey));
            Assert.Equal(("request", "StatusCode"), (status.ProducerNodeId, status.ProjectionKey));
            Assert.Equal(("request", "Timeout"), (request.Outcomes.Timeout.Node.NodeId, request.Outcomes.Timeout.OutcomeKey));
            Assert.Equal(("switch", "Default"), (branch.Outcomes.Default.Node.NodeId, branch.Outcomes.Default.OutcomeKey));
        }
    }

    [JsonConversion(MemberMappings = ["type_name=Name"])]
    public sealed class MemberScopedLiteral
    {
        public string Name { get; set; } = string.Empty;
    }

    public sealed class MemberScopedActivity : Activity<string>
    {
        [ActivityInput(Key = "payload-custom")]
        [JsonConversion(MemberMappings = ["member_name=Name"], RefuseUnmatchedMembers = true)]
        public MemberScopedLiteral Payload { get; set; } = new();
        protected override ValueTask<ActivityTransition<string>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(Payload.Name));
    }

    private sealed class ConformanceWorkflow : WorkflowDefinition<ConformanceRequest, string>
    {
        protected override void Build(IWorkflowBuilder<ConformanceRequest, string> workflow)
        {
            var retry = workflow.Variable<int>("RetryCount", 3);
            var producer = workflow.Sequence.GeneratedProducerActivity(nodeId: "producer");

            workflow.Sequence.GeneratedConsumerActivity(
                request: workflow.From(request => request.CustomerId),
                retry: retry.Value,
                priorResult: producer.Result,
                formatted: workflow.Expression<string>("JavaScript", "request.customerId"),
                literal: "fixed",
                nodeId: "consumer");
        }
    }

    private sealed class InvalidLiteralWorkflow : WorkflowDefinition<ConformanceRequest, string>
    {
        protected override void Build(IWorkflowBuilder<ConformanceRequest, string> workflow) =>
            workflow.Sequence.Add<GeneratedConsumerActivity, string>(
                ConsumerVersionId,
                inputs => inputs.Value("retry", "not-an-integer"),
                "consumer");
    }

    private sealed record ConformanceRequest(string CustomerId);
    private sealed class UnusedWorkflowVersionStore : Elsa.Workflows.Design.Persistence.Core.Stores.IWorkflowDefinitionVersionStore
    {
        public Task<WorkflowDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkflowDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkflowDefinitionVersion?> FindByIdAsync(string versionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<WorkflowDefinitionVersion?> FindLatestVersionAsync(string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<WorkflowDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}

[Elsa.Activities.Activity("Acme.Note")]
[Elsa.Activities.Version("3.4.5-rc.2+local")]
[Elsa.Activities.ActivityOutcome("Written")]
public sealed class RegisteredNoteActivity : Elsa.Activities.Activity<string>
{
    [Elsa.Activities.ActivityInput(Key = "note-text")]
    [Elsa.Activities.Required]
    public string Inputs { get; set; } = "";

    protected override ValueTask<Elsa.Activities.ActivityTransition> ExecuteAsync(Elsa.Activities.ActivityExecutionContext context) =>
        ValueTask.FromResult(Complete(Inputs, "Written"));
}
