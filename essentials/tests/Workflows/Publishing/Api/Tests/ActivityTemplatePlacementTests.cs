using Elsa.Workflows.Publishing.Services;
using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Sequence.Models;
using Elsa.Activities.Primitives;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Executions;
using Elsa.Workflows.Runtime.Services.Values;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Registered = Elsa.Activities;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class ActivityTemplatePlacementTests
{
    [Fact]
    public async Task Graph_authored_occurrence_names_override_child_template_names_at_each_placed_identity()
    {
        var leaf = Template("leaf-template", "leaf-hash", Node("native-root"));
        var graph = Template("graph-template", "graph-hash", Node("graph-root"),
            [new("leaf-definition", "leaf-version", "1.0.0", leaf.TemplateId, leaf.TemplateHash, "authored-step", ActivityInvocationOrigin.Empty)]);
        var leafPublication = Publication("leaf-definition", "leaf-version", "type.leaf", leaf);
        var graphPublication = Publication("graph-definition", "graph-version", "type.graph", graph);
        var leafReference = Reference(leafPublication, ExecutableLayoutSidecar.Empty) with { ActivityPresentation = [new("native-root", "Template default", null)] };
        var graphReference = Reference(graphPublication, ExecutableLayoutSidecar.Empty) with { ActivityPresentation = [new("authored-step", "Review order", "Authored occurrence"), new("unknown", "Must not leak", null)] };
        var placer = CreatePlacer(new PublicationStore([graphPublication, leafPublication]), new TemplateReader([graph, leaf]), new SourceReader([graphReference, leafReference]), new Sha256ActivityPlacementHasher());
        var placed = await placer.PlaceAsync(new(graphPublication, graph, graphReference,
            new([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow")]), graphPublication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>()));
        var child = Assert.Single(Assert.Single(placed.Root.ChildSlots).Activities);
        var label = Assert.Single(placed.ActivityPresentation);
        Assert.Equal(child.ExecutableNodeId, label.ExecutableNodeId);
        Assert.Equal("Review order", label.DisplayName);
        Assert.Equal("Authored occurrence", label.Description);
        Assert.Equal("Template default", Assert.Single(leafReference.ActivityPresentation).DisplayName);
    }

    [Fact]
    public async Task Presentation_is_frozen_per_exact_template_and_remapped_for_each_call_without_unknown_identity_fallback()
    {
        var template = Template("template", "same-behavior-hash", Node("root", Node("child")));
        var publication = Publication("definition", "version", "type.reusable", template);
        var reference = Reference(publication, ExecutableLayoutSidecar.Empty) with
        {
            ActivityPresentation = [new("child", "Original name", "Original description"), new("unrelated-outer-node", "Must not leak", null)]
        };
        var placer = CreatePlacer(new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]), new Sha256ActivityPlacementHasher());
        async Task<ActivityTemplatePlacement> Place(string call) => await placer.PlaceAsync(new(publication, template, reference,
            new([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow"), new(ActivityInvocationOriginSegmentKind.AuthoredNode, call)]),
            publication.ActivityTypeKey, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>()));
        var first = await Place("call-a");
        var second = await Place("call-b");
        var firstLabel = Assert.Single(first.ActivityPresentation);
        var secondLabel = Assert.Single(second.ActivityPresentation);
        Assert.Equal("Original name", firstLabel.DisplayName);
        Assert.Equal("Original description", secondLabel.Description);
        Assert.NotEqual(firstLabel.ExecutableNodeId, secondLabel.ExecutableNodeId);
        Assert.Contains(first.Root.DescendantsAndSelf(), node => node.ExecutableNodeId == firstLabel.ExecutableNodeId && node.AuthoredActivityId == "child");
        Assert.Contains(second.Root.DescendantsAndSelf(), node => node.ExecutableNodeId == secondLabel.ExecutableNodeId && node.AuthoredActivityId == "child");
        Assert.Equal("same-behavior-hash", template.TemplateHash);
        Assert.Equal("Original name", Assert.Single(reference.ActivityPresentation, record => record.ExecutableNodeId == "child").DisplayName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Placement_materializes_occurrence_overlays_and_preserves_nested_background_execution_placement(bool structureInputs)
    {
        // #1051: source-owned templates have bare roots. The occurrence overlay must restore the graph-authored
        // input and reconcile the compiled structure after placement gives child nodes their final identities.
        var key = structureInputs ? "Case:a:Condition" : "condition";
        var sequenceOverlay = new ExecutableActivityTemplateOccurrenceOverlay(
            "1",
            JsonSerializer.SerializeToElement(new[] { new { referenceKey = key, value = new { value = true, expressionType = "Literal" } } }),
            new ExecutableActivityStructure(
                "elsa.sequence.structure",
                "1.0.0",
                Json("""{"activities":["write"]}""")))
        {
            InputContracts = structureInputs ? [new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(key, "Condition", new("Boolean"), false, false, false, null, ActivityValuePolicy.Default) { IsStructureInput = true }] : null
        };
        var emptyOverlay = new ExecutableActivityTemplateOccurrenceOverlay("1", Json("[]"), null);
        var graphTemplate = Template(
            "template-graph",
            "hash-graph",
            Node("graph-root"),
            [
                new("definition-sequence", "version-sequence", "1.0.0", "template-sequence", "hash-sequence", "sequence", ActivityInvocationOrigin.Empty, null, "activity-graph", 0, sequenceOverlay),
                new("definition-write", "version-write", "1.0.0", "template-write", "hash-write", "write", ActivityInvocationOrigin.Empty, "sequence", "Activities", 0, emptyOverlay)
            ]);
        var sequenceTemplate = Template(
            "template-sequence",
            "hash-sequence",
            new ExecutableNode(
                "source-owned-root", "source-owned-root", "type.sequence", "1", new("sequence", "1", Json("{}")),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
                new Dictionary<string, string>(), activityContract: RuntimeContractWithCondition()));
        var writeTemplate = Template(
            "template-write",
            "hash-write",
            BackgroundLeaf("source-owned-root"));
        var graphPublication = Publication("definition-graph", "version-graph", "type.graph", graphTemplate);
        var sequencePublication = Publication("definition-sequence", "version-sequence", "type.sequence", sequenceTemplate);
        var writePublication = Publication("definition-write", "version-write", "type.write", writeTemplate);
        var references = new[]
        {
            Reference(graphPublication, ExecutableLayoutSidecar.Empty),
            Reference(sequencePublication, ExecutableLayoutSidecar.Empty),
            Reference(writePublication, ExecutableLayoutSidecar.Empty)
        };
        var placer = CreatePlacer(
            new PublicationStore([graphPublication, sequencePublication, writePublication]),
            new TemplateReader([graphTemplate, sequenceTemplate, writeTemplate]),
            new SourceReader(references),
            new Sha256ActivityPlacementHasher());

        var placement = await placer.PlaceAsync(new(
            graphPublication,
            graphTemplate,
            references[0],
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
            graphPublication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding>(),
            new Dictionary<string, RuntimeOutputCapture>()));

        var sequence = Assert.Single(Assert.Single(placement.Root.ChildSlots, x => x.Name == "activity-graph").Activities);
        var condition = Assert.Single(sequence.InputBindings);
        Assert.Equal(key, condition.Key);
        Assert.Equal(structureInputs, sequence.ActivityContract!.Inputs[key].IsStructureInput);
        Assert.Equal([key], sequence.ActivityContract.Inputs.Keys);
        Assert.Equal(RuntimeInputBindingSource.Literal, condition.Value.Source);
        Assert.True(condition.Value.LiteralValue!.Value.GetBoolean());

        var write = Assert.Single(Assert.Single(sequence.ChildSlots, x => x.Name == "Activities").Activities);
        Assert.Equal(ActivityExecutionPlacement.Background, write.ExecutionPlacement);
        Assert.True(write.ActivityContract!.SupportsBackgroundExecution);
        var structure = Assert.IsType<ExecutableActivityStructure>(sequence.Structure);
        var orderedChildIds = structure.Payload.Deserialize<SequenceExecutableStructure>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!.Activities;
        Assert.Equal([write.ExecutableNodeId], orderedChildIds);
    }

    [Fact]
    public async Task An_occurrence_script_that_reads_variables_is_served_by_the_run_time_lookup()
    {
        // Spec 1222: an occurrence's inputs compile at placement, without the scopes publish pins against, so a
        // script that reads variables is marked for the recorded run-time lookup instead of reading nothing.
        var overlay = new ExecutableActivityTemplateOccurrenceOverlay(
            "1",
            Json("""[{"referenceKey":"condition","value":{"value":"variables.total > 1","expressionType":"JavaScript"}}]"""),
            null);
        var graphTemplate = Template(
            "template-graph",
            "hash-graph",
            Node("graph-root"),
            [new("definition-sequence", "version-sequence", "1.0.0", "template-sequence", "hash-sequence", "sequence", ActivityInvocationOrigin.Empty, null, "activity-graph", 0, overlay)]);
        var sequenceTemplate = Template(
            "template-sequence",
            "hash-sequence",
            new ExecutableNode(
                "source-owned-root", "source-owned-root", "type.sequence", "1", new("sequence", "1", Json("{}")),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
                new Dictionary<string, string>(), activityContract: RuntimeContractWithCondition("String")));
        var graphPublication = Publication("definition-graph", "version-graph", "type.graph", graphTemplate);
        var sequencePublication = Publication("definition-sequence", "version-sequence", "type.sequence", sequenceTemplate);
        var references = new[] { Reference(graphPublication, ExecutableLayoutSidecar.Empty), Reference(sequencePublication, ExecutableLayoutSidecar.Empty) };
        var placer = CreatePlacer(
            new PublicationStore([graphPublication, sequencePublication]),
            new TemplateReader([graphTemplate, sequenceTemplate]),
            new SourceReader(references),
            new Sha256ActivityPlacementHasher(),
            new Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver([new VariablesDotAnalyzer()]));

        var placement = await placer.PlaceAsync(new(
            graphPublication,
            graphTemplate,
            references[0],
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
            graphPublication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding>(),
            new Dictionary<string, RuntimeOutputCapture>()));

        var condition = placement.Root.DescendantsAndSelf().Single(node => node.InputBindings.ContainsKey("condition")).InputBindings["condition"];
        Assert.NotNull(condition.Expression!.VariableReadFallback);
    }

    /// <summary>A stand-in for the JavaScript analyzer, which this project does not reference.</summary>
    private sealed class VariablesDotAnalyzer : Elsa.Expressions.Core.Contracts.IScriptVariableReadAnalyzer
    {
        public string Language => "JavaScript";

        public Elsa.Expressions.Core.Contracts.ScriptVariableReadAnalysis Analyze(string source, bool scriptBody = false) =>
            new(source.Contains("variables.", StringComparison.Ordinal) ? ["total"] : [], false);
    }

    [Fact]
    public async Task Placement_refuses_a_template_background_node_that_fails_a_criterion()
    {
        // FR-012 (spec 1230): a template provider's own background nodes pass the publication check when placed.
        foreach (var (leaf, criterion) in new[]
                 {
                     (BackgroundLeaf("reader", BackgroundVariableReaderLeafAlias), "VF-BG-001 (C9): Background execution is not eligible for activity node 'node-"),
                     (Node("bare", ActivityExecutionPlacement.Background), "VF-BG-001 (C3): Background execution is not eligible for activity node 'node-"),
                     (BackgroundLeaf("any", result: new ActivityResultContract(new("Any"), true, ActivityValuePolicy.Default, [])),
                         "VF-BG-001 (C3): Background execution is not eligible for activity node 'node-"),
                     (BackgroundLeaf("parent", children: [Node("child")]), "VF-BG-001 (C1): Background execution is not eligible for activity node 'node-"),
                     (BackgroundLeaf("stateful", BackgroundStatefulLeafAlias), "VF-BG-001 (C2): Background execution is not eligible for activity node 'node-"),
                     (BackgroundLeaf("stream", result: new ActivityResultContract(new(typeof(Stream).FullName!), true, ActivityValuePolicy.Default, [])),
                         "VF-BG-001 (C4): Background execution is not eligible for activity node 'node-"),
                     (BackgroundLeaf("sensitive", result: new ActivityResultContract(new("Int32"), true, ActivityValuePolicy.Default with { IsSensitive = true }, [])),
                         "VF-BG-001 (C5): Background execution is not eligible for activity node 'node-")
                 })
        {
            var template = Template("template-root", "hash-root", Node("root", leaf));
            var publication = Publication("definition-root", "version-root", "type.root", template);
            var reference = Reference(publication, ExecutableLayoutSidecar.Empty);
            var placer = CreatePlacer(new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]),
                new Sha256ActivityPlacementHasher());

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => placer.PlaceAsync(new(
                publication, template, reference,
                new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
                publication.ActivityTypeKey, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>())).AsTask());

            Assert.StartsWith(criterion, exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Placement_defers_the_type_criteria_when_the_publishing_host_does_not_know_the_runtime_type()
    {
        // A design-only shell (for example an agent designed without the agent runtime) cannot resolve the type; the
        // contract-visible criteria still pass, and admission and the worker check the type.
        var template = Template("template-root", "hash-root", Node("root", BackgroundLeaf("unknown", "test.not-registered-here")));
        var publication = Publication("definition-root", "version-root", "type.root", template);
        var reference = Reference(publication, ExecutableLayoutSidecar.Empty);
        var placer = CreatePlacer(new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]),
            new Sha256ActivityPlacementHasher());

        var placement = await placer.PlaceAsync(new(
            publication, template, reference,
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
            publication.ActivityTypeKey, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>()));

        var leaf = Assert.Single(Assert.Single(placement.Root.ChildSlots).Activities);
        Assert.Equal(ActivityExecutionPlacement.Background, leaf.ExecutionPlacement);
    }

    // Spec 1231 T033 (FR-031, User Story 5 scenario 5): a design-only shell defers the type checks, yet the step-variable
    // signals the pinned contract carries are refused at placement with VF-BG-001 (C9).
    [Theory]
    [InlineData("marker", "[AccessesUndeclaredVariables]")]
    [InlineData("writable", "input 'balance' is a VariableReference")]
    [InlineData("read-only", "input 'balance' is a ReadOnlyVariableReference")]
    public async Task Placement_without_the_runtime_type_refuses_a_contract_visible_step_variable_signal(string signal, string expected)
    {
        var unknown = BackgroundLeaf("unknown", "test.not-registered-here");
        var contract = unknown.ActivityContract!;
        IReadOnlyList<Elsa.Activities.Runtime.Core.Models.ActivityInputContract> inputs = signal == "marker"
            ? []
            :
            [
                new Elsa.Activities.Runtime.Core.Models.ActivityInputContract("balance", "Balance", new(VariableReferenceTypes.Alias), true, false, false, null, ActivityValuePolicy.Default)
                {
                    VariableReference = new ActivityInputVariableReference(
                        signal == "writable" ? ActivityVariableAccess.ReadWrite : ActivityVariableAccess.Read, new("Decimal"))
                }
            ];
        var leaf = new ExecutableNode(
            unknown.ExecutableNodeId, unknown.AuthoredActivityId, unknown.ActivityType, unknown.ActivityTypeVersion, unknown.Descriptor,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), ActivityExecutionPlacement.Background,
            activityContract: new Elsa.Activities.Runtime.Core.Models.ActivityContract(
                contract.ActivityTypeKey, contract.ContractVersion, contract.DescriptorKind, contract.DescriptorPayload,
                inputs, contract.Result, contract.Outcomes, contract.Activation, contract.SideEffectProfile,
                supportsBackgroundExecution: true, accessesUndeclaredVariables: signal == "marker"));
        var template = Template("template-root", "hash-root", Node("root", leaf));
        var publication = Publication("definition-root", "version-root", "type.root", template);
        var reference = Reference(publication, ExecutableLayoutSidecar.Empty);
        var placer = CreatePlacer(new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]),
            new Sha256ActivityPlacementHasher());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => placer.PlaceAsync(new(
            publication, template, reference,
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
            publication.ActivityTypeKey, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>())).AsTask());

        Assert.StartsWith("VF-BG-001 (C9): Background execution is not eligible for activity node 'node-", exception.Message, StringComparison.Ordinal);
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Placement_checks_the_background_node_as_pinned_with_the_occurrence_bindings()
    {
        // The template's own node has no bindings and passes; the occurrence binds a sensitive literal to its input,
        // which would travel unprotected to a worker (C10).
        var leaf = BackgroundLeaf("leaf");
        var contract = leaf.ActivityContract!;
        var withInput = new ExecutableNode(
            leaf.ExecutableNodeId, leaf.AuthoredActivityId, leaf.ActivityType, leaf.ActivityTypeVersion, leaf.Descriptor,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), ActivityExecutionPlacement.Background,
            activityContract: new Elsa.Activities.Runtime.Core.Models.ActivityContract(
                contract.ActivityTypeKey, contract.ContractVersion, contract.DescriptorKind, contract.DescriptorPayload,
                [new Elsa.Activities.Runtime.Core.Models.ActivityInputContract("token", "Token", new("String"), false, true, false, null, ActivityValuePolicy.Default)],
                contract.Result, contract.Outcomes, contract.Activation, contract.SideEffectProfile, supportsBackgroundExecution: true));
        var template = Template("template-leaf", "hash-leaf", withInput);
        var publication = Publication("definition-leaf", "version-leaf", "type.leaf", template);
        var reference = Reference(publication, ExecutableLayoutSidecar.Empty);
        var placer = CreatePlacer(new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]),
            new Sha256ActivityPlacementHasher());
        var sensitive = new ValueProtectionPolicy(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true);
        var binding = new RuntimeInputBinding("token", new("String"), sensitive, RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(new("String"), Json("\"p@ss\""), sensitive));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => placer.PlaceAsync(new(
            publication, template, reference,
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
            publication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding> { ["token"] = binding },
            new Dictionary<string, RuntimeOutputCapture>())).AsTask());

        Assert.StartsWith("VF-BG-001 (C10):", exception.Message, StringComparison.Ordinal);
        Assert.Contains("input 'token' is sensitive", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Placement_refuses_a_secret_reference_authored_in_an_occurrence_overlay()
    {
        // An occurrence inside a reusable activity is authored like any workflow node, so it gets the same
        // secret refusals against its template root. This root's consumer does not resolve inputs at CLR activation,
        // and the input is text, so only this refusal stands in the way.
        var overlay = new ExecutableActivityTemplateOccurrenceOverlay(
            "1",
            Json("""[{"referenceKey":"condition","value":{"value":{"name":"payments.api-key"},"expressionType":"Secret"}}]"""),
            null);
        var graphTemplate = Template(
            "template-graph",
            "hash-graph",
            Node("graph-root"),
            [new("definition-sequence", "version-sequence", "1.0.0", "template-sequence", "hash-sequence", "sequence", ActivityInvocationOrigin.Empty, null, "activity-graph", 0, overlay)]);
        var sequenceTemplate = Template(
            "template-sequence",
            "hash-sequence",
            new ExecutableNode(
                "source-owned-root", "source-owned-root", "type.sequence", "1", new("sequence", "1", Json("{}")),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
                new Dictionary<string, string>(), activityContract: RuntimeContractWithCondition("String")));
        var graphPublication = Publication("definition-graph", "version-graph", "type.graph", graphTemplate);
        var sequencePublication = Publication("definition-sequence", "version-sequence", "type.sequence", sequenceTemplate);
        var references = new[] { Reference(graphPublication, ExecutableLayoutSidecar.Empty), Reference(sequencePublication, ExecutableLayoutSidecar.Empty) };
        var placer = CreatePlacer(
            new PublicationStore([graphPublication, sequencePublication]),
            new TemplateReader([graphTemplate, sequenceTemplate]),
            new SourceReader(references),
            new Sha256ActivityPlacementHasher());

        var exception = await Assert.ThrowsAsync<ArgumentException>(() => placer.PlaceAsync(new(
            graphPublication,
            graphTemplate,
            references[0],
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
            graphPublication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding>(),
            new Dictionary<string, RuntimeOutputCapture>())).AsTask());

        Assert.Equal(
            Elsa.Workflows.Runtime.Core.Exceptions.SecretBindingDiagnostics.NonClrConsumerRefused(
                "sequence", "condition", "sequence").Message,
            exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Installed_occurrence_preserves_the_explicit_secret_refusal_without_a_runtime_alias(bool historicalAlias)
    {
        var input = Json("""[{"referenceKey":"Lines","value":{"value":{"name":"payments.api-key"},"expressionType":"Secret"}}]""");
        var expected = SecretBindingDiagnostics.SecretBindingRefused("write", nameof(WriteLines.Lines), SecretBindingRefusalReason.EchoedToOutput).Message;

        var aliasControl = await Assert.ThrowsAsync<ArgumentException>(() => PlaceInstalledWriteLines(input, registerAlias: true));
        Assert.Equal(expected, aliasControl.Message);

        var descriptorAlias = historicalAlias ? typeof(WriteLines).FullName : null;
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => PlaceInstalledWriteLines(input, descriptorAlias: descriptorAlias));
        Assert.Equal(expected, refusal.Message);
    }

    [Theory]
    [InlineData("999.0.0", null)]
    [InlineData(null, "Elsa.WriteLine")]
    public async Task Installed_occurrence_does_not_borrow_an_ambient_alias_for_an_invalid_pin_or_a_foreign_type(
        string? pin, string? descriptorAlias)
    {
        var input = Json("""[{"referenceKey":"Lines","value":{"value":{"name":"payments.api-key"},"expressionType":"Secret"}}]""");
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() =>
            PlaceInstalledWriteLines(input, registerAlias: true, pin: pin, descriptorAlias: descriptorAlias));

        Assert.Equal(SecretBindingDiagnostics.UnresolvedActivityTypeRefused("write", nameof(WriteLines.Lines)).Message, refusal.Message);
    }

    [Theory]
    [InlineData("Literal", false)]
    [InlineData("Object", true)]
    public async Task Installed_occurrence_validates_through_the_member_converter_and_keeps_authored_JSON(
        string expressionType, bool historicalAlias)
    {
        const string authored = """["first",3.10,true,null]""";
        var input = Json($$$"""[{"referenceKey":"Lines","value":{"value":{{{authored}}},"expressionType":"{{{expressionType}}}"}}]""");

        var placement = await PlaceInstalledWriteLines(input, descriptorAlias: historicalAlias ? typeof(WriteLines).FullName : null);

        var write = Assert.Single(placement.Root.DescendantsAndSelf(), node => node.ActivityType == "Elsa.WriteLines");
        var lines = write.InputBindings[nameof(WriteLines.Lines)];
        Assert.Equal(RuntimeInputBindingSource.Literal, lines.Source);
        Assert.Equal(authored, lines.Literal!.InlineValue!.Value.GetRawText());
    }

    [Fact]
    public async Task Registry_source_class_does_not_opt_in_to_occurrence_member_conversion()
    {
        var input = Json("""[{"referenceKey":"Lines","value":{"value":[42],"expressionType":"Literal"}}]""");

        var failure = await Assert.ThrowsAsync<ValueConversionPublicationException>(() => PlaceInstalledWriteLines(input, registryOnly: true));

        Assert.Contains("VF-COER-001", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Installed_occurrence_still_refuses_a_JSON_object_inside_WriteLines()
    {
        var input = Json("""[{"referenceKey":"Lines","value":{"value":[{"not":"a line"}],"expressionType":"Literal"}}]""");

        var failure = await Assert.ThrowsAsync<ValueConversionPublicationException>(() => PlaceInstalledWriteLines(input));

        Assert.Contains("VF-COER-001", failure.Message, StringComparison.Ordinal);
        Assert.Contains("WriteLines takes a list of strings, numbers or Booleans.", failure.InnerException?.Message, StringComparison.Ordinal);
    }

    private static async Task<ActivityTemplatePlacement> PlaceInstalledWriteLines(
        JsonElement inputs, bool registerAlias = false, string? pin = null, string? descriptorAlias = null, bool registryOnly = false)
    {
        const string key = "Elsa.WriteLines";
        var aliases = TestWellKnownTypeRegistry.Create();
        if (registerAlias)
        {
            aliases.RegisterType(typeof(WriteLines), key);
            aliases.RegisterType(typeof(WriteLine), "Elsa.WriteLine");
        }
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IWellKnownTypeRegistry>(aliases);
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        if (registryOnly)
            services.AddScoped<Registered.IActivityRegistry>(provider => new Registered.ActivityRegistry([],
                [new RegistryOnlyWriteLines(provider.GetServices<Registered.ActivityRegistration>().Single(item => item.Descriptor.Type == key))]));
        new WorkflowsPublishingFeature().ConfigureServices(services);
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var provider = scope.ServiceProvider;
        var registry = provider.GetRequiredService<Elsa.Activities.IActivityRegistry>();
        var registration = Assert.Single(registry.All, item => item.Descriptor.Type == key);
        Assert.Same(typeof(WriteLines), registration.ImplementationType);
        Assert.DoesNotContain(provider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == typeof(WriteLines));

        var inputCompiler = provider.GetRequiredService<RuntimeInputBindingCompiler>();
        var structureService = new SequenceOccurrenceStructureService();
        var outputCompiler = new RuntimeOutputCaptureCompiler(new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()]));
        var nodeCompiler = new ExecutableNodeCompiler(structureService, aliases, inputCompiler, outputCompiler) { InstalledRegistry = registry };
        var fixture = SecretBindingCompilerFixture.ClrActivityVersion(typeof(WriteLines));
        var version = new ActivityDefinitionVersion(pin ?? registration.Descriptor.Version, fixture.DefinitionId)
        {
            Id = fixture.Id,
            Definition = new ActivityDefinition { Id = fixture.DefinitionId, ActivityTypeKey = key, Category = "Test" },
            ProviderKey = fixture.ProviderKey,
            ProviderSchemaVersion = fixture.ProviderSchemaVersion,
            ConsumerKey = fixture.ConsumerKey,
            ConsumerSchemaVersion = fixture.ConsumerSchemaVersion,
            DescriptorPayload = JsonConversionContract.SerializeToElement(new ClrActivityDescriptor(descriptorAlias ?? key)),
            Inputs = fixture.Inputs
        };
        var write = Template("template-write", "hash-write", nodeCompiler.CompileSourceOwnedRoot(version));
        var overlay = new ExecutableActivityTemplateOccurrenceOverlay("1", inputs, null);
        var graph = Template("template-graph", "hash-graph", Node("graph-root"),
            [new("definition-write", "version-write", "1.0.0", write.TemplateId, write.TemplateHash,
                "write", ActivityInvocationOrigin.Empty, null, "activity-graph", 0, overlay)]);
        var graphPublication = Publication("definition-graph", "version-graph", "type.graph", graph);
        var writePublication = Publication("definition-write", "version-write", key, write);
        var references = new[] { Reference(graphPublication, ExecutableLayoutSidecar.Empty), Reference(writePublication, ExecutableLayoutSidecar.Empty) };
        var placer = new ActivityTemplatePlacer(new PublicationStore([graphPublication, writePublication]),
            new TemplateReader([graph, write]), new SourceReader(references), new Sha256ActivityPlacementHasher(),
            structureService, inputCompiler, outputCompiler, aliases);

        return await placer.PlaceAsync(new(graphPublication, graph, references[0],
            new([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]), graphPublication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>()));
    }

    private sealed class RegistryOnlyWriteLines(Registered.ActivityRegistration direct) : Registered.IActivitySource
    {
        public IEnumerable<Registered.ActivityRegistration> Activities() =>
            [new(typeof(WriteLines), direct.Descriptor, _ => throw new InvalidOperationException("Placement cannot activate an activity."))];
    }

    [Fact]
    public async Task Placement_preserves_nested_multi_slot_structure_and_exact_catalog_identity()
    {
        var fixture = Fixture.Create();
        var placement = await fixture.Placer.PlaceAsync(fixture.Request);

        var graphRoot = Assert.Single(Assert.Single(placement.Root.ChildSlots, x => x.Name == "activity-graph").Activities);
        Assert.Equal("type.if", graphRoot.ActivityType);
        Assert.Equal("version-if", graphRoot.Descriptor.Payload.GetProperty("definitionVersionId").GetString());
        var thenNode = Assert.Single(Assert.Single(graphRoot.ChildSlots, x => x.Name == "If.Then").Activities);
        var elseNode = Assert.Single(Assert.Single(graphRoot.ChildSlots, x => x.Name == "If.Else").Activities);
        Assert.Equal("type.then", thenNode.ActivityType);
        Assert.Equal("type.else", elseNode.ActivityType);
        Assert.All(new[] { placement.Root, graphRoot, thenNode, elseNode }, x => Assert.Equal(69, x.ExecutableNodeId.Length));
        Assert.Equal("composite-node", placement.Root.AuthoredActivityId);
        Assert.Equal("graph", placement.Root.Metadata["activity.templateNodeId"]);
        Assert.NotEqual(placement.Root.AuthoredActivityId, placement.Root.Metadata["activity.templateNodeId"]);
        Assert.All(
            placement.Root.DescendantsAndSelf().Where(x => !ReferenceEquals(x, placement.Root)),
            x => Assert.Equal(x.AuthoredActivityId, x.Metadata["activity.templateNodeId"]));
        Assert.Equal(graphRoot.ExecutableNodeId, placement.Root.Descriptor.Payload.GetProperty("entryNodeId").GetString());
        Assert.Equal(4, placement.LayoutSidecar.BoundarySegments.Count);
    }

    [Fact]
    public async Task Placement_rejects_a_generated_identity_collision()
    {
        var fixture = Fixture.Create(new ConstantHasher());
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Placer.PlaceAsync(fixture.Request).AsTask());
    }

    [Fact]
    public async Task Repeated_placements_are_deterministic_and_namespaced_by_invocation_origin()
    {
        var fixture = Fixture.Create();
        var first = await fixture.Placer.PlaceAsync(fixture.Request);
        var repeated = await fixture.Placer.PlaceAsync(fixture.Request);
        var moved = await fixture.Placer.PlaceAsync(fixture.Request with
        {
            InvocationOrigin = new ActivityInvocationOrigin([
                new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version"),
                new(ActivityInvocationOriginSegmentKind.AuthoredNode, "another-composite-node"),
                new(ActivityInvocationOriginSegmentKind.TemplateBoundary, "version-top")
            ])
        });

        Assert.Equal(first.Root.ExecutableNodeId, repeated.Root.ExecutableNodeId);
        Assert.NotEqual(first.Root.ExecutableNodeId, moved.Root.ExecutableNodeId);
        Assert.All(first.Root.DescendantsAndSelf(), x => Assert.Matches("^node-[0-9a-f]{64}$", x.ExecutableNodeId));
    }

    [Fact]
    public async Task Repeated_resumable_placements_keep_local_target_identity_but_namespace_canonical_ids()
    {
        var root = Node("wait");
        var template = new ExecutableActivityTemplate(
            "template-wait", "hash-wait", root,
            new Dictionary<string, WorkflowExecutableResumeTarget>
            {
                ["resume-target:delivery"] = new("resume-target:delivery", root.ExecutableNodeId, "OnDelivery", new Dictionary<string, string>())
            },
            [], [], [], "fingerprint", new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
        var publication = Publication("definition-wait", "version-wait", "type.wait", template);
        var reference = Reference(publication, ExecutableLayoutSidecar.Empty);
        var placer = CreatePlacer(
            new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]), new Sha256ActivityPlacementHasher());
        ActivityTemplatePlacementRequest Request(string authoredNode) => new(
            publication, template, reference,
            new([
                new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow"),
                new(ActivityInvocationOriginSegmentKind.AuthoredNode, authoredNode),
                new(ActivityInvocationOriginSegmentKind.TemplateBoundary, publication.DefinitionVersionId)
            ]),
            publication.ActivityTypeKey, new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>());

        var first = Assert.Single((await placer.PlaceAsync(Request("first"))).ResumeTargets.Values);
        var second = Assert.Single((await placer.PlaceAsync(Request("second"))).ResumeTargets.Values);

        Assert.NotEqual(first.ResumeTargetId, second.ResumeTargetId);
        Assert.Equal("resume-target:delivery", first.LocalResumeTargetId);
        Assert.Equal(first.LocalResumeTargetId, second.LocalResumeTargetId);
    }

    [Fact]
    public async Task Unrelated_sibling_changes_do_not_renumber_an_existing_subtree()
    {
        var beforeFixture = Fixture.Create();
        var afterFixture = Fixture.Create(includeUnrelatedRoot: true);
        var before = await beforeFixture.Placer.PlaceAsync(beforeFixture.Request);
        var after = await afterFixture.Placer.PlaceAsync(afterFixture.Request);

        static ExecutableNode Then(ExecutableNode root)
        {
            var graph = Assert.Single(root.ChildSlots, x => x.Name == "activity-graph");
            var ifNode = Assert.Single(graph.Activities, x => x.ActivityType == "type.if");
            return Assert.Single(ifNode.ChildSlots, x => x.Name == "If.Then").Activities.Single();
        }
        Assert.Equal(Then(before.Root).ExecutableNodeId, Then(after.Root).ExecutableNodeId);
    }

    [Fact]
    public async Task Retired_exact_child_closed_into_selected_parent_remains_placeable()
    {
        var fixture = Fixture.Create(nestedLifecycle: ActivityDefinitionVersionLifecycle.Retired);

        var placement = await fixture.Placer.PlaceAsync(fixture.Request);

        Assert.NotNull(placement.Root);
    }

    [Fact]
    public async Task Revoked_closed_child_and_retired_direct_selection_are_blocked()
    {
        var revoked = Fixture.Create(nestedLifecycle: ActivityDefinitionVersionLifecycle.Revoked);
        var retiredRoot = Fixture.Create();
        retiredRoot.Request.Publication.Lifecycle = ActivityDefinitionVersionLifecycle.Retired;

        await Assert.ThrowsAsync<InvalidOperationException>(() => revoked.Placer.PlaceAsync(revoked.Request).AsTask());
        await Assert.ThrowsAsync<InvalidOperationException>(() => retiredRoot.Placer.PlaceAsync(retiredRoot.Request).AsTask());
    }

    [Fact]
    public async Task Deep_dependency_traversal_is_iterative_and_observes_cancellation()
    {
        const int depth = 1500;
        var templates = new List<ExecutableActivityTemplate>();
        var publications = new List<ActivityDefinitionVersionPublication>();
        var references = new List<WorkflowExecutableSourceReference>();
        for (var index = depth - 1; index >= 0; index--)
        {
            var child = index == depth - 1
                ? Array.Empty<ExecutableActivityTemplateDependency>()
                : [new ExecutableActivityTemplateDependency($"definition-{index + 1}", $"version-{index + 1}", "1.0.0", $"template-{index + 1}", $"hash-{index + 1}", $"occurrence-{index + 1}", ActivityInvocationOrigin.Empty)];
            var template = new ExecutableActivityTemplate(
                $"template-{index}", $"hash-{index}", Node($"local-{index}"),
                new Dictionary<string, WorkflowExecutableResumeTarget>(), child, [], [], "fingerprint",
                new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);
            var publication = Publication($"definition-{index}", $"version-{index}", $"type-{index}", template);
            templates.Add(template);
            publications.Add(publication);
            references.Add(Reference(publication, ExecutableLayoutSidecar.Empty));
        }
        var placer = CreatePlacer(
            new PublicationStore(publications), new TemplateReader(templates), new SourceReader(references), new Sha256ActivityPlacementHasher());
        var rootPublication = publications.Single(x => x.DefinitionVersionId == "version-0");
        var rootTemplate = templates.Single(x => x.TemplateId == "template-0");
        var request = new ActivityTemplatePlacementRequest(
            rootPublication, rootTemplate, references.Single(x => x.SourceReferenceId == rootPublication.SourceReferenceId),
            new([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow")]), "type-0",
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>());

        var result = await placer.PlaceAsync(request);
        Assert.Equal(depth, result.Root.DescendantsAndSelf().Count());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => placer.PlaceAsync(request, cancellation.Token).AsTask());
    }

    [Fact]
    public async Task Placement_preserves_intrinsic_identity_of_template_nodes()
    {
        var value = new RuntimeInputBinding(
            WorkflowIntrinsicInputKeys.Value,
            new ValueTypeDescriptor("System.String"),
            ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(
                new ValueTypeDescriptor("System.String"),
                Json("\"updated\""),
                ValueProtectionPolicy.InstanceInline));
        var intrinsic = new ExecutableNode(
            "local-set", "set", "elsa.intrinsic.set", "1.0.0",
            new("intrinsic", "1", Json("{}")),
            new Dictionary<string, RuntimeInputBinding> { [value.InputName] = value },
            new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(),
            intrinsicKind: WorkflowIntrinsicKind.Set,
            intrinsicVariable: new RuntimeVariableReference("target", "scope-root"));
        var root = new ExecutableNode(
            "local-root", "local-root", "local", "1", new("local", "1", Json("{}")),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
            [new ExecutableChildSlot("Body", [intrinsic])]);
        var template = Template("template-intrinsic", "hash-intrinsic", root);
        var publication = Publication("definition-intrinsic", "version-intrinsic", "type.intrinsic", template);
        var reference = Reference(publication, ExecutableLayoutSidecar.Empty);
        var placer = CreatePlacer(
            new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]),
            new Sha256ActivityPlacementHasher());

        var placement = await placer.PlaceAsync(new(
            publication, template, reference,
            new([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow")]), "type.intrinsic",
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>()));

        var placed = Assert.Single(Assert.Single(placement.Root.ChildSlots).Activities);
        Assert.Equal(WorkflowIntrinsicKind.Set, placed.IntrinsicKind);
        Assert.Equal("target", placed.IntrinsicVariable?.VariableKey);
    }

    [Fact]
    public async Task Closed_scope_body_references_follow_the_placement_and_the_boundary_is_marked()
    {
        // Body node "format" reads body node "compute"'s result and a graph variable by their
        // template-local identities; both must point at this placement's identities.
        var (placer, request) = ClosedScopeGraph(scopeModel: "closed");

        var placement = await placer.PlaceAsync(request);

        Assert.Equal("closed", placement.Root.Metadata[RuntimeMetadataKeys.ActivityExecutionScope]);
        var body = Assert.Single(placement.Root.ChildSlots, x => x.Name == "activity-graph").Activities;
        var compute = Assert.Single(body, x => !x.InputBindings.ContainsKey("total"));
        var format = Assert.Single(body, x => x.InputBindings.ContainsKey("total"));
        var result = format.InputBindings["condition"].ActivityResult!;
        Assert.Equal(compute.ExecutableNodeId, result.ProducerExecutableNodeId);
        Assert.Equal(compute.ExecutableNodeId, result.ProducerScopeId);
        Assert.Equal(placement.Root.ExecutableNodeId, format.InputBindings["total"].Variable!.DeclaringScopeId);
    }

    [Theory]
    [InlineData("""{"referenceKey":"total","declaringScopeId":null}""")]
    [InlineData("""{"referenceKey":"total","declaringScopeId":""}""")]
    [InlineData("\"total\"")]
    public async Task A_closed_scope_variable_read_without_a_named_scope_reads_the_graph_variable(string reference)
    {
        // Studio writes a root-scope reference with a null scope; it is the graph's variable, as "workflow" is.
        var (placer, request) = ClosedScopeGraph(
            scopeModel: "closed",
            formatInputs: $$$"""[{"referenceKey":"total","value":{"value":{{{reference}}},"expressionType":"Variable"}}]""");

        var placement = await placer.PlaceAsync(request);

        var format = placement.Root.DescendantsAndSelf().Single(x => x.InputBindings.ContainsKey("total"));
        Assert.Equal(placement.Root.ExecutableNodeId, format.InputBindings["total"].Variable!.DeclaringScopeId);
    }

    [Fact]
    public async Task Two_placements_of_a_closed_scope_body_get_independent_references()
    {
        var (placer, request) = ClosedScopeGraph(scopeModel: "closed");
        var other = request with
        {
            InvocationOrigin = new([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version"), new(ActivityInvocationOriginSegmentKind.AuthoredNode, "second")])
        };

        var first = await placer.PlaceAsync(request);
        var second = await placer.PlaceAsync(other);

        var firstFormat = first.Root.DescendantsAndSelf().Single(x => x.InputBindings.ContainsKey("total"));
        var secondFormat = second.Root.DescendantsAndSelf().Single(x => x.InputBindings.ContainsKey("total"));
        Assert.NotEqual(firstFormat.InputBindings["condition"].ActivityResult!.ProducerExecutableNodeId, secondFormat.InputBindings["condition"].ActivityResult!.ProducerExecutableNodeId);
        Assert.Equal(first.Root.ExecutableNodeId, firstFormat.InputBindings["total"].Variable!.DeclaringScopeId);
        Assert.Equal(second.Root.ExecutableNodeId, secondFormat.InputBindings["total"].Variable!.DeclaringScopeId);
    }

    [Fact]
    public async Task A_template_compiled_before_closed_scopes_keeps_its_references_and_is_not_marked()
    {
        // Published versions keep their behaviour: no scopeModel, no remap, no marker.
        var (placer, request) = ClosedScopeGraph(scopeModel: null);

        var placement = await placer.PlaceAsync(request);

        Assert.False(placement.Root.Metadata.ContainsKey(RuntimeMetadataKeys.ActivityExecutionScope));
        var format = placement.Root.DescendantsAndSelf().Single(x => x.InputBindings.ContainsKey("total"));
        Assert.Equal("compute", format.InputBindings["condition"].ActivityResult!.ProducerExecutableNodeId);
        Assert.Equal("workflow", format.InputBindings["total"].Variable!.DeclaringScopeId);
    }

    [Fact]
    public async Task The_result_linker_accepts_a_closed_scope_body_result_and_still_refuses_a_legacy_one()
    {
        // The original failure: a body ActivityResult kept its template-local producer id, so the workflow publish refused it
        // with VF-COER-001. A closed-scope body links; a template compiled before closed scopes fails as it did.
        var linker = new ActivityResultConversionPlanLinker(new ValueConversionPlanResolver());
        var (closedPlacer, closedRequest) = ClosedScopeGraph(scopeModel: "closed");
        var (legacyPlacer, legacyRequest) = ClosedScopeGraph(scopeModel: null);

        var closed = linker.Link((await closedPlacer.PlaceAsync(closedRequest)).Root);
        var legacy = await legacyPlacer.PlaceAsync(legacyRequest);

        var format = closed.DescendantsAndSelf().Single(x => x.InputBindings.ContainsKey("total"));
        Assert.Equal(RuntimeInputBindingSource.ActivityResult, format.InputBindings["condition"].Source);
        var exception = Assert.ThrowsAny<Exception>(() => linker.Link(legacy.Root));
        Assert.Contains("VF-COER-001", exception.Message);
    }

    [Fact]
    public async Task A_closed_scope_input_pick_reads_the_graph_input_and_a_capture_writes_the_graph_variable()
    {
        // Studio picks a graph input as Input {referenceKey}; an authored output capture targets a graph
        // variable. Both compile against this placement's graph.
        var (placer, request) = ClosedScopeGraph(
            scopeModel: "closed",
            formatInputs: """[{"referenceKey":"total","value":{"value":{"referenceKey":"amount"},"expressionType":"Input"}}]""",
            computeOutputs: """[{"referenceKey":"result","value":{"value":{"referenceKey":"total","declaringScopeId":"workflow"},"expressionType":"Variable"}}]""");

        var placement = await placer.PlaceAsync(request);

        var body = placement.Root.DescendantsAndSelf().Where(x => x.Metadata.GetValueOrDefault("activity.templateNodeId") == "source-owned-root").ToArray();
        var format = Assert.Single(body, x => x.InputBindings.TryGetValue("total", out var total) && total.Source == RuntimeInputBindingSource.WorkflowRequest);
        Assert.Equal("amount", format.InputBindings["total"].WorkflowRequest!.MemberKey);
        var capture = Assert.Single(Assert.Single(body, x => x.OutputCaptures.Count > 0).OutputCaptures.Values);
        Assert.Equal(placement.Root.ExecutableNodeId, capture.Metadata[RuntimeMetadataKeys.CaptureTargetScopeId]);
        Assert.Equal("total", capture.Metadata[RuntimeMetadataKeys.TargetVariableReferenceKey]);
        Assert.Equal("elsa.json", capture.StorageDriverKey);
        Assert.Equal("object", capture.Type.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Placed_owner_facts_preserve_graph_variables_and_body_reference_keys_at_the_real_boundary(bool requestRead)
    {
        var (placer, request) = ClosedScopeGraph("closed",
            formatInputs: requestRead ? """[{"referenceKey":"total","value":{"value":{"referenceKey":"amount"},"expressionType":"Input"}}]""" : null,
            includeGraphContract: true);
        request = request with
        {
            BoundaryInputBindings = new Dictionary<string, RuntimeInputBinding>
            {
                ["amount"] = new("amount", new("Object"), ValueProtectionPolicy.InstanceInline,
                    RuntimeInputBindingSource.WorkflowRequest, workflowRequest: new("OuterAmount"))
            }
        };
        var placed = await placer.PlaceAsync(request);
        var facts = ActivityTemplatePlacer.DescribeDataSelectionFacts(placed.Root, ["OuterAmount"],
            new Dictionary<string, IReadOnlyCollection<string>> { ["workflow"] = ["not-a-graph-variable"] });
        ActivityTemplateDataSelectionGuard.Validate(placed.Root, true, facts);
        Assert.Equal(new[] { "OuterAmount" }, facts.RequestMembersByConsumer[placed.Root.ExecutableNodeId]);
        var format = placed.Root.DescendantsAndSelf().Single(node => node.InputBindings.ContainsKey("total"));
        Assert.Equal(new[] { "amount" }, facts.RequestMembersByConsumer[format.ExecutableNodeId]);
        Assert.DoesNotContain("workflow", facts.VisibleVariableScopesByConsumer[format.ExecutableNodeId]);
        Assert.Equal(new[] { "total" }, facts.VariableDeclarations[placed.Root.ExecutableNodeId]);
    }

    [Fact]
    public async Task Closed_graph_refuses_an_explicit_native_state_declaration_with_a_read_only_script()
    {
        var node = await new WorkflowExecutableCompilerTests().NativeStateScriptNodeAsync();
        var (placer, request) = ClosedScopeGraph("closed", computeRoot: node);
        var error = await Assert.ThrowsAsync<Elsa.Workflows.Design.Validations.Core.Models.ActivityDataSelectionRejectedException>(
            () => placer.PlaceAsync(request).AsTask());
        Assert.Contains(error.Findings, finding => finding.Type == "VF-STATE-002");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Default")]
    [InlineData("Literal")]
    public async Task Nested_graph_keeps_its_portable_default_unbound_until_boundary_execution(string? callerSyntax)
    {
        const string key = "amount";
        const string consumer = "elsa.graph-activity";
        var defaultSource = JsonSerializer.SerializeToElement("42");
        var payload = Json("""
            {"inputs":[{"referenceKey":"amount","name":"Amount","type":{"alias":"Int32"},
              "default":{"syntax":"JavaScript","value":"42"}}]}
            """);
        var input = new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(
            key, "Amount", new("Int32"), isRequired: false, isNullable: false, hasDefault: true,
            defaultValue: defaultSource, policy: ActivityValuePolicy.Default);
        var result = new ActivityResultContract(new ValueTypeDescriptor(TypeAliasConvention.AnyAlias), isRequired: true,
            ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result }, projections: []);
        var pinned = new Elsa.Activities.Runtime.Core.Models.ActivityContract(
            "type.compute", "1", consumer, payload, [input], result, [ActivityOutcomes.Done], new(consumer, consumer));
        var node = new ExecutableNode("nested-graph", "nested-graph", "type.compute", "1", new(consumer, "1", payload),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
            activityContract: pinned);
        var contract = new Elsa.Activities.Design.Core.Models.ActivityContract("1",
            [new(key, "Amount", new("Int32"), false, false, new("JavaScript", defaultSource), "elsa.json")], [], []);
        var authored = callerSyntax is null ? "[]" : JsonSerializer.Serialize(new[]
        {
            new { referenceKey = key, value = new { value = 17, expressionType = callerSyntax } },
        });
        var (placer, request) = ClosedScopeGraph("closed", formatInputs: "[]", computeRoot: node,
            computeInputs: authored, computeContract: contract);

        var placement = await placer.PlaceAsync(request);
        var nested = Assert.Single(placement.Root.DescendantsAndSelf(), node => node.ActivityType == "type.compute");

        if (callerSyntax == "Literal")
            Assert.Equal(17, nested.InputBindings[key].LiteralValue!.Value.GetInt32());
        else
            Assert.False(nested.InputBindings.ContainsKey(key));
        Assert.Equal("42", Assert.Single(nested.DescriptorPayload.GetProperty("inputs").EnumerateArray())
            .GetProperty("default").GetProperty("value").GetString());
    }

    private static (ActivityTemplatePlacer Placer, ActivityTemplatePlacementRequest Request) ClosedScopeGraph(
        string? scopeModel,
        string? formatInputs = null,
        string? computeOutputs = null,
        bool includeGraphContract = false,
        ExecutableNode? computeRoot = null,
        string? computeInputs = null,
        Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver? readResolver = null,
        Elsa.Serialization.Core.IWellKnownTypeRegistry? registry = null,
        Elsa.Activities.Design.Core.Models.ActivityContract? computeContract = null)
    {
        var formatOverlay = new ExecutableActivityTemplateOccurrenceOverlay(
            "1",
            Json(formatInputs ?? """
                 [
                   {"referenceKey":"condition","value":{"value":{"producerNodeId":"compute","projectionKey":"result","producerScopeId":"compute"},"expressionType":"ActivityResult"}},
                   {"referenceKey":"total","value":{"value":{"referenceKey":"total","declaringScopeId":"workflow"},"expressionType":"Variable"}}
                 ]
                 """),
            null);
        var emptyOverlay = new ExecutableActivityTemplateOccurrenceOverlay("1", Json(computeInputs ?? "[]"), null, computeOutputs is null ? null : Json(computeOutputs));
        var payload = scopeModel is null
            ? Json("""{"entryOccurrenceId":"compute"}""")
            : Json($$"""{"entryOccurrenceId":"compute","scopeModel":"{{scopeModel}}","variables":[{"referenceKey":"total","name":"Total","type":{"alias":"object","collectionKind":"Single"},"storageDriverKey":"elsa.json"}]}""");
        var graphRoot = new ExecutableNode("graph-boundary", "graph-boundary", "elsa.graph-activity", "1",
            new RuntimeActivityDescriptor("elsa.graph-activity", "1", payload),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
            activityContract: includeGraphContract ? RuntimeContractWithInputs(["amount"], []) : null);
        var graphTemplate = Template("template-graph", "hash-graph", graphRoot,
        [
            new("definition-compute", "version-compute", "1.0.0", "template-compute", "hash-compute", "compute", ActivityInvocationOrigin.Empty, null, "activity-graph", 0, emptyOverlay),
            new("definition-format", "version-format", "1.0.0", "template-format", "hash-format", "format", ActivityInvocationOrigin.Empty, null, "activity-graph", 1, formatOverlay)
        ]);
        var computeTemplate = Template("template-compute", "hash-compute", computeRoot ?? new ExecutableNode(
            "source-owned-root", "source-owned-root", "type.compute", "1", new("compute", "1", Json("{}")),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), activityContract: RuntimeContractWithInputs(["condition"], ["result"])));
        var formatTemplate = Template("template-format", "hash-format", new ExecutableNode(
            "source-owned-root", "source-owned-root", "type.format", "1", new("format", "1", Json("{}")),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(),
            new Dictionary<string, string>(), activityContract: RuntimeContractWithInputs(["condition", "total"], [])));
        var graphPublication = Publication("definition-graph", "version-graph", "type.graph", graphTemplate);
        var computePublication = Publication("definition-compute", "version-compute", "type.compute", computeTemplate, computeContract);
        var formatPublication = Publication("definition-format", "version-format", "type.format", formatTemplate);
        var references = new[]
        {
            Reference(graphPublication, ExecutableLayoutSidecar.Empty),
            Reference(computePublication, ExecutableLayoutSidecar.Empty),
            Reference(formatPublication, ExecutableLayoutSidecar.Empty)
        };
        var placer = CreatePlacer(
            new PublicationStore([graphPublication, computePublication, formatPublication]),
            new TemplateReader([graphTemplate, computeTemplate, formatTemplate]),
            new SourceReader(references),
            new Sha256ActivityPlacementHasher(), readResolver, registry);
        return (placer, new(
            graphPublication,
            graphTemplate,
            references[0],
            new ActivityInvocationOrigin([new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version")]),
            graphPublication.ActivityTypeKey,
            new Dictionary<string, RuntimeInputBinding>(),
            new Dictionary<string, RuntimeOutputCapture>()));
    }

    private static Elsa.Activities.Runtime.Core.Models.ActivityContract RuntimeContractWithInputs(string[] inputKeys, string[] projectionKeys) => new(
        "type.local",
        "1",
        "local",
        Json("{}"),
        inputKeys.Select(key => new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(
            key,
            key,
            new ValueTypeDescriptor("Object"),
            isRequired: false,
            isNullable: true,
            hasDefault: false,
            defaultValue: null,
            policy: ActivityValuePolicy.Default)).ToArray(),
        new ActivityResultContract(
            new ValueTypeDescriptor("Object"),
            isRequired: true,
            policy: ActivityValuePolicy.Default,
            projections: projectionKeys.Select(key => new ActivityResultProjectionContract(
                key, "$", new ValueTypeDescriptor("Object"), isRequired: false, ActivityValuePolicy.Default)).ToArray()),
        [ActivityOutcomes.Done],
        new ActivityActivationRequirement("type.local", "local"));

    private sealed record Fixture(ActivityTemplatePlacer Placer, ActivityTemplatePlacementRequest Request)
    {
        public static Fixture Create(
            IActivityPlacementHasher? hasher = null,
            bool includeUnrelatedRoot = false,
            ActivityDefinitionVersionLifecycle nestedLifecycle = ActivityDefinitionVersionLifecycle.Active,
            bool includeInternalNodes = false)
        {
            var thenTemplate = Template(
                "template-then",
                "hash-then",
                includeInternalNodes ? Node("then", Node("then-internal")) : Node("then"));
            var elseTemplate = Template("template-else", "hash-else", Node("else"));
            var ifTemplate = Template(
                "template-if",
                "hash-if",
                includeInternalNodes ? Node("if", Node("if-internal")) : Node("if"));
            var unrelatedTemplate = Template("template-unrelated", "hash-unrelated", Node("unrelated"));
            var graphDescriptor = new RuntimeActivityDescriptor("elsa.graph-activity", "1", Json("""{"entryOccurrenceId":"if"}"""));
            var graphRoot = new ExecutableNode("graph", "graph", "elsa.graph-activity", "1", graphDescriptor,
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>());
            var dependencies = new List<ExecutableActivityTemplateDependency>
            {
                new("definition-if", "version-if", "1.0.0", "template-if", "hash-if", "if", ActivityInvocationOrigin.Empty, null, "activity-graph", 0),
                new("definition-then", "version-then", "1.0.0", "template-then", "hash-then", "then", ActivityInvocationOrigin.Empty, "if", "If.Then", 0),
                new("definition-else", "version-else", "1.0.0", "template-else", "hash-else", "else", ActivityInvocationOrigin.Empty, "if", "If.Else", 0)
            };
            if (includeUnrelatedRoot)
                dependencies.Add(new("definition-unrelated", "version-unrelated", "1.0.0", "template-unrelated", "hash-unrelated", "unrelated", ActivityInvocationOrigin.Empty, null, "activity-graph", 1));
            var topTemplate = new ExecutableActivityTemplate(
                "template-top", "hash-top", graphRoot, new Dictionary<string, WorkflowExecutableResumeTarget>(),
                dependencies, [], [], "fingerprint", new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);

            var publications = new[]
            {
                Publication("definition-top", "version-top", "type.graph", topTemplate),
                Publication("definition-if", "version-if", "type.if", ifTemplate),
                Publication("definition-then", "version-then", "type.then", thenTemplate),
                Publication("definition-else", "version-else", "type.else", elseTemplate),
                Publication("definition-unrelated", "version-unrelated", "type.unrelated", unrelatedTemplate)
            };
            publications.Single(x => x.DefinitionVersionId == "version-then").Lifecycle = nestedLifecycle;
            var references = publications.Select(x => Reference(x, new ExecutableLayoutSidecar([
                new(x.DefinitionVersionId, ActivityInvocationOrigin.Empty, x.TemplateHash,
                    [new("local", "authored", "local", 10, 20)], [])
            ]))).ToArray();
            var publicationStore = new PublicationStore(publications);
            var templateStore = new TemplateReader([topTemplate, ifTemplate, thenTemplate, elseTemplate, unrelatedTemplate]);
            var sourceStore = new SourceReader(references);
            var placer = CreatePlacer(publicationStore, templateStore, sourceStore, hasher ?? new Sha256ActivityPlacementHasher());
            var origin = new ActivityInvocationOrigin([
                new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version"),
                new(ActivityInvocationOriginSegmentKind.AuthoredNode, "composite-node"),
                new(ActivityInvocationOriginSegmentKind.TemplateBoundary, "version-top")
            ]);
            return new(placer, new(publications[0], topTemplate, references[0], origin, "type.graph",
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>()));
        }
    }

    private static ExecutableActivityTemplate Template(
        string id,
        string hash,
        ExecutableNode root,
        IReadOnlyCollection<ExecutableActivityTemplateDependency>? directDependencies = null) => new(
        id, hash, root, new Dictionary<string, WorkflowExecutableResumeTarget>(), directDependencies ?? [], [], [], "fingerprint",
        new Dictionary<string, string>(), DateTimeOffset.UnixEpoch);

    private static Elsa.Activities.Runtime.Core.Models.ActivityContract RuntimeContractWithCondition(string conditionTypeAlias = "Boolean") => new(
        "type.sequence",
        "1",
        "sequence",
        Json("{}"),
        [new Elsa.Activities.Runtime.Core.Models.ActivityInputContract(
            "condition",
            "Condition",
            new ValueTypeDescriptor(conditionTypeAlias),
            isRequired: true,
            isNullable: false,
            hasDefault: false,
            defaultValue: null,
            policy: ActivityValuePolicy.Default)],
        new ActivityResultContract(
            new ValueTypeDescriptor("Object"),
            isRequired: true,
            policy: ActivityValuePolicy.Default,
            projections: []),
        [ActivityOutcomes.Done],
        new ActivityActivationRequirement("type.sequence", "sequence"));

    private static ActivityTemplatePlacer CreatePlacer(
        IActivityDefinitionVersionPublicationStore publications,
        IExecutableActivityTemplateReader templates,
        IWorkflowExecutableSourceReferenceReader references,
        IActivityPlacementHasher hasher,
        Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver? readResolver = null,
        Elsa.Serialization.Core.IWellKnownTypeRegistry? registry = null) => new(
        publications,
        templates,
        references,
        hasher,
        new SequenceOccurrenceStructureService(),
        new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create()),
        new RuntimeOutputCaptureCompiler(new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()])),
        registry ?? BackgroundLeafTypes(),
        readResolver);

    private static Elsa.Serialization.Core.IWellKnownTypeRegistry BackgroundLeafTypes()
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(BackgroundWriteLeaf), BackgroundWriteLeafAlias);
        registry.RegisterType(typeof(BackgroundVariableReaderLeaf), BackgroundVariableReaderLeafAlias);
        registry.RegisterType(typeof(BackgroundStatefulLeaf), BackgroundStatefulLeafAlias);
        return registry;
    }

    private const string BackgroundWriteLeafAlias = "test.background-write-leaf";
    private const string BackgroundVariableReaderLeafAlias = "test.background-variable-reader-leaf";
    private const string BackgroundStatefulLeafAlias = "test.background-stateful-leaf";

    // An eligible background leaf as a template provider compiles it: a pinned contract naming a registered,
    // [BackgroundExecutionSafe] CLR type through its activation capability.
    private static ExecutableNode BackgroundLeaf(
        string id,
        string alias = BackgroundWriteLeafAlias,
        ActivityResultContract? result = null,
        ExecutableNode[]? children = null)
    {
        var contract = new Elsa.Activities.Runtime.Core.Models.ActivityContract(
            alias, "1", "clr", Json("{}"), [],
            result ?? new ActivityResultContract(new("Int32"), true, ActivityValuePolicy.Default, []), ["Done"],
            new ActivityActivationRequirement("clr", alias), SideEffectProfile.External, supportsBackgroundExecution: true);
        return children is null
            ? new(id, id, alias, "1", new(WellKnownRuntimeActivityConsumers.ClrActivity, "1", Json("{}")),
                new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), ActivityExecutionPlacement.Background,
                activityContract: contract)
            : new(executableNodeId: id, authoredActivityId: id, activityType: alias, activityTypeVersion: "1",
                descriptorType: WellKnownRuntimeActivityConsumers.ClrActivity, descriptorPayload: Json("{}"),
                inputBindings: new Dictionary<string, RuntimeInputBinding>(), metadata: new Dictionary<string, string>(),
                childSlots: [new ExecutableChildSlot("Activities", children)], activityContract: contract,
                executionPlacement: ActivityExecutionPlacement.Background);
    }

    [Elsa.Activities.Runtime.Core.Attributes.BackgroundExecutionSafe]
    private sealed class BackgroundWriteLeaf : Activity<int>
    {
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    [Elsa.Activities.Runtime.Core.Attributes.BackgroundExecutionSafe]
    private sealed class BackgroundStatefulLeaf : Activity<int>, Elsa.Activities.Runtime.Core.Contracts.IStatefulActivity
    {
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));

        public ValueTask<ActivityTransition> ResumeAsync(Elsa.Activities.Runtime.Core.Models.ActivityResumeRequest request) => throw new NotSupportedException();
    }

    [Elsa.Activities.Runtime.Core.Attributes.BackgroundExecutionSafe]
    private sealed class BackgroundVariableReaderLeaf : Activity<int>, IRuntimeScopedVariableReader
    {
        protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(1));
    }

    private static ExecutableNode Node(string id, params ExecutableNode[] children) => new(
        id, id, "local", "1", new("local", "1", Json("{}")),
        new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>(),
        children.Length == 0 ? [] : [new ExecutableChildSlot("Activities", children)]);

    private static ExecutableNode Node(string id, ActivityExecutionPlacement placement) => new(
        id, id, "local", "1", new("local", "1", Json("{}")),
        new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, string>(), placement);

    private static ActivityDefinitionVersionPublication Publication(
        string definitionId,
        string versionId,
        string activityTypeKey,
        ExecutableActivityTemplate template,
        Elsa.Activities.Design.Core.Models.ActivityContract? contract = null) => new()
    {
        Id = versionId,
        DefinitionId = definitionId,
        DefinitionVersionId = versionId,
        Version = "1.0.0",
        ActivityTypeKey = activityTypeKey,
        Contract = contract ?? new("1", [], [], []),
        Provider = new("test", "1", Json("{}")),
        TemplateId = template.TemplateId,
        TemplateHash = template.TemplateHash,
        SourceReferenceId = $"source-{versionId}",
        ProviderFingerprint = "fingerprint",
        DirectDependencyCount = template.DirectDependencies.Count,
        ClosedTemplateCount = template.ClosedTemplates.Count,
        RuntimeRequirements = [],
        Lifecycle = ActivityDefinitionVersionLifecycle.Active
    };

    private static WorkflowExecutableSourceReference Reference(
        ActivityDefinitionVersionPublication publication,
        ExecutableLayoutSidecar sidecar) => new(
        publication.SourceReferenceId, publication.TemplateId, "ActivityDefinitionVersion", publication.DefinitionVersionId,
        publication.Version, publication.DefinitionId, publication.DefinitionVersionId, publication.Version,
        DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, WorkflowExecutableReferenceScope.Published, LayoutSidecar: sidecar);

    private static JsonElement Json(string value) => JsonDocument.Parse(value).RootElement.Clone();

    private static ActivityInvocationOrigin ReadOrigin(ExecutableNode node) => new(
        JsonSerializer.Deserialize<ActivityInvocationOriginSegment[]>(node.Metadata["activity.invocationOrigin"]) ?? []);

    private sealed class ConstantHasher : IActivityPlacementHasher
    {
        public string ComputeHash(byte[] canonicalOrigin) => new('a', 64);
    }

    private sealed class SequenceOccurrenceStructureService : IActivityStructureService
    {
        public IReadOnlyCollection<ActivityChildProjection> ProjectChildren(ActivityNode activity) => [];
        public ActivityNode ReplaceChildren(ActivityNode activity, IReadOnlyCollection<ActivityChildProjection> childProjections) => activity;
        public ActivityNodeStructure? CompileExecutableStructure(ActivityNode activity) => activity.Structure;
        public IReadOnlyCollection<Elsa.Expressions.Core.Models.VariableDefinition> ProjectScopedVariables(ActivityNode activity) => [];
        public bool SupportsScopedVariables(ActivityNode activity) => false;

        public ActivityNodeStructure RemapExecutableStructure(
            ActivityNodeStructure structure,
            IReadOnlyDictionary<string, string> authoredToExecutableNodeIds)
        {
            var authoredIds = structure.Payload.GetProperty("activities")
                .EnumerateArray()
                .Select(value => value.GetString()!)
                .ToArray();
            var remapped = structure.Payload.EnumerateObject()
                .ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
            remapped["activities"] = JsonSerializer.SerializeToElement(authoredIds.Select(id => authoredToExecutableNodeIds[id]).ToArray());
            return new(structure.Kind, structure.SchemaVersion, JsonSerializer.SerializeToElement(remapped));
        }
    }

    private sealed class PublicationStore(IEnumerable<ActivityDefinitionVersionPublication> values) : IActivityDefinitionVersionPublicationStore
    {
        private readonly IReadOnlyDictionary<string, ActivityDefinitionVersionPublication> _values = values.ToDictionary(x => x.DefinitionVersionId);
        public Task<ActivityDefinitionVersionPublication?> FindAsync(string definitionVersionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_values.GetValueOrDefault(definitionVersionId));
        public Task<IReadOnlyList<ActivityDefinitionVersionPublication>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ActivityDefinitionVersionPublication>>(_values.Values.Where(x => x.DefinitionId == definitionId).ToArray());
    }

    private sealed class TemplateReader(IEnumerable<ExecutableActivityTemplate> values) : IExecutableActivityTemplateReader
    {
        private readonly IReadOnlyDictionary<string, ExecutableActivityTemplate> _values = values.ToDictionary(x => x.TemplateId);
        public ValueTask<ExecutableActivityTemplate?> FindAsync(string templateId, CancellationToken cancellationToken = default) => ValueTask.FromResult(_values.GetValueOrDefault(templateId));
        public ValueTask<ExecutableActivityTemplate?> FindByHashAsync(string templateHash, CancellationToken cancellationToken = default) => ValueTask.FromResult(_values.Values.SingleOrDefault(x => x.TemplateHash == templateHash));
        public ValueTask<RuntimeStorePage<ExecutableActivityTemplate>> ListPageAsync(RuntimeStorePageRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(request, _values.Values, template => template.TemplateId, "activity-template"));
    }

    private sealed class SourceReader(IEnumerable<WorkflowExecutableSourceReference> values) : IWorkflowExecutableSourceReferenceReader
    {
        private readonly IReadOnlyDictionary<string, WorkflowExecutableSourceReference> _values = values.ToDictionary(x => x.SourceReferenceId);
        public ValueTask<WorkflowExecutableSourceReference?> FindAsync(string sourceReferenceId, CancellationToken cancellationToken = default) => ValueTask.FromResult(_values.GetValueOrDefault(sourceReferenceId));
        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListByArtifactPageAsync(WorkflowExecutableSourceReferenceArtifactPageQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(query, _values.Values.Where(reference => reference.ArtifactId == query.ArtifactId), reference => reference.SourceReferenceId, $"source-reference:artifact:{query.ArtifactId}"));
        public ValueTask<RuntimeStorePage<WorkflowExecutableSourceReference>> ListPageAsync(WorkflowExecutableSourceReferencePageQuery query, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.Page(query, _values.Values
                .Where(reference => query.Scope is null || reference.Scope == query.Scope)
                .Where(reference => !query.LiveOnly || reference.IsLive(query.Now!.Value)), reference => reference.SourceReferenceId, TestRuntimeStorePages.SourceReferenceQueryBinding(query)));
        public ValueTask<IReadOnlyCollection<string>> ListUnreferencedArtifactIdsAsync(WorkflowExecutableArtifactCandidateBatch candidates, DateTimeOffset now, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(TestRuntimeStorePages.UnreferencedArtifactIds(candidates, _values.Values, now));
    }
}
