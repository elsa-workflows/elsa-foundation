using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Services;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Graph.Design.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Expressions.Core.Contracts;
using DesignActivityContract = Elsa.Activities.Design.Core.Models.ActivityContract;
using Elsa.Primitives.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Activities.Graph.Design.Services;

/// <summary>
/// Design-owned compiler for provider manifest schemas 1 and 2. It never loads mutable definitions and
/// receives every exact dependency identity from the publishing coordinator.
/// </summary>
public sealed class GraphActivityProvider(
    IActivityStructureService activityStructureService,
    ActivityContractAuthoringValidator contractCapabilities,
    IServiceScopeFactory? scopeFactory,
    IUnorderedVariableWriteAnalyzer? writeOrderAnalyzer,
    IEnumerable<IPortableExpressionSourceValidator>? expressionValidators) : IActivityProvider, IActivityTemplateProviderCompiler, IActivityTemplateDependencyDiscoverer, IActivityDataSelectionDocumentProjector, IActivityProviderDiagnosticCatalog
{
    /// <summary>
    /// Preserves the earlier constructor shape. Without a write-order analyzer the provider reports no unordered-write
    /// warning; the graph design feature composes the provider with the one the workflow design validations supply.
    /// </summary>
    public GraphActivityProvider(
        IActivityStructureService activityStructureService,
        ActivityContractAuthoringValidator contractCapabilities,
        IServiceScopeFactory? scopeFactory = null)
        : this(activityStructureService, contractCapabilities, scopeFactory, null, null) { }

    public GraphActivityProvider(
        IActivityStructureService activityStructureService,
        ActivityContractAuthoringValidator contractCapabilities)
        : this(activityStructureService, contractCapabilities, null, null, null) { }

    public GraphActivityProvider(
        IActivityStructureService activityStructureService,
        ActivityContractAuthoringValidator contractCapabilities,
        IServiceScopeFactory? scopeFactory,
        IUnorderedVariableWriteAnalyzer? writeOrderAnalyzer)
        : this(activityStructureService, contractCapabilities, scopeFactory, writeOrderAnalyzer, null) { }

    public GraphActivityProvider(
        IActivityStructureService activityStructureService,
        ActivityContractAuthoringValidator contractCapabilities,
        IServiceScopeFactory? scopeFactory = null,
        IEnumerable<IPortableExpressionSourceValidator>? expressionValidators = null)
        : this(activityStructureService, contractCapabilities, scopeFactory, null, expressionValidators) { }

    /// <summary>The catalog type key of the activity that ends the nearest graph boundary from any depth (spec 237).</summary>
    public const string CompleteActivityTypeKey = "Elsa.Complete";

    private const string CompleteOutcomeInputKey = "outcome";
    private const string CompleteOutcomesInputKey = "outcomes";
    private const string CompleteComputedOutcomeInputKey = "computedOutcome";
    private const string ArgumentMalformedCode = "activity.graph.argument-malformed";
    private const string UnorderedWriteCode = "activity.graph.unordered-variable-write";
    private const string DuplicateCaptureTargetCode = "activity.graph.duplicate-capture-target";
    private const string StepVariableReferenceCode = "activity.graph.variable-reference";
    private const string StepScriptWriteCode = "activity.graph.script-write";
    private const string StepWriteOverlapsCaptureCode = "activity.graph.step-write-overlaps-capture";
    private const string StepScriptComputedWriteCode = "activity.graph.script-computed-write";
    private static readonly JsonSerializerOptions NodeSerializerOptions = new(Elsa.Serialization.Core.JsonBaseline.Options)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>
    /// The catalog definition id of <see cref="CompleteActivityTypeKey"/>: CLR catalog rows derive it from the type key, so
    /// a version is recognised by its own definition id without loading the definition.
    /// </summary>
    public static readonly string CompleteDefinitionId = ActivityCatalogStableIds.DefinitionId(CompleteActivityTypeKey)!;

    public const string Key = "elsa.activity-graph";
    public const string Fingerprint = "elsa.activity-graph/compiler/5.7.0";
    public const string RuntimeConsumerKey = "elsa.graph-activity";
    public const string RuntimeDescriptorSchemaVersion = "1";

    private static readonly IReadOnlySet<string> Schemas = new HashSet<string>(StringComparer.Ordinal)
    {
        ActivityGraphManifest.SchemaVersion,
        ActivityGraphManifest.MultipleOutcomesSchemaVersion
    };

    IReadOnlyList<ActivityProviderDiagnosticDescriptor> IActivityProviderDiagnosticCatalog.DiagnosticDescriptors { get; } =
    [
        StepGuidance("activity.graph.set-local-target-invalid", "Set must target a declared variable of this activity or of an enclosing native body container.",
            "Choose one of this reusable activity's own variables, or a variable of a container that encloses the Set inside the body."),
        StepGuidance("activity.graph.identity-intrinsic-invalid", "Correlate and Set Name need exactly one value.",
            "Enter the value of the step. It can't be a secret."),
        StepGuidance("activity.graph.set-local-invalid", "Set Variable needs exactly one value.",
            "Enter the value of the step. It can't be a secret."),
        StepGuidance("activity.graph.local-value-invalid", "A body-local value could not be compiled to its declared contract.",
            "Review the local declaration's type, storage and literal default, and its assignment value."),
        new("activity.graph.set-output-mapping-conflict", "An output has both a mapped value and a Set Output assignment.",
            "Remove the connection in Outputs or remove the Set Output assignment in the designer.", "/outputMappings"),
        StepGuidance("activity.graph.set-output-unknown", "Set Output targets an output this activity does not declare.",
            "Select a declared activity output in the Set Output inspector."),
        StepGuidance("activity.graph.set-output-invalid", "Set Output requires an output name and a value that can be stored.",
            "Select a declared output and provide its value in the Set Output inspector."),
        StepGuidance("activity.graph.set-output-binding-invalid", "The Set Output value could not be bound to its declared output.",
            "Review the value expression and the selected output's type."),
        new("activity.graph.variable.initial-value-invalid", "The variable initial value is not a valid expression.",
            "Enter a valid initial value in Variables. For an unused initial value, omit initialValue from the draft JSON.", "/variables", "Edit variable initial value")
            { JsonPointerPattern = "/variables/{index}/initialValue" },
        new("activity.graph.output.source-invalid", "The output value source is missing or is not a valid expression.",
            "Choose an expression type and value for this output in Outputs.", "/outputMappings", "Edit output value source")
            { JsonPointerPattern = "/outputMappings/{index}/source" },
        new("activity.graph.boundary-input-malformed", "A value reads an input of this activity, but no input is chosen.",
            "Choose an input, or another kind of value.", ActionLabel: "Edit value")
            { JsonPointerPattern = "/{path}" },
        new("activity.graph.boundary-input-unknown", "A value reads an input that this activity no longer has.",
            "Choose another input, or add the input again.", ActionLabel: "Edit value")
            { JsonPointerPattern = "/{path}" },
        new("activity.graph.output-mapping-required", "A required output has no value.",
            "Choose the value of the output in Outputs, or add a Set Output step in the designer.", "/outputMappings"),
        new("activity.graph.output-mapping-unknown", "A value belongs to an output that this activity no longer has.",
            "Add the output again, or remove the value from the draft JSON.", "/outputMappings"),
        new("activity.graph.outcome-mapping-required", "Nothing leads to one of the outcomes.",
            "Connect a completion path to the outcome, add a Complete step for it, or remove the outcome.", "/outcomeMappings"),
        new("activity.graph.outcome-mapping-boundary-unknown", "A completion path leads to an outcome that this activity no longer has.",
            "Connect the path to another outcome, or remove the connection.", "/outcomeMappings"),
        new("activity.graph.outcome-mapping-source-unknown", "A completion path starts at an outcome that the design no longer has.",
            "Remove the connection, or connect another path.", "/outcomeMappings"),
        new("activity.graph.outcome-required", "The activity has no outcome.",
            "Add an outcome in Outcomes.", "/outcomeMappings"),
        new("activity.graph.outcome-done-required", "The activity needs exactly one outcome, with the ID done.",
            "Keep the outcome Done and remove the others.", "/outcomeMappings"),
        StepGuidance("activity.graph.activity-version-required", "The activity has no steps yet.",
            "Choose a layout in the designer, then add the steps."),
        StepGuidance(ArgumentMalformedCode, "A step has an input or output in a format that can't be read.",
            "Correct the inputs and outputs of the step in the code."),
        StepGuidance("activity.graph.required-input-missing", "A step has a required input without a value.",
            "Enter a value for each input of the step that is marked as required."),
        StepGuidance("activity.graph.intrinsic-unsupported", "This step can't be used inside a reusable activity.",
            "Remove the step. Set Variable, Set Output, Correlate and Set Name can be used."),
        StepGuidance("activity.graph.trigger-entry-forbidden", "A trigger can't start a reusable activity.",
            "Remove the trigger, and put it in the workflow that uses this activity."),
        StepGuidance("activity.graph.complete.outcome-conflict", "Complete names its outcome in more than one way.",
            "Use one of Outcome, Outcomes and Computed outcome, and leave the others empty."),
        StepGuidance("activity.graph.complete.computed-outcome-expression-required", "The computed outcome of Complete is not an expression.",
            "Enter an expression, or name the outcome in Outcome."),
        StepGuidance("activity.graph.complete.outcome-literal-required", "Complete has no outcome that can be checked.",
            "Enter the outcome as plain text, or use Computed outcome for an expression."),
        StepGuidance("activity.graph.complete.outcome-unknown", "Complete names an outcome that this activity does not have.",
            "Choose an outcome of this activity, or add it in Outcomes."),
        new("activity.graph.manifest.expression-required", "An expression is missing or has an unsupported format.",
            "Choose an expression type and value for the affected variable or output."),
        new("activity.graph.manifest.value-required", "The expression value is missing.",
            "Choose a value for the expression in the activity settings."),
        new("activity.graph.manifest.string-required", "A required graph setting is missing or has an unsupported format.",
            "Review the variable and output settings and supply the required value."),
        StepGuidance(StepVariableReferenceCode, "A variable-reference input is not bound to a declared variable of a fitting type.",
            "Bind the input to a variable this activity declares, or one of an enclosing container, whose type fits the input."),
        StepGuidance(StepScriptWriteCode, "A script writes a variable it cannot write.",
            "Declare the variable on this activity or an enclosing container, or write another variable. A loop's item and index are read-only."),
        StepGuidance(StepWriteOverlapsCaptureCode, "A step writes a variable that its own output capture also writes; the capture wins.",
            "Write the variable in one place: in the step, or through the output capture."),
        StepGuidance(StepScriptComputedWriteCode, "A script writes variables by a computed name, so it may write any variable of this activity.",
            "Write variables by a literal name (variables.total = …) to keep the write set exact; a name that is not declared faults the step."),
        StepGuidance(GraphBodyReferenceValidator.InputUnknown, "A step in the body reads an input this activity does not declare.",
            "Declare the input on this activity, or bind the step to one of its declared inputs."),
        StepGuidance(GraphBodyReferenceValidator.VariableUnknown, "A step in the body reads a variable this activity does not declare.",
            "Declare the variable on this activity, or bind the step to one of its declared variables."),
        StepGuidance(GraphBodyReferenceValidator.VariableScopeInvisible, "A step in the body reads a variable of a container that is not around it.",
            "Bind the step to a variable of this activity or of a container that encloses the step."),
        StepGuidance(GraphBodyReferenceValidator.ProducerUnknown, "A step in the body reads a result that no step of this body produces.",
            "Bind the step to a result of a step inside this activity's body."),
        StepGuidance(GraphBodyReferenceValidator.CaptureTargetUnknown, "A step in the body captures an output into something other than a variable of this activity.",
            "Capture the output into one of this activity's declared variables."),
        StepGuidance(GraphBodyReferenceValidator.CaptureTypeIncompatible, "A step in the body captures an output into a variable of another type without a conversion.",
            "Change the variable's type to the output's type or to Object, or capture the output into a variable whose type fits.")
    ];

    /// <summary>Guidance about one step of the body. Its location leads to that step.</summary>
    private static ActivityProviderDiagnosticDescriptor StepGuidance(string code, string message, string remediation) =>
        new(code, message, remediation, "/rootActivity") { JsonPointerPattern = "/rootActivity/{path}" };

    public string ProviderKey => Key;
    public string CompilerFingerprint => Fingerprint;
    public IReadOnlySet<string> SupportedManifestSchemas => Schemas;
    public ActivityProviderAuthoringCapabilities AuthoringCapabilities { get; } = new(
        "Activity Graph",
        [
            new(ActivityGraphManifest.SchemaVersion, true, new HashSet<string>(StringComparer.Ordinal) { ActivityGraphManifest.SchemaVersion }),
            new(
                ActivityGraphManifest.MultipleOutcomesSchemaVersion,
                true,
                new HashSet<string>(StringComparer.Ordinal)
                {
                    ActivityGraphManifest.SchemaVersion,
                    ActivityGraphManifest.MultipleOutcomesSchemaVersion
                })
        ],
        new([]));

    public ValueTask<ActivityDataSelectionDocument?> TryProjectAsync(
        ActivityProviderManifest manifest,
        DesignActivityContract contract,
        string resourceId,
        string contractRevision,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(manifest);
        if (!StringComparer.Ordinal.Equals(manifest.ProviderKey, Key))
            return ValueTask.FromResult<ActivityDataSelectionDocument?>(null);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(contractRevision);

        var subject = new ActivityDiagnosticSubject("ActivityDefinition", resourceId);
        var diagnostics = ReadManifest(manifest, subject, out var graph).ToList();
        if (!StringComparer.Ordinal.Equals(contract.ContractSchemaVersion, "1"))
            throw new ActivityDataSelectionRejectedException([new("$activity", "ActivityDataSelection/ContractSchema", "The activity contract schema is unsupported.")]);
        if (graph is not null)
            ValidateGraphNodes(graph, subject, diagnostics);
        if (graph is null || diagnostics.Any(x => x.Severity == ActivityDiagnosticSeverity.Error))
        {
            // Auxiliary manifest errors can still leave a structurally readable root. Retain only that
            // request-owned projection so the authoring coordinator can check catalog visibility before
            // returning sanitized validation diagnostics. Never substitute an empty root on parse failure.
            ActivityDataSelectionDocument? rejectedDocument = null;
            if (Schemas.Contains(manifest.SchemaVersion) && manifest.Payload.ValueKind == JsonValueKind.Object &&
                manifest.Payload.TryGetProperty("rootActivity", out var rootElement) && TryReadRootNode(rootElement, out var rejectedRoot))
                rejectedDocument = new("ActivityDefinition", resourceId, contractRevision, rejectedRoot, [], [], []);
            throw new ActivityDataSelectionRejectedException(diagnostics.Select(x => new ValidationError(
                x.Location?.JsonPointer ?? "$activity", "ActivityDataSelection/" + x.Code, x.Message))) { Document = rejectedDocument };
        }

        // The provider's parser and structure-owned node projection are the same ones used for compilation.
        // This request-only view creates neither a workflow draft nor a second graph/document owner.
        TryReadRootNode(graph.RootActivity, out var root);
        return ValueTask.FromResult<ActivityDataSelectionDocument?>(new(
            "ActivityDefinition", resourceId, contractRevision, root,
            contract.Inputs.Select(x => new InputDefinition(x.ReferenceKey, x.Name, x.Type, x.StorageDriverKey,
                x.DisplayName ?? x.Name, x.Category, IsNullable: true, Description: x.Description, Order: x.Order,
                UiHint: x.UiHint, UISpecifications: x.UiSpecifications, IsRequired: x.IsRequired,
                DefaultValue: x.Default?.Value, DefaultSyntax: x.Default?.Syntax)).ToImmutableArray(),
            graph.Variables.Select(x => new VariableDefinition(x.ReferenceKey, x.Name, x.Type, x.StorageDriverKey,
                x.InitialValue is null ? null : ArgumentValue.FromClr(x.InitialValue.Value, x.InitialValue.Syntax))).ToImmutableArray(),
            contract.Outputs.Select(x => new OutputDefinition(x.ReferenceKey, x.Name, x.Type, x.StorageDriverKey,
                x.DisplayName ?? x.Name, x.Category, IsNullable: true, Description: x.Description, Order: x.Order,
                UiHint: x.UiHint, UISpecifications: x.UiSpecifications, IsRequired: x.IsRequired,
                SourceRepresentation: x.SourceRepresentation)).ToImmutableArray()));
    }

    public ValueTask<ActivityContractProposal> ProposeContractAsync(
        ActivityProviderContractProposalRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = ReadManifest(request.Manifest, ProposalSubject(), out _);
        if (!StringComparer.Ordinal.Equals(request.Manifest.SchemaVersion, ActivityGraphManifest.SchemaVersion))
            return ValueTask.FromResult(new ActivityContractProposal([], diagnostics));

        // Schema 1 intentionally does not duplicate public input/output types. A proposal can seed
        // the natural outcome, while the authoritative draft contract remains user/provider owned.
        var done = new ActivityOutcomeContract("done", "Done", true);
        var existingDone = request.Contract.Outcomes.FirstOrDefault(x => StringComparer.Ordinal.Equals(x.ReferenceKey, done.ReferenceKey));
        var changes = existingDone == done
            ? Array.Empty<ActivityContractProposalChange>()
            : [new(
                "outcome:done",
                existingDone is null ? ActivityContractProposalOperation.Add : ActivityContractProposalOperation.Replace,
                ActivityContractMemberKind.Outcome,
                "done",
                Outcome: done)];
        return ValueTask.FromResult(new ActivityContractProposal(
            changes,
            diagnostics));
    }

    public async ValueTask<IReadOnlyList<ActivityDiagnostic>> ValidateAsync(
        ActivityProviderManifest manifest,
        DesignActivityContract contract,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var subject = ProposalSubject();
        var diagnostics = ReadManifest(manifest, subject, out var graph).ToList();
        if (graph is not null)
        {
            // A draft has no resolved dependencies yet, so its steps are looked up in the catalog.
            var nodes = EnumerateNodes(graph.RootActivity);
            var steps = await FindStepsInCatalogAsync(nodes, cancellationToken);
            var completeNodes = steps.Where(step => step.Version.DefinitionId == CompleteDefinitionId).Select(step => step.Node).ToArray();
            ValidateRequiredInputs(steps, subject, diagnostics);
            ValidateGraph(graph, contract, subject, diagnostics, completeNodes);
            // A draft has no resolved dependencies yet, so producer results and capture types are checked at compile.
            ValidateBodyReferences(graph, contract, nodes, dependencyContracts: null, subject, diagnostics);
            await ValidateWriteOrderAsync(graph, nodes, subject, diagnostics, cancellationToken);
        }

        return ActivityDiagnosticOrderer.Order(diagnostics);
    }

    public async ValueTask<ActivityTemplateCompilation> CompileAsync(
        ActivityTemplateCompilationRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var subject = new ActivityDiagnosticSubject(
            request.SubjectKind,
            request.DraftId,
            request.DefinitionId,
            Revision: request.Revision);
        var diagnostics = ReadManifest(request.Provider, subject, out var graph).ToList();
        IReadOnlyList<GraphNode> nodes = [];
        IReadOnlyList<GraphNode> completeNodes = [];

        if (graph is not null)
        {
            nodes = EnumerateNodes(graph.RootActivity);
            completeNodes = FindCompleteNodes(nodes, request.ResolvedDirectDependencies);
            ValidateGraph(graph, request.Contract, subject, diagnostics, completeNodes);
            ValidateDependencies(nodes.Where(x => !x.IsLocalIntrinsic).ToArray(), request.ResolvedDirectDependencies, subject, diagnostics);
            ValidateDeclaredStructures(nodes, request.ResolvedDirectDependencies, subject, diagnostics);
            ValidateOutcomeMappings(graph, nodes, request.ResolvedDirectDependencies, subject, diagnostics);
            ValidateBodyReferences(
                graph,
                request.Contract,
                nodes,
                request.ResolvedDirectDependencies
                    .GroupBy(x => x.OccurrenceId, StringComparer.Ordinal)
                    .ToDictionary(x => x.Key, x => x.First().Contract, StringComparer.Ordinal),
                subject,
                diagnostics);
            await ValidateWriteOrderAsync(graph, nodes, subject, diagnostics, cancellationToken);
        }

        var orderedDiagnostics = ActivityDiagnosticOrderer.Order(diagnostics);
        if (graph is null || orderedDiagnostics.Any(x => x.Severity == ActivityDiagnosticSeverity.Error))
            return EmptyCompilation(request.ProviderFingerprint, orderedDiagnostics);

        var directDependencies = request.ResolvedDirectDependencies
            .OrderBy(x => x.OccurrenceId, StringComparer.Ordinal)
            .ThenBy(x => x.VersionId, StringComparer.Ordinal)
            .ToArray();
        var descriptorPayload = BuildBoundaryPayload(graph, request.Contract, nodes, directDependencies, completeNodes);
        var runtimeContract = BuildRuntimeContract(request, descriptorPayload);
        var localNodes = new List<ExecutableNode>();
        var structures = new Dictionary<string, ExecutableActivityStructure?>(StringComparer.Ordinal);
        var needsCompiler = nodes.Any(node => node.IsLocalIntrinsic || activityStructureService.ProjectScopedVariables(node.Activity).Count != 0);
        using var compilerScope = needsCompiler
            ? (scopeFactory ?? throw new InvalidOperationException("Compiling graph-local values requires the publishing input binding compiler.")).CreateScope()
            : null;
        var compiler = compilerScope?.ServiceProvider.GetRequiredService<IActivityTemplateInputBindingCompiler>();
        foreach (var node in nodes)
        {
            try
            {
                if (node.IsSetOutput)
                    localNodes.Add(CompileSetOutput(node, request.Contract.Outputs.Single(output => output.Name == ReadLiteralInput(node, WorkflowIntrinsicInputKeys.Name)), compiler!));
                else if (node.IsSetVariable)
                    localNodes.Add(CompileLocalSet(node, LocalVariableTarget(node, graph, nodes)!, graph, nodes, request.Contract, compiler!));
                else if (node.IsIdentityIntrinsic)
                    localNodes.Add(CompileIdentity(node, compiler!));
                else
                    structures.Add(node.NodeId, CompileBodyStructure(node, compiler));
            }
            catch (ArgumentException exception)
            {
                diagnostics.Add(Diagnostic(node.IsSetOutput ? "activity.graph.set-output-binding-invalid" : "activity.graph.local-value-invalid",
                    exception.Message, subject, node.JsonPointer, node.NodeId));
            }
        }
        if (diagnostics.Any(diagnostic => diagnostic.Severity == ActivityDiagnosticSeverity.Error))
            return EmptyCompilation(request.ProviderFingerprint, ActivityDiagnosticOrderer.Order(diagnostics));
        var occupied = nodes.Select(node => node.NodeId).Concat(localNodes.Select(node => node.ExecutableNodeId)).ToHashSet(StringComparer.Ordinal);
        var boundaryId = "graph-boundary";
        for (var suffix = 1; occupied.Contains(boundaryId); suffix++) boundaryId = $"graph-boundary:{suffix}";
        var executableRoot = new ExecutableNode(
            boundaryId,
            boundaryId,
            RuntimeConsumerKey,
            RuntimeDescriptorSchemaVersion,
            new RuntimeActivityDescriptor(RuntimeConsumerKey, RuntimeDescriptorSchemaVersion, descriptorPayload),
            new Dictionary<string, RuntimeInputBinding>(StringComparer.Ordinal),
            new Dictionary<string, RuntimeOutputCapture>(StringComparer.Ordinal),
            new Dictionary<string, string>(StringComparer.Ordinal),
            childSlots: localNodes.Count == 0 ? [] : [new ExecutableChildSlot("graph-local-nodes", localNodes)],
            activityContract: runtimeContract);
        var descriptorBytes = Encoding.UTF8.GetByteCount(descriptorPayload.GetRawText());
        var maximumDepth = nodes.Count == 0 ? 0 : nodes.Max(x => x.Depth);
        var measurements = new ActivityResourceMeasurements(
            nodes.Count,
            nodes.Count,
            directDependencies.LongLength,
            maximumDepth,
            descriptorBytes,
            0,
            request.Contract.Inputs.Count + request.Contract.Outputs.Count + graph.Variables.Count +
            nodes.Sum(node => activityStructureService.ProjectScopedVariables(node.Activity).Count));
        var occurrences = nodes.Where(x => !x.IsLocalIntrinsic)
            .OrderBy(x => x.NodeId, StringComparer.Ordinal)
            .Select(node =>
            {
                var structure = structures[node.NodeId];
                return new ActivityTemplateOccurrenceCompilation(
                    node.NodeId,
                    EffectiveInputArray(node),
                    structure is null ? null : new ActivityNodeStructure(structure.Kind, structure.SchemaVersion, structure.Payload),
                    // A body node's captures into graph variables; absent when it captures nothing.
                    ReadCarriedArray(node.Element, "outputs") is { } outputs && outputs.GetArrayLength() > 0 ? outputs : null)
                {
                    StructureInputs = OptionalInputProjection(node.Activity),
                    ScopeDeclarations = structure?.ScopeDeclarations
                };
            })
            .ToArray();

        return new ActivityTemplateCompilation(
            executableRoot,
            directDependencies,
            executableRoot.DescendantsAndSelf().Select(x => new RuntimeRequirement(x.Descriptor.ConsumerKey, x.Descriptor.SchemaVersion)).Distinct().ToArray(),
            request.Contract.Inputs.Select(x => x.StorageDriverKey)
                .Concat(request.Contract.Outputs.Select(x => x.StorageDriverKey))
                .Concat(graph.Variables.Select(x => x.StorageDriverKey))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(x => new RuntimeStorageDriverRequirement(x))
                .ToArray(),
            measurements,
            request.ProviderFingerprint,
            [],
            orderedDiagnostics,
            occurrences);
    }

    public ValueTask<ActivityTemplateDependencyDiscovery> DiscoverDependenciesAsync(
        ActivityTemplateDependencyDiscoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var subject = new ActivityDiagnosticSubject(request.SubjectKind, request.DraftId, request.DefinitionId, Revision: request.Revision);
        var diagnostics = ReadManifest(request.Provider, subject, out var graph).ToList();
        if (graph is null)
            return ValueTask.FromResult(new ActivityTemplateDependencyDiscovery([], ActivityDiagnosticOrderer.Order(diagnostics)));
        var dependencies = EnumerateNodes(graph.RootActivity).Where(x => !x.IsLocalIntrinsic)
            .OrderBy(x => x.NodeId, StringComparer.Ordinal)
            .Select(x => new ActivityTemplateDependencyDeclaration(
                x.ActivityVersionId,
                x.NodeId,
                [new("AuthoredNode", x.NodeId)],
                x.ParentOccurrenceId,
                x.ChildSlotName,
                x.ChildIndex,
                x.MemberUsage))
            .ToArray();
        return ValueTask.FromResult(new ActivityTemplateDependencyDiscovery(dependencies, ActivityDiagnosticOrderer.Order(diagnostics)));
    }

    private ActivityStructureInputProjection? OptionalInputProjection(ActivityNode node)
    {
        var projection = activityStructureService.ProjectInputs(node);
        return projection.Inputs.Count == 0 && projection.ConsumedInputKeys.Count == 0 ? null : projection;
    }

    private JsonElement EffectiveInputArray(GraphNode node) => OptionalInputProjection(node.Activity) is { } projection
        ? JsonSerializer.SerializeToElement(projection.ApplyToInputs(node.Activity.Inputs), NodeSerializerOptions)
        : ReadCarriedArray(node.Element, "inputs");

    private JsonElement EffectiveReferenceElement(GraphNode node)
    {
        if (OptionalInputProjection(node.Activity) is null) return node.Element;
        var element = node.Element.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone(), StringComparer.Ordinal);
        element["inputs"] = EffectiveInputArray(node);
        return JsonSerializer.SerializeToElement(element, NodeSerializerOptions);
    }

    private IReadOnlyList<ActivityContractMemberUsage> PublicMemberUsage(JsonElement element)
    {
        ActivityNode? node;
        try
        {
            node = element.Deserialize<ActivityNode>(new JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options));
        }
        catch (JsonException)
        {
            return [];
        }

        if (node is null)
            return [];
        // Exact reads leave a missing or wrongly cased argument list null; MalformedArguments refuses both.
        // Structure projections and the usage below read it as empty so the walk can finish.
        node = node with { Inputs = node.Inputs ?? [], Outputs = node.Outputs ?? [] };

        var projection = activityStructureService.ProjectInputs(node);
        var consumedUnused = projection.ConsumedInputKeys.Except(projection.Inputs.Where(input => input.Definition is null).Select(input => input.ReferenceKey), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        return node.Inputs.Where(input => !consumedUnused.Contains(input.ReferenceKey))
            .Select(x => new ActivityContractMemberUsage("Input", x.ReferenceKey, "Bound"))
            .Concat(node.Outputs.Select(x => new ActivityContractMemberUsage("Output", x.ReferenceKey, "Bound")))
            .Where(x => !string.IsNullOrWhiteSpace(x.ReferenceKey))
            .Distinct()
            .OrderBy(x => x.MemberKind, StringComparer.Ordinal)
            .ThenBy(x => x.ReferenceKey, StringComparer.Ordinal)
            .ToArray();
    }

    public ValueTask<ActivityManifestMigration> MigrateAsync(
        ActivityManifestMigrationRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var subject = ProposalSubject();
        var isSameSchema = string.Equals(request.Source.SchemaVersion, request.TargetSchemaVersion, StringComparison.Ordinal);
        var isSchemaOneToTwo = string.Equals(request.Source.SchemaVersion, ActivityGraphManifest.SchemaVersion, StringComparison.Ordinal) &&
                               string.Equals(request.TargetSchemaVersion, ActivityGraphManifest.MultipleOutcomesSchemaVersion, StringComparison.Ordinal);
        if (!string.Equals(request.Source.ProviderKey, Key, StringComparison.Ordinal) ||
            !Schemas.Contains(request.TargetSchemaVersion) ||
            (!isSameSchema && !isSchemaOneToTwo))
        {
            return ValueTask.FromResult(new ActivityManifestMigration(null, [Diagnostic(
                "activity.provider.migration-unsupported",
                "The graph provider has no deterministic migration for the requested target schema.",
                subject,
                metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["sourceSchemaVersion"] = request.Source.SchemaVersion,
                    ["targetSchemaVersion"] = request.TargetSchemaVersion
                })]));
        }

        var diagnostics = ReadManifest(request.Source, subject, out var graph);
        if (graph is null)
            return ValueTask.FromResult(new ActivityManifestMigration(null, diagnostics));

        var migratedGraph = isSchemaOneToTwo
            ? graph with
            {
                ManifestSchemaVersion = ActivityGraphManifest.MultipleOutcomesSchemaVersion,
                OutcomeMappings = []
            }
            : graph;
        var migrated = new ActivityProviderManifest(Key, request.TargetSchemaVersion, migratedGraph.ToJsonElement());
        return ValueTask.FromResult(new ActivityManifestMigration(migrated, diagnostics));
    }

    private static IReadOnlyList<ActivityDiagnostic> ReadManifest(
        ActivityProviderManifest manifest,
        ActivityDiagnosticSubject subject,
        out ActivityGraphManifest? graph)
    {
        var diagnostics = new List<ActivityDiagnostic>();
        graph = null;

        if (!string.Equals(manifest.ProviderKey, Key, StringComparison.Ordinal))
        {
            diagnostics.Add(Diagnostic(
                "activity.graph.provider-key-invalid",
                $"Manifest provider key must be '{Key}'.",
                subject,
                metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["actualProviderKey"] = manifest.ProviderKey,
                    ["expectedProviderKey"] = Key
                }));
        }

        if (!Schemas.Contains(manifest.SchemaVersion))
        {
            diagnostics.Add(Diagnostic(
                "activity.graph.schema-unsupported",
                $"Graph manifest schema '{manifest.SchemaVersion}' is not supported.",
                subject,
                metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["schemaVersion"] = manifest.SchemaVersion
                }));
        }

        if (diagnostics.Count != 0)
            return ActivityDiagnosticOrderer.Order(diagnostics);

        if (ActivityGraphManifest.TryParse(manifest.SchemaVersion, manifest.Payload, out graph, out var errors))
            return [];

        diagnostics.AddRange(errors.Select(error => Diagnostic(
            error.Code,
            error.Message,
            subject,
            error.JsonPointer)));
        return ActivityDiagnosticOrderer.Order(diagnostics);
    }

    private (IReadOnlyList<NodeCandidate> Candidates, IReadOnlyList<GraphNode> Nodes) ValidateGraphNodes(
        ActivityGraphManifest graph,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        var candidates = EnumerateNodeCandidates(graph.RootActivity);
        foreach (var candidate in candidates)
        {
            if (!TryReadRequiredString(candidate.Element, "nodeId", out _))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.node-id-required",
                    "An authored graph node must declare a non-empty 'nodeId'.",
                    subject,
                    $"{candidate.JsonPointer}/nodeId"));
            }

            if (!TryReadRequiredString(candidate.Element, "activityVersionId", out _))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.activity-version-required",
                    "An authored graph node must declare an exact non-empty 'activityVersionId'.",
                    subject,
                    $"{candidate.JsonPointer}/activityVersionId"));
            }

            foreach (var propertyName in new[] { "inputs", "outputs" })
            {
                foreach (var pointer in MalformedArguments(candidate.Element, propertyName))
                {
                    diagnostics.Add(Diagnostic(
                        ArgumentMalformedCode,
                        $"A graph node's '{propertyName}' must be a list of arguments ([] when it has none), each with a non-empty 'referenceKey' and, when bound, an expression 'value' object.",
                        subject,
                        $"{candidate.JsonPointer}{pointer}"));
                }
            }

            // Spec 1244: boundary output assignment, writes to the graph's own variables and to native body-local frames,
            // and the running workflow's correlation ID and instance name are supported.
            if (TryGetPropertyIgnoreCase(candidate.Element, "intrinsic", out var intrinsic) &&
                intrinsic.Value.ValueKind != JsonValueKind.Null &&
                !(TryReadRootNode(candidate.Element, out var activity) && (activity.Intrinsic?.Kind == AuthoredWorkflowIntrinsicKind.SetOutput && activity.ActivityVersionId == "elsa.intrinsic.set-output@1" ||
                   activity.Intrinsic?.Kind == AuthoredWorkflowIntrinsicKind.Set && activity.ActivityVersionId == "elsa.intrinsic.set@1" ||
                   activity.Intrinsic?.Kind == AuthoredWorkflowIntrinsicKind.SetCorrelationId && activity.ActivityVersionId == "elsa.intrinsic.set-correlation-id@1" ||
                   activity.Intrinsic?.Kind == AuthoredWorkflowIntrinsicKind.SetInstanceName && activity.ActivityVersionId == "elsa.intrinsic.set-instance-name@1")))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.intrinsic-unsupported",
                    "Only Set Output, Set of a variable of this activity or of an enclosing body container, Correlate and Set Name are supported inside a graph activity.",
                    subject,
                    $"{candidate.JsonPointer}/{EscapePointer(intrinsic.Name)}"));
            }
        }

        // Anything else that keeps the body from being read is refused rather than leaving the body unchecked.
        if (!diagnostics.Any(x => x.Code == ArgumentMalformedCode) && !TryReadRootNode(graph.RootActivity, out _))
        {
            diagnostics.Add(Diagnostic(
                "activity.graph.root-activity-malformed",
                "The graph's root activity cannot be read as an activity node.",
                subject,
                "/rootActivity"));
        }

        var nodes = EnumerateNodes(graph.RootActivity);

        foreach (var duplicate in nodes.GroupBy(x => x.NodeId, StringComparer.Ordinal).Where(x => x.Count() > 1))
        {
            foreach (var node in duplicate)
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.node-id-duplicate",
                    $"Graph node id '{duplicate.Key}' is not unique.",
                    subject,
                    $"{node.JsonPointer}/nodeId",
                    duplicate.Key));
            }
        }

        foreach (var node in nodes.Where(node => node.IsSetVariable))
        {
            if (LocalVariableTarget(node, graph, nodes) is null)
                diagnostics.Add(Diagnostic("activity.graph.set-local-target-invalid",
                    $"Set '{node.NodeId}' must target one declared variable of this activity, or of a native body container that encloses it.",
                    subject, $"{node.JsonPointer}/intrinsic/variable", node.NodeId));
            if (node.Activity.Inputs.Count() != 1 || node.Activity.Inputs.SingleOrDefault()?.ReferenceKey != WorkflowIntrinsicInputKeys.Value ||
                node.Activity.Inputs.FirstOrDefault()?.Value is null || node.Activity.Outputs.Any() || node.Activity.Structure is not null ||
                node.Activity.ExecutionPlacement != default || node.Activity.Inputs.Any(input => string.Equals(input.Value?.ExpressionType, "Secret", StringComparison.OrdinalIgnoreCase)))
                diagnostics.Add(Diagnostic("activity.graph.set-local-invalid", "Set of a body-local variable requires exactly one storable value and no child structure or captures.",
                    subject, node.JsonPointer, node.NodeId));
        }

        foreach (var node in nodes.Where(node => node.IsIdentityIntrinsic))
        {
            if (node.Activity.Inputs.Count() != 1 || node.Activity.Inputs.SingleOrDefault()?.ReferenceKey != WorkflowIntrinsicInputKeys.Value ||
                node.Activity.Inputs.FirstOrDefault()?.Value is null || node.Activity.Outputs.Any() || node.Activity.Structure is not null ||
                node.Activity.ExecutionPlacement != default || node.Activity.Inputs.Any(input => string.Equals(input.Value?.ExpressionType, "Secret", StringComparison.OrdinalIgnoreCase)))
                diagnostics.Add(Diagnostic("activity.graph.identity-intrinsic-invalid",
                    $"{(node.Activity.Intrinsic!.Kind == AuthoredWorkflowIntrinsicKind.SetCorrelationId ? "Correlate" : "Set Name")} '{node.NodeId}' requires exactly one value and no child structure or captures.",
                    subject, node.JsonPointer, node.NodeId));
        }

        return (candidates, nodes);
    }

    private void ValidateGraph(
        ActivityGraphManifest graph,
        DesignActivityContract contract,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics,
        IReadOnlyList<GraphNode> completeNodes)
    {
        var (candidates, nodes) = ValidateGraphNodes(graph, subject, diagnostics);

        ValidateForbiddenCapabilities(candidates, subject, diagnostics);

        foreach (var duplicate in graph.Variables.GroupBy(x => x.ReferenceKey, StringComparer.Ordinal).Where(x => x.Count() > 1))
        {
            diagnostics.Add(Diagnostic(
                "activity.graph.variable-reference-duplicate",
                $"Graph variable reference key '{duplicate.Key}' is not unique.",
                subject,
                "/variables",
                duplicate.Key));
        }

        using var variableTypeScope = graph.Variables.Any(x => UsesArrayLiteral(x.Type) && x.InitialValue is not null)
            ? scopeFactory?.CreateScope()
            : null;
        var variableTypes = variableTypeScope?.ServiceProvider.GetService<IWellKnownTypeRegistry>();
        for (var index = 0; index < graph.Variables.Count; index++)
        {
            var variable = graph.Variables[index];
            foreach (var diagnostic in contractCapabilities.ValidateTypeReference(
                         variable.Type,
                         variable.StorageDriverKey,
                         subject,
                         $"/variables/{index}",
                         variable.ReferenceKey))
                diagnostics.Add(diagnostic);
            if (!TryStructureVariableInitialValue(variable, out var structured))
                diagnostics.Add(Diagnostic("activity.graph.variable.initial-value-invalid",
                    UsesArrayLiteral(variable.Type)
                        ? "A collection initial value must be a JSON array."
                        : "An Object-syntax initial value must be valid JSON.",
                    subject, $"/variables/{index}/initialValue", variable.ReferenceKey));
            else if (UsesArrayLiteral(variable.Type) &&
                     structured is { Value.ValueKind: JsonValueKind.Array } && variableTypes is not null &&
                     !CanReadCollectionInitialValue(structured.Value, variable.Type, variableTypes))
                diagnostics.Add(Diagnostic("activity.graph.variable.initial-value-invalid",
                    "Every initial value item must match the declared element type.",
                    subject, $"/variables/{index}/initialValue", variable.ReferenceKey));
        }

        ValidateBoundaryInputReads(graph, contract, subject, diagnostics);
        var outputKeys = contract.Outputs.Select(x => x.ReferenceKey).ToHashSet(StringComparer.Ordinal);
        foreach (var mappingGroup in graph.OutputMappings.GroupBy(x => x.OutputReferenceKey, StringComparer.Ordinal))
        {
            if (!outputKeys.Contains(mappingGroup.Key))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.output-mapping-unknown",
                    $"Output mapping '{mappingGroup.Key}' does not name a public output.",
                    subject,
                    "/outputMappings",
                    mappingGroup.Key));
            }

            if (mappingGroup.Count() > 1)
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.output-mapping-duplicate",
                    $"Public output '{mappingGroup.Key}' has more than one boundary mapping.",
                    subject,
                    "/outputMappings",
                    mappingGroup.Key));
            }
        }

        var assignedKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes.Where(x => x.IsSetOutput))
        {
            var name = ReadLiteralInput(node, WorkflowIntrinsicInputKeys.Name);
            var output = contract.Outputs.FirstOrDefault(x => x.Name == name);
            if (output is null)
                diagnostics.Add(Diagnostic("activity.graph.set-output-unknown", $"Set Output '{node.NodeId}' must name a declared output of this activity.", subject, node.JsonPointer, node.NodeId));
            else
                assignedKeys.Add(output.ReferenceKey);
            if (node.Activity.Inputs.Count() != 2 || node.Activity.Inputs.Count(x => x.ReferenceKey == WorkflowIntrinsicInputKeys.Value && x.Value is not null) != 1 ||
                node.Activity.Outputs.Any() || node.Activity.Structure is not null || node.Activity.ExecutionPlacement != default ||
                node.Activity.Inputs.Any(x => string.Equals(x.Value?.ExpressionType, "Secret", StringComparison.OrdinalIgnoreCase)))
                diagnostics.Add(Diagnostic("activity.graph.set-output-invalid", $"Set Output '{node.NodeId}' requires a literal output name and a value that can be stored.", subject, node.JsonPointer, node.NodeId));
        }

        foreach (var mapping in graph.OutputMappings.Where(x => assignedKeys.Contains(x.OutputReferenceKey)))
            diagnostics.Add(Diagnostic("activity.graph.set-output-mapping-conflict",
                $"Output '{mapping.OutputReferenceKey}' has both a mapped value and a Set Output assignment. Choose one source.",
                subject, "/outputMappings", mapping.OutputReferenceKey));

        foreach (var output in contract.Outputs.Where(x => x.IsRequired && !assignedKeys.Contains(x.ReferenceKey)))
        {
            if (graph.OutputMappings.Count(x => string.Equals(x.OutputReferenceKey, output.ReferenceKey, StringComparison.Ordinal)) != 1)
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.output-mapping-required",
                    $"Required public output '{output.ReferenceKey}' must have a boundary mapping or a Set Output assignment.",
                    subject,
                    "/outputMappings",
                    output.ReferenceKey));
            }
        }

        var emittedOutcomes = contract.Outcomes.Where(x => x.IsEmitted).ToArray();
        if (StringComparer.Ordinal.Equals(graph.ManifestSchemaVersion, ActivityGraphManifest.SchemaVersion) &&
            (emittedOutcomes.Length != 1 || !string.Equals(emittedOutcomes[0].ReferenceKey, "done", StringComparison.Ordinal)))
        {
            diagnostics.Add(Diagnostic(
                "activity.graph.outcome-done-required",
                "Graph schema 1 requires exactly one emitted public outcome with reference key 'done'.",
                subject,
                "/contract/outcomes",
                "done"));
        }

        if (StringComparer.Ordinal.Equals(graph.ManifestSchemaVersion, ActivityGraphManifest.MultipleOutcomesSchemaVersion))
        {
            var completeReferenceKeys = ValidateCompleteNodes(completeNodes, emittedOutcomes, subject, diagnostics);
            ValidateBoundaryOutcomeMappings(graph, emittedOutcomes, completeReferenceKeys, subject, diagnostics);
        }
        else
        {
            // Schema 1 stays frozen (spec 237 FR-017): an early exit needs schema 2.
            foreach (var node in completeNodes)
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.complete.schema-unsupported",
                    $"Complete node '{node.NodeId}' requires graph schema 2.",
                    subject,
                    node.JsonPointer,
                    node.NodeId));
            }
        }
    }

    // Every Complete node names one emitted boundary outcome by reference key, or several (spec 1208 FR-032), as
    // literals, or computes them (spec 1248): a computed outcome may name any emitted outcome, so it reaches them all and
    // the boundary checks the value at run time. Returns the reference keys the valid nodes reach.
    private static IReadOnlySet<string> ValidateCompleteNodes(
        IReadOnlyList<GraphNode> completeNodes,
        IReadOnlyCollection<ActivityOutcomeContract> emittedOutcomes,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        var emittedReferenceKeys = emittedOutcomes.Select(x => x.ReferenceKey).ToHashSet(StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in completeNodes)
        {
            if (HasComputedOutcome(node))
            {
                if (IsCompleteInputSet(node, CompleteOutcomeInputKey) || IsCompleteInputSet(node, CompleteOutcomesInputKey))
                {
                    diagnostics.Add(Diagnostic(
                        "activity.graph.complete.outcome-conflict",
                        $"Complete node '{node.NodeId}' sets '{CompleteComputedOutcomeInputKey}' and a literal outcome. Compute the outcome, or name it in '{CompleteOutcomeInputKey}' or '{CompleteOutcomesInputKey}', not both.",
                        subject,
                        $"{node.JsonPointer}/inputs",
                        node.NodeId));
                    continue;
                }

                if (!IsComputedOutcomeExpression(node))
                {
                    diagnostics.Add(Diagnostic(
                        "activity.graph.complete.computed-outcome-expression-required",
                        $"Complete node '{node.NodeId}' sets '{CompleteComputedOutcomeInputKey}' to a literal. Bind it to an expression, or name literal outcomes in '{CompleteOutcomeInputKey}' or '{CompleteOutcomesInputKey}', which publish checks.",
                        subject,
                        $"{node.JsonPointer}/inputs",
                        node.NodeId));
                    continue;
                }

                reached.UnionWith(emittedReferenceKeys);
                continue;
            }

            if (IsCompleteInputSet(node, CompleteOutcomeInputKey) && IsCompleteInputSet(node, CompleteOutcomesInputKey))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.complete.outcome-conflict",
                    $"Complete node '{node.NodeId}' sets both '{CompleteOutcomeInputKey}' and '{CompleteOutcomesInputKey}'. Set '{CompleteOutcomeInputKey}' for one boundary outcome, or '{CompleteOutcomesInputKey}' for several, not both.",
                    subject,
                    $"{node.JsonPointer}/inputs",
                    node.NodeId));
                continue;
            }

            var referenceKeys = ReadCompleteOutcomes(node);
            if (referenceKeys is null)
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.complete.outcome-literal-required",
                    $"Complete node '{node.NodeId}' must set '{CompleteOutcomeInputKey}' to one literal boundary outcome reference key, or '{CompleteOutcomesInputKey}' to a literal list of them.",
                    subject,
                    $"{node.JsonPointer}/inputs",
                    node.NodeId));
                continue;
            }

            foreach (var referenceKey in referenceKeys)
            {
                if (!emittedReferenceKeys.Contains(referenceKey))
                {
                    diagnostics.Add(Diagnostic(
                        "activity.graph.complete.outcome-unknown",
                        $"Complete node '{node.NodeId}' names boundary outcome '{referenceKey}', which is not an emitted public outcome.",
                        subject,
                        $"{node.JsonPointer}/inputs",
                        referenceKey));
                    continue;
                }

                reached.Add(referenceKey);
            }
        }

        return reached;
    }

    /// <summary>
    /// The literal reference keys a Complete node names: its <c>outcomes</c> list when set, else its one <c>outcome</c>;
    /// null when neither is a literal. An outcome given by an expression stays refused. An empty <c>outcomes</c> list is
    /// unset, as it is when the Complete activity runs, so <c>outcome</c> applies.
    /// </summary>
    private static IReadOnlyList<string>? ReadCompleteOutcomes(GraphNode node)
    {
        var list = node.Activity.Inputs
            .Where(x => StringComparer.Ordinal.Equals(x.ReferenceKey, CompleteOutcomesInputKey) && x.Value.Value is not null)
            .ToArray();
        if (list.Length == 1 && IsCompleteInputSet(node, CompleteOutcomesInputKey))
        {
            if (!string.Equals(list[0].Value.ExpressionType, "Literal", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(list[0].Value.ExpressionType, "Object", StringComparison.OrdinalIgnoreCase))
                return null;
            try
            {
                var element = list[0].Value.Value switch
                {
                    JsonElement { ValueKind: JsonValueKind.String } text => JsonDocument.Parse(text.GetString()!).RootElement,
                    JsonElement json => json,
                    var other => Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(other)
                };
                if (element.ValueKind != JsonValueKind.Array)
                    return null;
                var keys = element.EnumerateArray()
                    .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null)
                    .ToArray();
                return keys.Length == 0 || keys.Any(string.IsNullOrWhiteSpace)
                    ? null
                    : keys.Select(key => key!).Distinct(StringComparer.Ordinal).ToArray();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return ReadCompleteOutcome(node) is { } single ? [single] : null;
    }

    /// <summary>
    /// Whether a Complete input is set the way the Complete activity reads it when it runs: a blank <c>outcome</c> and an
    /// empty <c>outcomes</c> list are unset. A value given by an expression counts as set.
    /// </summary>
    private static bool IsCompleteInputSet(GraphNode node, string inputKey) =>
        node.Activity.Inputs
            .Where(x => StringComparer.Ordinal.Equals(x.ReferenceKey, inputKey))
            .Any(x => !IsUnsetCompleteValue(x.Value.Value, isList: StringComparer.Ordinal.Equals(inputKey, CompleteOutcomesInputKey)));

    private static bool IsUnsetCompleteValue(object? value, bool isList)
    {
        var text = value switch
        {
            null => null,
            string s => s,
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement { ValueKind: JsonValueKind.Array } element => element.GetArrayLength() == 0 ? null : element.GetRawText(),
            JsonElement element => element.GetRawText(),
            _ => Elsa.Serialization.Core.JsonConversionContract.Serialize(value)
        };
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!isList)
            return false;
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement is { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() == 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? ReadCompleteOutcome(GraphNode node) => ReadLiteralInput(node, CompleteOutcomeInputKey);

    /// <summary>
    /// Whether the node binds <c>computedOutcome</c> to anything but null. Even a blank literal counts, because the Complete
    /// activity reads any bound value as computed when it runs; publication then refuses it as a literal.
    /// </summary>
    private static bool HasComputedOutcome(GraphNode node) =>
        node.Activity.Inputs.Any(x => StringComparer.Ordinal.Equals(x.ReferenceKey, CompleteComputedOutcomeInputKey) &&
                                      x.Value?.Value is not null and not JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined });

    /// <summary>Whether the node's computed outcome is bound to an expression (not a literal), as spec 1248 requires.</summary>
    private static bool IsComputedOutcomeExpression(GraphNode node) =>
        node.Activity.Inputs
            .Where(x => StringComparer.Ordinal.Equals(x.ReferenceKey, CompleteComputedOutcomeInputKey))
            .Any(x => x.Value?.ExpressionType is { Length: > 0 } type &&
                      !string.Equals(type, "Literal", StringComparison.OrdinalIgnoreCase) &&
                      !string.Equals(type, "Object", StringComparison.OrdinalIgnoreCase) &&
                      !string.Equals(type, "Default", StringComparison.OrdinalIgnoreCase));

    /// <summary>The emitted outcomes a Complete node can complete with: all of them when it computes its outcome.</summary>
    private static IEnumerable<string> CompleteRouteReferenceKeys(GraphNode node, IEnumerable<string> emittedReferenceKeys) =>
        HasComputedOutcome(node)
            ? emittedReferenceKeys
            : ReadCompleteOutcomes(node) ?? [];

    private static string? ReadLiteralInput(GraphNode node, string key)
    {
        var inputs = node.Activity.Inputs
            .Where(x => StringComparer.Ordinal.Equals(x.ReferenceKey, key))
            .ToArray();
        if (inputs.Length != 1 || !string.Equals(inputs[0].Value?.ExpressionType, "Literal", StringComparison.OrdinalIgnoreCase))
            return null;

        var value = inputs[0].Value.Value switch
        {
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            _ => null
        };
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // At compile time each node carries its exact resolved dependency; CLR catalog rows have a definition id derived
    // from their type key.
    private static IReadOnlyList<GraphNode> FindCompleteNodes(
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<ActivityResolvedDependency> dependencies)
    {
        var completeOccurrences = dependencies
            .Where(x => StringComparer.Ordinal.Equals(x.DefinitionId, CompleteDefinitionId))
            .Select(x => x.OccurrenceId)
            .ToHashSet(StringComparer.Ordinal);
        return nodes.Where(x => completeOccurrences.Contains(x.NodeId)).ToArray();
    }

    // A version the catalog cannot resolve is left out: compilation resolves and checks every step exactly.
    private async ValueTask<IReadOnlyList<(GraphNode Node, IActivityDefinitionVersion Version)>> FindStepsInCatalogAsync(
        IReadOnlyList<GraphNode> nodes,
        CancellationToken cancellationToken)
    {
        if (scopeFactory is null || nodes.Count == 0)
            return [];

        await using var scope = scopeFactory.CreateAsyncScope();
        var lookup = scope.ServiceProvider.GetService<IActivityDefinitionLookup>();
        if (lookup is null)
            return [];

        var steps = new List<(GraphNode, IActivityDefinitionVersion)>();
        foreach (var node in nodes)
        {
            if (await lookup.FindVersion(node.ActivityVersionId, cancellationToken) is { } version)
                steps.Add((node, version));
        }

        return steps;
    }

    private static void ValidateRequiredInputs(
        IReadOnlyList<(GraphNode Node, IActivityDefinitionVersion Version)> steps,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        foreach (var (node, version) in steps.Where(step => !step.Node.IsLocalIntrinsic))
        {
            var bound = node.Activity.Inputs.Where(input => input.IsBound()).Select(input => input.ReferenceKey).ToHashSet(StringComparer.Ordinal);
            var missing = version.Inputs.Where(input => input.IsRequired && input.DefaultValue is null && !bound.Contains(input.ReferenceKey)).ToArray();
            if (missing.Length > 0)
                diagnostics.Add(Diagnostic(
                    "activity.graph.required-input-missing",
                    $"Step '{node.NodeId}' has no value for required input '{string.Join("', '", missing.Select(input => input.Name))}'.",
                    subject,
                    $"{node.JsonPointer}/inputs",
                    node.NodeId));
        }
    }

    private static void ValidateBoundaryOutcomeMappings(
        ActivityGraphManifest graph,
        IReadOnlyCollection<ActivityOutcomeContract> emittedOutcomes,
        IReadOnlySet<string> completeReferenceKeys,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        if (emittedOutcomes.Count == 0)
        {
            diagnostics.Add(Diagnostic(
                "activity.graph.outcome-required",
                "Graph schema 2 requires at least one emitted public boundary outcome.",
                subject,
                "/contract/outcomes"));
        }

        var emittedByReference = emittedOutcomes.ToDictionary(x => x.ReferenceKey, StringComparer.Ordinal);
        foreach (var group in graph.OutcomeMappings.GroupBy(x => x.BoundaryOutcomeReferenceKey, StringComparer.Ordinal))
        {
            if (!emittedByReference.ContainsKey(group.Key))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.outcome-mapping-boundary-unknown",
                    $"Outcome mapping '{group.Key}' does not name an emitted public boundary outcome.",
                    subject,
                    "/outcomeMappings",
                    group.Key));
            }
        }

        foreach (var outcome in emittedOutcomes)
        {
            // An outcome a Complete node selects is reachable without a mapping (spec 237 FR-014).
            if (!completeReferenceKeys.Contains(outcome.ReferenceKey) &&
                !graph.OutcomeMappings.Any(x =>
                    StringComparer.Ordinal.Equals(x.BoundaryOutcomeReferenceKey, outcome.ReferenceKey)))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.outcome-mapping-required",
                    $"Emitted public boundary outcome '{outcome.ReferenceKey}' must have at least one mapping or Complete node.",
                    subject,
                    "/outcomeMappings",
                    outcome.ReferenceKey));
            }
        }

        foreach (var group in graph.OutcomeMappings.GroupBy(x => x.SourceOutcomeReferenceKey, StringComparer.Ordinal).Where(x => x.Count() > 1))
        {
            diagnostics.Add(Diagnostic(
                "activity.graph.outcome-mapping-source-duplicate",
                $"Entry outcome '{group.Key}' maps to more than one public boundary outcome.",
                subject,
                "/outcomeMappings",
                group.Key));
        }
    }

    private static void ValidateOutcomeMappings(
        ActivityGraphManifest graph,
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<ActivityResolvedDependency> dependencies,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        if (!StringComparer.Ordinal.Equals(graph.ManifestSchemaVersion, ActivityGraphManifest.MultipleOutcomesSchemaVersion) ||
            nodes.Count == 0)
            return;

        var entry = nodes.OrderBy(x => x.Depth).ThenBy(x => x.JsonPointer, StringComparer.Ordinal).First();
        var emittedEntryOutcomes = EntryOutcomes(entry, dependencies).Where(x => x.IsEmitted)
            .ToDictionary(x => x.ReferenceKey, StringComparer.Ordinal);
        if (!entry.IsLocalIntrinsic && !dependencies.Any(x => x.OccurrenceId == entry.NodeId))
            return;
        foreach (var mapping in graph.OutcomeMappings)
        {
            if (!emittedEntryOutcomes.ContainsKey(mapping.SourceOutcomeReferenceKey))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.outcome-mapping-source-unknown",
                    $"Outcome mapping source '{mapping.SourceOutcomeReferenceKey}' is not emitted by graph entry '{entry.NodeId}'.",
                    subject,
                    "/outcomeMappings",
                    mapping.SourceOutcomeReferenceKey));
            }
        }
    }

    private static IReadOnlyCollection<ActivityOutcomeContract> EntryOutcomes(GraphNode entry, IReadOnlyList<ActivityResolvedDependency> dependencies) =>
        entry.IsLocalIntrinsic ? [new("done", "Done", true)] :
            dependencies.FirstOrDefault(x => x.OccurrenceId == entry.NodeId)?.Contract.Outcomes ?? [];

    private VariableDefinition? LocalVariableTarget(GraphNode node, ActivityGraphManifest graph, IReadOnlyList<GraphNode> nodes)
    {
        var target = node.Activity.Intrinsic?.Variable;
        if (target is null) return null;
        // Spec 1244 FR-001: the graph's own variables, addressed inside the body as scope `workflow` (or Studio's legacy
        // `activity-graph`). Placement remaps that scope to the placed boundary; nothing outside the body is reachable.
        if (target.IsWorkflowScope || target.DeclaringScopeId == "activity-graph")
        {
            var own = graph.Variables.Where(variable => variable.ReferenceKey == target.ReferenceKey).ToArray();
            return own.Length == 1 ? new VariableDefinition(own[0].ReferenceKey, own[0].Name, own[0].Type, own[0].StorageDriverKey, null) : null;
        }
        var parentId = node.ParentOccurrenceId;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (parentId is not null && visited.Add(parentId))
        {
            var parent = nodes.FirstOrDefault(candidate => candidate.NodeId == parentId);
            if (parent is null) return null;
            if (parent.NodeId == target.DeclaringScopeId)
            {
                var declarations = activityStructureService.ProjectScopedVariables(parent.Activity)
                    .Where(variable => variable.ReferenceKey == target.ReferenceKey).ToArray();
                return declarations.Length == 1 ? declarations[0] : null;
            }
            parentId = parent.ParentOccurrenceId;
        }
        return null;
    }

    private ExecutableActivityStructure? CompileBodyStructure(GraphNode node, IActivityTemplateInputBindingCompiler? compiler)
    {
        var structure = activityStructureService.CompileExecutableStructure(node.Activity);
        if (structure is null) return null;
        var variables = activityStructureService.ProjectScopedVariables(node.Activity);
        var iterationValues = activityStructureService.ProjectIterationVariables(node.Activity).Select(value => value.ReferenceKey).ToArray();
        var declarations = variables.Count == 0 ? [] : compiler!.CompileGraphVariables(node.NodeId, variables);
        return CompiledStructureFields.Compile(structure, declarations, iterationValues, NodeSerializerOptions);
    }

    private ExecutableNode CompileLocalSet(GraphNode node, VariableDefinition target, ActivityGraphManifest graph, IReadOnlyList<GraphNode> nodes, DesignActivityContract contract, IActivityTemplateInputBindingCompiler compiler)
    {
        // Native Set compiles its value under the declared policy; the promoted local Set must not reinterpret the
        // argument envelope's storage or sensitivity hints as new requirements.
        var bindings = compiler.CompileGraphIntrinsicInputs(node.NodeId,
            [new InputDefinition(WorkflowIntrinsicInputKeys.Value, WorkflowIntrinsicInputKeys.Value, target.Type, null,
                target.Name, null, IsNullable: true, IsRequired: true)], node.Activity.Inputs).ToDictionary(binding => binding.Key, binding => binding.Value, StringComparer.Ordinal);
        var value = bindings[WorkflowIntrinsicInputKeys.Value];
        TypeReference? sourceType = null;
        if (value.Source == RuntimeInputBindingSource.VariableRead && value.Variable is { } variable)
        {
            var sourceDeclarations = variable.DeclaringScopeId is "workflow" or "activity-graph"
                ? graph.Variables.Where(item => item.ReferenceKey == variable.VariableKey).Select(item => item.Type).ToArray()
                : nodes.Where(owner => owner.NodeId == variable.DeclaringScopeId).SelectMany(owner => activityStructureService.ProjectScopedVariables(owner.Activity))
                    .Where(item => item.ReferenceKey == variable.VariableKey).Select(item => item.Type).ToArray();
            if (sourceDeclarations.Length == 1) sourceType = sourceDeclarations[0];
        }
        else if (value.Source == RuntimeInputBindingSource.WorkflowRequest && string.IsNullOrWhiteSpace(value.WorkflowRequest!.Path))
            sourceType = contract.Inputs.FirstOrDefault(input => input.ReferenceKey == value.WorkflowRequest.MemberKey)?.Type;
        bindings[WorkflowIntrinsicInputKeys.Value] = compiler.PinAssignmentSourceConversion(node.NodeId, value, sourceType);
        var payload = JsonSerializer.SerializeToElement(new
        {
            kind = "Set", schemaVersion = "1.0.0", node.ParentOccurrenceId, node.ChildSlotName, node.ChildIndex
        }, NodeSerializerOptions);
        return new ExecutableNode($"set-local:{node.NodeId}", node.NodeId, "elsa.intrinsic.set", "1.0.0",
            WellKnownRuntimeActivityConsumers.Intrinsic, payload, bindings, new Dictionary<string, string>(),
            intrinsicKind: WorkflowIntrinsicKind.Set,
            intrinsicVariable: new RuntimeVariableReference(target.ReferenceKey,
                node.Activity.Intrinsic!.Variable!.IsWorkflowScope ? VariableReference.WorkflowScopeId : node.Activity.Intrinsic.Variable.DeclaringScopeId!));
    }

    /// <summary>
    /// Spec 1244 FR-005: Correlate and Set Name in a body change the running workflow's correlation ID and instance name
    /// (the caller's), as at workflow level. Parent, slot and index let placement attach the leaf in the body.
    /// </summary>
    private static ExecutableNode CompileIdentity(GraphNode node, IActivityTemplateInputBindingCompiler compiler)
    {
        var authoredKind = node.Activity.Intrinsic!.Kind;
        var kind = authoredKind == AuthoredWorkflowIntrinsicKind.SetCorrelationId
            ? WorkflowIntrinsicKind.SetCorrelationId
            : WorkflowIntrinsicKind.SetInstanceName;
        var bindings = compiler.CompileGraphIntrinsicInputs(node.NodeId,
            [new InputDefinition(WorkflowIntrinsicInputKeys.Value, WorkflowIntrinsicInputKeys.Value, new TypeReference("String"), null,
                WorkflowIntrinsicInputKeys.Value, null, IsNullable: true, IsRequired: true)], node.Activity.Inputs)
            .ToDictionary(binding => binding.Key, binding => binding.Value, StringComparer.Ordinal);
        var payload = JsonSerializer.SerializeToElement(new
        {
            kind = authoredKind.ToString(), schemaVersion = "1.0.0", node.ParentOccurrenceId, node.ChildSlotName, node.ChildIndex
        }, NodeSerializerOptions);
        var prefix = kind == WorkflowIntrinsicKind.SetCorrelationId ? "set-correlation-id" : "set-instance-name";
        return new ExecutableNode($"{prefix}:{node.NodeId}", node.NodeId, $"elsa.intrinsic.{authoredKind.ToString().ToLowerInvariant()}", "1.0.0",
            WellKnownRuntimeActivityConsumers.Intrinsic, payload, bindings, new Dictionary<string, string>(),
            intrinsicKind: kind);
    }

    private ExecutableNode CompileSetOutput(GraphNode node, ActivityOutputContract output, IActivityTemplateInputBindingCompiler compiler)
    {
        InputDefinition Input(string key, TypeReference type, bool nullable) =>
            new(key, key, type, null, key, null, IsNullable: nullable, IsRequired: true);
        var bindings = compiler.CompileGraphInputs(node.NodeId,
            [Input(WorkflowIntrinsicInputKeys.Name, new TypeReference("String"), false), Input(WorkflowIntrinsicInputKeys.Value, output.Type, true)],
            node.Activity.Inputs);
        // Parent, slot and index let placement attach this local leaf alongside exact catalog dependencies.
        var payload = JsonSerializer.SerializeToElement(new
        {
            kind = "SetOutput", output.ReferenceKey, output.Type, output.StorageDriverKey,
            node.ParentOccurrenceId, node.ChildSlotName, node.ChildIndex
        }, new JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options));
        return new ExecutableNode($"set-output:{node.NodeId}", node.NodeId, "elsa.intrinsic.setoutput", "1.0.0",
            WellKnownRuntimeActivityConsumers.Intrinsic, payload, bindings, new Dictionary<string, string>(),
            intrinsicKind: WorkflowIntrinsicKind.SetOutput, descriptorSchemaVersion: WorkflowIntrinsicDescriptorSchemas.ActivityOutput);
    }

    private static void ValidateDependencies(
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<ActivityResolvedDependency> dependencies,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        var nodeOccurrences = nodes.Select(x => x.NodeId).ToHashSet(StringComparer.Ordinal);
        var dependenciesByOccurrence = dependencies
            .GroupBy(x => x.OccurrenceId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);

        foreach (var node in nodes)
        {
            if (!dependenciesByOccurrence.TryGetValue(node.NodeId, out var matches))
            {
                diagnostics.Add(Diagnostic(
                    ActivityErrorCodes.DependencyUnresolved,
                    $"Graph node '{node.NodeId}' has no exact resolved dependency.",
                    subject,
                    node.JsonPointer,
                    node.NodeId));
                continue;
            }

            if (matches.Length != 1)
            {
                diagnostics.Add(Diagnostic(
                    "activity.dependency.occurrence-duplicate",
                    $"Graph node '{node.NodeId}' has more than one resolved dependency for the same occurrence.",
                    subject,
                    node.JsonPointer,
                    node.NodeId));
                continue;
            }

            if (!string.Equals(matches[0].VersionId, node.ActivityVersionId, StringComparison.Ordinal))
            {
                diagnostics.Add(Diagnostic(
                    "activity.dependency.version-mismatch",
                    $"Graph node '{node.NodeId}' does not match its exact resolved activity version.",
                    subject,
                    $"{node.JsonPointer}/activityVersionId",
                    node.NodeId));
            }
        }

        foreach (var dependency in dependencies.Where(x => !nodeOccurrences.Contains(x.OccurrenceId)))
        {
            diagnostics.Add(Diagnostic(
                "activity.dependency.occurrence-unused",
                $"Resolved dependency occurrence '{dependency.OccurrenceId}' does not exist in the graph.",
                subject,
                referenceKey: dependency.OccurrenceId));
        }
    }

    private void ValidateDeclaredStructures(
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<ActivityResolvedDependency> dependencies,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        var dependenciesByOccurrence = dependencies
            .GroupBy(x => x.OccurrenceId, StringComparer.Ordinal)
            .Where(x => x.Count() == 1)
            .ToDictionary(x => x.Key, x => x.Single(), StringComparer.Ordinal);

        foreach (var node in nodes)
        {
            var actual = node.Activity.Structure;
            if (actual is null ||
                !dependenciesByOccurrence.TryGetValue(node.NodeId, out var dependency) ||
                !StringComparer.Ordinal.Equals(dependency.VersionId, node.ActivityVersionId))
                continue;

            if (dependency.DeclaredStructure is not { } declared)
            {
                if (activityStructureService.HasHandler(actual))
                {
                    diagnostics.Add(Diagnostic(
                        "activity.graph.structure-contract-undeclared",
                        $"Graph node '{node.NodeId}' uses handled structure '{actual.Kind}@{actual.SchemaVersion}', but exact activity version '{node.ActivityVersionId}' declares no structure contract.",
                        subject,
                        $"{node.JsonPointer}/structure",
                        node.NodeId,
                        new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["structureKind"] = actual.Kind,
                            ["structureSchemaVersion"] = actual.SchemaVersion
                        }));
                }

                continue;
            }

            if (!StringComparer.Ordinal.Equals(actual.Kind, declared.Kind) ||
                !StringComparer.Ordinal.Equals(actual.SchemaVersion, declared.SchemaVersion))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.structure-contract-mismatch",
                    $"Graph node '{node.NodeId}' carries structure '{actual.Kind}@{actual.SchemaVersion}', but exact activity version '{node.ActivityVersionId}' declares '{declared.Kind}@{declared.SchemaVersion}'.",
                    subject,
                    $"{node.JsonPointer}/structure",
                    node.NodeId,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["actualKind"] = actual.Kind,
                        ["actualSchemaVersion"] = actual.SchemaVersion,
                        ["declaredKind"] = declared.Kind,
                        ["declaredSchemaVersion"] = declared.SchemaVersion
                    }));
                continue;
            }

            if (!activityStructureService.HasHandler(actual))
            {
                diagnostics.Add(Diagnostic(
                    "activity.graph.structure-handler-unavailable",
                    $"Graph node '{node.NodeId}' uses declared structure '{declared.Kind}@{declared.SchemaVersion}', but no handler is registered for that exact contract.",
                    subject,
                    $"{node.JsonPointer}/structure",
                    node.NodeId,
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["structureKind"] = declared.Kind,
                        ["structureSchemaVersion"] = declared.SchemaVersion
                    }));
            }
        }
    }

    private void ValidateBoundaryInputReads(ActivityGraphManifest graph, DesignActivityContract contract,
        ActivityDiagnosticSubject subject, ICollection<ActivityDiagnostic> diagnostics)
    {
        var inputs = contract.Inputs.Select(x => x.ReferenceKey).ToHashSet(StringComparer.Ordinal);
        for (var index = 0; index < graph.Variables.Count; index++)
            Check(graph.Variables[index].InitialValue, $"/variables/{index}/initialValue", graph.Variables[index].ReferenceKey);
        for (var index = 0; index < graph.OutputMappings.Count; index++)
        {
            var mapping = graph.OutputMappings[index];
            var pointer = $"/outputMappings/{index}/source";
            var source = mapping.Source;
            Check(source, pointer, mapping.OutputReferenceKey);
            var validators = (expressionValidators ?? []).Where(validator =>
                StringComparer.OrdinalIgnoreCase.Equals(validator.Language, source.Syntax)).ToArray();
            if (validators.Length == 0)
                continue;

            if (!PortableExpressionSource.TryRead(source.Value, allowReferenceKeys: true, out var portableSource))
            {
                diagnostics.Add(Diagnostic("activity.graph.output.source-invalid",
                    "Enter source text or source text with explicit reference-key binding for this output.",
                    subject, pointer, mapping.OutputReferenceKey));
                continue;
            }

            foreach (var validator in validators)
            foreach (var finding in validator.Validate(portableSource))
                diagnostics.Add(Diagnostic("activity.graph.output.source-invalid", finding, subject, pointer, mapping.OutputReferenceKey));
        }

        void Check(ActivityInputDefault? source, string pointer, string referenceKey)
        {
            if (source is null || !StringComparer.OrdinalIgnoreCase.Equals(source.Syntax, "Input"))
                return;
            if (source.Value.ValueKind != JsonValueKind.Object || !source.Value.TryGetProperty("referenceKey", out var key) ||
                key.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(key.GetString()))
                diagnostics.Add(Diagnostic("activity.graph.boundary-input-malformed",
                    "A graph Input expression must name a declared public input by its reference key.", subject, pointer, referenceKey));
            else if (!inputs.Contains(key.GetString()!))
                diagnostics.Add(Diagnostic("activity.graph.boundary-input-unknown",
                    "The graph Input expression names an undeclared public input.", subject, pointer, referenceKey));
        }
    }

    private IReadOnlyList<GraphNode> EnumerateNodes(JsonElement root)
    {
        // ValidateGraph refuses a root that cannot be read, so an empty body here is never accepted.
        if (!TryReadRootNode(root, out var rootNode))
            return [];

        var pointers = EnumerateNodeCandidates(root)
            .Where(x => TryReadNode(x.Element, out _, out _))
            .GroupBy(x => x.Element.GetProperty("nodeId").GetString()!, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First().JsonPointer, StringComparer.Ordinal);
        var nodes = new List<GraphNode>();
        var pending = new Stack<(
            ActivityNode Node,
            string? ParentOccurrenceId,
            string ChildSlotName,
            int ChildIndex,
            long Depth,
            IReadOnlyCollection<ActivityContractMemberUsage> StructureMemberUsage)>();
        pending.Push((rootNode, null, "activity-graph", 0, 1, []));

        while (pending.TryPop(out var item))
        {
            if (string.IsNullOrWhiteSpace(item.Node.NodeId) || string.IsNullOrWhiteSpace(item.Node.ActivityVersionId))
                continue;
            // The exact node reader leaves a missing or wrongly cased argument list null. MalformedArguments refuses
            // both; every later read sees an empty list instead of failing.
            if (item.Node.Inputs is null || item.Node.Outputs is null)
                item.Node = item.Node with { Inputs = item.Node.Inputs ?? [], Outputs = item.Node.Outputs ?? [] };
            var pointer = pointers.GetValueOrDefault(item.Node.NodeId, "/rootActivity");
            var element = FindNodeElement(root, item.Node.NodeId) ?? root;
            var memberUsage = PublicMemberUsage(element)
                .Concat(item.StructureMemberUsage)
                .Distinct()
                .OrderBy(x => x.MemberKind, StringComparer.Ordinal)
                .ThenBy(x => x.ReferenceKey, StringComparer.Ordinal)
                .ToArray();
            nodes.Add(new(
                item.Node.NodeId,
                item.Node.ActivityVersionId,
                pointer,
                item.Depth,
                element,
                item.Node,
                item.ParentOccurrenceId,
                item.ChildSlotName,
                item.ChildIndex,
                memberUsage));

            var structureMemberUsage = activityStructureService.ProjectChildContractMemberUsage(item.Node)
                .GroupBy(x => x.NodeId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyCollection<ActivityContractMemberUsage>)group
                        .SelectMany(x => x.MemberUsage)
                        .Distinct()
                        .ToArray(),
                    StringComparer.Ordinal);
            foreach (var slot in activityStructureService.ProjectChildren(item.Node).Reverse())
            {
                var children = slot.Activities.ToArray();
                for (var index = children.Length - 1; index >= 0; index--)
                {
                    var child = children[index];
                    pending.Push((
                        child,
                        item.Node.NodeId,
                        slot.Name,
                        index,
                        item.Depth + 1,
                        string.IsNullOrWhiteSpace(child.NodeId)
                            ? []
                            : structureMemberUsage.GetValueOrDefault(child.NodeId) ?? []));
                }
            }
        }

        return nodes;
    }

    private JsonElement? FindNodeElement(JsonElement root, string nodeId)
    {
        foreach (var candidate in EnumerateNodeCandidates(root))
            if (TryReadNode(candidate.Element, out var candidateId, out _) && StringComparer.Ordinal.Equals(candidateId, nodeId))
                return candidate.Element;
        return null;
    }

    private IReadOnlyList<NodeCandidate> EnumerateNodeCandidates(JsonElement root)
    {
        var candidates = new List<NodeCandidate>();
        var pending = new Stack<NodeCandidate>();
        pending.Push(new(root, "/rootActivity"));

        while (pending.TryPop(out var item))
        {
            candidates.Add(item);
            if (!TryReadStructure(item.Element, out var structure) ||
                !activityStructureService.HasHandler(structure))
                continue;

            PushOwnedStructureCandidates(
                structure.Payload,
                $"{item.JsonPointer}/structure/payload",
                pending);
        }

        return candidates;
    }

    private static void PushOwnedStructureCandidates(
        JsonElement payload,
        string pointer,
        Stack<NodeCandidate> candidates)
    {
        var pending = new Stack<(JsonElement Element, string Pointer, bool IsCandidate)>();
        pending.Push((payload, pointer, false));

        while (pending.TryPop(out var item))
        {
            if (item.IsCandidate || LooksLikeAuthoredNode(item.Element))
            {
                candidates.Push(new(item.Element, item.Pointer));
                continue;
            }

            if (item.Element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in item.Element.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                {
                    var propertyPointer = $"{item.Pointer}/{EscapePointer(property.Name)}";
                    if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        var elements = property.Value.EnumerateArray().ToArray();
                        var containsAuthoredNodes = StringComparer.Ordinal.Equals(property.Name, "activities");
                        for (var index = 0; index < elements.Length; index++)
                            pending.Push((elements[index], $"{propertyPointer}/{index}", containsAuthoredNodes));
                    }
                    else
                    {
                        pending.Push((property.Value, propertyPointer, false));
                    }
                }
            }
            else if (item.Element.ValueKind == JsonValueKind.Array)
            {
                var elements = item.Element.EnumerateArray().ToArray();
                for (var index = 0; index < elements.Length; index++)
                    pending.Push((elements[index], $"{item.Pointer}/{index}", false));
            }
        }
    }

    private static bool LooksLikeAuthoredNode(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object &&
        (element.TryGetProperty("nodeId", out _) ||
         element.TryGetProperty("activityVersionId", out _)) &&
        (element.TryGetProperty("activityVersionId", out _) ||
         element.TryGetProperty("inputs", out _) ||
         element.TryGetProperty("outputs", out _) ||
         element.TryGetProperty("structure", out _));

    private static bool TryReadStructure(JsonElement element, out ActivityNodeStructure structure)
    {
        structure = null!;
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("structure", out var structureElement) ||
            structureElement.ValueKind != JsonValueKind.Object ||
            !TryReadRequiredString(structureElement, "kind", out var kind) ||
            !TryReadRequiredString(structureElement, "schemaVersion", out var schemaVersion) ||
            !structureElement.TryGetProperty("payload", out var payload) ||
            payload.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return false;

        structure = new(kind!, schemaVersion!, payload);
        return true;
    }

    private static bool TryReadNode(JsonElement element, out string? nodeId, out string? activityVersionId)
    {
        nodeId = null;
        activityVersionId = null;
        if (element.ValueKind != JsonValueKind.Object ||
            !TryReadRequiredString(element, "nodeId", out nodeId) ||
            !TryReadRequiredString(element, "activityVersionId", out activityVersionId))
            return false;

        return true;
    }

    private static void ValidateForbiddenCapabilities(
        IReadOnlyList<NodeCandidate> candidates,
        ActivityDiagnosticSubject subject,
        ICollection<ActivityDiagnostic> diagnostics)
    {
        foreach (var candidate in candidates.Where(x => x.Element.ValueKind == JsonValueKind.Object))
        {
            foreach (var property in candidate.Element.EnumerateObject())
            {
                var pointer = $"{candidate.JsonPointer}/{EscapePointer(property.Name)}";
                if (IsEnabled(property.Value) && IsTriggerCapability(property.Name))
                    diagnostics.Add(Diagnostic("activity.graph.trigger-entry-forbidden", "Trigger entry is not valid in graph schema 1.", subject, pointer));
                if (IsEnabled(property.Value) && IsRootMutationCapability(property.Name))
                    diagnostics.Add(Diagnostic("activity.graph.workflow-root-mutation-forbidden", "Workflow-root mutation is not valid in graph schema 1.", subject, pointer));

                if (string.Equals(property.Name, "capabilities", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.Array)
                {
                    var index = 0;
                    foreach (var capability in property.Value.EnumerateArray())
                    {
                        var value = capability.ValueKind == JsonValueKind.String ? capability.GetString() : null;
                        if (value is not null && IsTriggerCapability(value))
                            diagnostics.Add(Diagnostic("activity.graph.trigger-entry-forbidden", "Trigger entry is not valid in graph schema 1.", subject, $"{pointer}/{index}"));
                        if (value is not null && IsRootMutationCapability(value))
                            diagnostics.Add(Diagnostic("activity.graph.workflow-root-mutation-forbidden", "Workflow-root mutation is not valid in graph schema 1.", subject, $"{pointer}/{index}"));
                        index++;
                    }
                }
            }
        }
    }

    private static bool TryReadRootNode(JsonElement root, [NotNullWhen(true)] out ActivityNode? node)
    {
        try
        {
            node = root.Deserialize<ActivityNode>(NodeSerializerOptions);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            node = null;
        }

        return node is not null;
    }

    // The relative pointer of a missing or null argument list, or of each argument the activity node reader cannot
    // read or that has no reference key. A node with no arguments carries an empty list.
    private static IEnumerable<string> MalformedArguments(JsonElement node, string propertyName)
    {
        if (node.ValueKind != JsonValueKind.Object)
            yield break;

        // The node reader is exact (spec 1207): a list under any other casing would be silently ignored, so it is refused.
        var misnamed = false;
        foreach (var variant in node.EnumerateObject())
            if (string.Equals(variant.Name, propertyName, StringComparison.OrdinalIgnoreCase) && !string.Equals(variant.Name, propertyName, StringComparison.Ordinal))
            {
                misnamed = true;
                yield return $"/{EscapePointer(variant.Name)}";
            }

        // A missing list is refused too, unless a wrongly cased one already stands in its place.
        if (!node.TryGetProperty(propertyName, out var arguments))
        {
            if (!misnamed)
                yield return $"/{EscapePointer(propertyName)}";
            yield break;
        }

        var name = EscapePointer(propertyName);
        if (arguments.ValueKind != JsonValueKind.Array) // null included
        {
            yield return $"/{name}";
            yield break;
        }

        var index = 0;
        foreach (var argument in arguments.EnumerateArray())
        {
            ArgumentState? state;
            try
            {
                state = argument.Deserialize<ArgumentState>(NodeSerializerOptions);
            }
            catch (JsonException)
            {
                state = null;
            }

            if (state is null || string.IsNullOrWhiteSpace(state.ReferenceKey))
                yield return $"/{name}/{index}";
            index++;
        }
    }

    // The node reader matches property names without regard to case, so these checks do too.
    private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonProperty property)
    {
        property = default;
        if (element.ValueKind != JsonValueKind.Object)
            return false;

        foreach (var candidate in element.EnumerateObject())
        {
            if (string.Equals(candidate.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                property = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool TryReadRequiredString(JsonElement element, string propertyName, out string? value)
    {
        value = null;
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
            return false;

        value = property.GetString();
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool IsTriggerCapability(string value) => Normalize(value) is
        "trigger" or "istrigger" or "triggerentry" or "canstartworkflow";

    private static bool IsRootMutationCapability(string value) => Normalize(value) is
        "isworkflowroot" or "mutatesworkflowroot" or "workflowrootmutation";

    private static string Normalize(string value) => new(value
        .Where(char.IsLetterOrDigit)
        .Select(char.ToLowerInvariant)
        .ToArray());

    private static bool IsEnabled(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.String => string.Equals(value.GetString(), "true", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    // The graph runtimes consume the compiled literal JSON directly. Studio's JSON editor carries the source text
    // under Object syntax for scalar JSON variables and under Literal syntax for collection defaults.
    private static readonly IReadOnlySet<string> JsonValuedTypeAliases = new HashSet<string>(StringComparer.Ordinal)
    {
        "Object",
        // The dynamic kind that replaces Object as a variable type (spec 1228 FR-017, FR-018).
        Elsa.Primitives.Models.TypeAliasConvention.AnyAlias,
        "System.Text.Json.JsonElement"
    };

    private static bool TryStructureVariableInitialValue(ActivityGraphVariable variable, out ActivityInputDefault? structured)
    {
        var source = variable.InitialValue;
        structured = source;
        if (source is null) return true;
        var collection = UsesArrayLiteral(variable.Type);
        var literal = StringComparer.OrdinalIgnoreCase.Equals(source.Syntax, "Literal");
        var jsonObject = StringComparer.OrdinalIgnoreCase.Equals(source.Syntax, "Object") &&
                         JsonValuedTypeAliases.Contains(variable.Type.Alias);
        if (!(collection && literal) && !jsonObject) return true;
        if (source.Value.ValueKind != JsonValueKind.String)
            return !collection || source.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Null;
        try
        {
            using var document = JsonDocument.Parse(source.Value.GetString()!);
            if (collection && document.RootElement.ValueKind != JsonValueKind.Array) return false;
            structured = source with { Value = document.RootElement.Clone() };
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool UsesArrayLiteral(TypeReference type) =>
        type.CollectionKind is CollectionKind.Array or CollectionKind.List or CollectionKind.HashSet;

    private static bool CanReadCollectionInitialValue(JsonElement value, TypeReference reference, IWellKnownTypeRegistry registry)
    {
        var type = TypeReferenceFactory.Resolve(reference, registry.GetTypeOrDefault);
        try
        {
            JsonConversionContract.For(type).Read(value, type);
            return true;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or ArgumentException or FormatException or OverflowException)
        {
            return false;
        }
    }

    private JsonElement BuildBoundaryPayload(
        ActivityGraphManifest graph,
        DesignActivityContract contract,
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyList<ActivityResolvedDependency> dependencies,
        IReadOnlyList<GraphNode> completeNodes)
    {
        var nodesByOccurrence = nodes.ToDictionary(x => x.NodeId, StringComparer.Ordinal);
        var entryOccurrenceId = nodes.OrderBy(x => x.Depth).ThenBy(x => x.JsonPointer, StringComparer.Ordinal).First().NodeId;
        var entryOutcomes = EntryOutcomes(nodesByOccurrence[entryOccurrenceId], dependencies).ToDictionary(x => x.ReferenceKey, StringComparer.Ordinal);
        var boundaryOutcomes = contract.Outcomes.ToDictionary(x => x.ReferenceKey, StringComparer.Ordinal);
        var outcomeMappings = graph.OutcomeMappings
            .Select(mapping => new
            {
                sourceOutcomeName = entryOutcomes[mapping.SourceOutcomeReferenceKey].Name,
                boundaryOutcomeName = boundaryOutcomes[mapping.BoundaryOutcomeReferenceKey].Name
            })
            .ToArray();
        var plan = new
        {
            planSchemaVersion = "1",
            entryOccurrenceId,
            occurrences = dependencies.Select(dependency =>
            {
                var node = nodesByOccurrence[dependency.OccurrenceId];
                return new
                {
                    occurrenceId = dependency.OccurrenceId,
                    definitionId = dependency.DefinitionId,
                    definitionVersionId = dependency.VersionId,
                    version = dependency.Version,
                    templateId = dependency.TemplateId,
                    templateHash = dependency.TemplateHash,
                    nodeOrigin = dependency.NodeOrigin,
                    parentOccurrenceId = dependency.ParentOccurrenceId,
                    childSlotName = dependency.ChildSlotName,
                    childIndex = dependency.ChildIndex,
                    authoredDepth = node.Depth,
                    inputBindings = EffectiveInputArray(node),
                    outputBindings = ReadCarriedArray(node.Element, "outputs")
                };
            }).ToArray(),
            variables = graph.Variables.Select(variable => TryStructureVariableInitialValue(variable, out var initialValue)
                ? variable with { InitialValue = initialValue }
                : variable).ToArray(),
            outputMappings = graph.OutputMappings,
            inputs = contract.Inputs
                .OrderBy(x => x.ReferenceKey, StringComparer.Ordinal)
                .Select(x => new
                {
                    referenceKey = x.ReferenceKey,
                    name = x.Name,
                    type = x.Type,
                    storageDriverKey = x.StorageDriverKey,
                    durability = x.Durability,
                    x.Default
                })
                .ToArray(),
            outputs = contract.Outputs
                .OrderBy(x => x.ReferenceKey, StringComparer.Ordinal)
                .Select(x => new
                {
                    referenceKey = x.ReferenceKey,
                    name = x.Name,
                    type = x.Type,
                    storageDriverKey = x.StorageDriverKey,
                    durability = x.Durability
                })
                .ToArray(),
            inputReferenceKeys = contract.Inputs.Select(x => x.ReferenceKey).Order(StringComparer.Ordinal).ToArray(),
            outputReferenceKeys = contract.Outputs.Select(x => x.ReferenceKey).Order(StringComparer.Ordinal).ToArray(),
            requiredInputReferenceKeys = contract.Inputs.Where(x => x.IsRequired).Select(x => x.ReferenceKey).Order(StringComparer.Ordinal).ToArray(),
            requiredOutputReferenceKeys = contract.Outputs.Where(x => x.IsRequired).Select(x => x.ReferenceKey).Order(StringComparer.Ordinal).ToArray()
        };
        var serializerOptions = new JsonSerializerOptions(Elsa.Serialization.Core.JsonBaseline.Options);
        var payload = JsonSerializer.SerializeToElement(plan, serializerOptions);
        var closedPayload = payload.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.Clone(), StringComparer.Ordinal);
        // The body is a closed value scope. Placement reads this to remap body references and mark the
        // boundary; versions compiled before it keep resolving their body against the caller.
        closedPayload["scopeModel"] = JsonSerializer.SerializeToElement(Elsa.Workflows.Runtime.Core.Constants.RuntimeMetadataKeys.ActivityExecutionScopeClosed, serializerOptions);
        if (!StringComparer.Ordinal.Equals(graph.ManifestSchemaVersion, ActivityGraphManifest.MultipleOutcomesSchemaVersion))
            return JsonSerializer.SerializeToElement(closedPayload, serializerOptions);

        var schemaTwoPayload = closedPayload;
        schemaTwoPayload["outcomeMappings"] = JsonSerializer.SerializeToElement(outcomeMappings, serializerOptions);

        // Only graphs with a Complete node need explicit completion routes.
        if (completeNodes.Count != 0)
        {
            var completeOutcomes = completeNodes
                .SelectMany(node => CompleteRouteReferenceKeys(node, contract.Outcomes.Where(outcome => outcome.IsEmitted).Select(outcome => outcome.ReferenceKey)))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(referenceKey => new
                {
                    referenceKey,
                    boundaryOutcomeName = boundaryOutcomes[referenceKey].Name
                })
                .ToArray();
            schemaTwoPayload["completeOutcomes"] = JsonSerializer.SerializeToElement(completeOutcomes, serializerOptions);
        }

        return JsonSerializer.SerializeToElement(schemaTwoPayload, serializerOptions);
    }

    private Elsa.Workflows.Runtime.Core.Models.ActivityContract BuildRuntimeContract(
        ActivityTemplateCompilationRequest request,
        JsonElement descriptorPayload)
    {
        var resultPolicy = ActivityValuePolicy.Default with { Lifecycle = ActivityValueLifecycle.Result };
        var inputs = request.Contract.Inputs.Select(input => new Elsa.Workflows.Runtime.Core.Models.ActivityInputContract(
            input.ReferenceKey,
            input.Name,
            new ValueTypeDescriptor(input.Type.Alias, input.Type.CollectionKind),
            input.IsRequired,
            isNullable: true,
            input.Default is not null,
            input.Default?.Value,
            ValuePolicyCombiner.ApplyInputDeclaration(ActivityValuePolicy.Default, input.HidesValue(), isCredential: false)));
        var projections = request.Contract.Outputs.Select(output => new ActivityResultProjectionContract(
            output.ReferenceKey,
            output.ReferenceKey,
            new ValueTypeDescriptor(output.Type.Alias, output.Type.CollectionKind),
            output.IsRequired,
            resultPolicy,
            output.SourceRepresentation));
        var outcomes = request.Contract.Outcomes
            .Where(outcome => outcome.IsEmitted)
            .Select(outcome => outcome.Name)
            .ToArray();

        return new Elsa.Workflows.Runtime.Core.Models.ActivityContract(
            request.ActivityTypeKey,
            // Release provenance belongs to the source reference. Pin the runtime contract
            // schema, as source-owned CLR templates do, so a cosmetic republish keeps its hash.
            RuntimeDescriptorSchemaVersion,
            WellKnownRuntimeActivityConsumers.GraphActivity,
            descriptorPayload,
            inputs,
            new ActivityResultContract(
                new ValueTypeDescriptor(TypeAliasConvention.AnyAlias),
                isRequired: true,
                resultPolicy,
                projections,
                ValueRepresentation.StructuredValue),
            outcomes,
            new ActivityActivationRequirement(
                WellKnownRuntimeActivityConsumers.GraphActivity,
                WellKnownRuntimeActivityConsumers.GraphActivity));
    }

    private static JsonElement ReadCarriedArray(JsonElement node, string propertyName)
    {
        if (!node.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.Array)
            return EmptyArray();
        return value.Clone();
    }

    private static ActivityTemplateCompilation EmptyCompilation(
        string providerFingerprint,
        IReadOnlyList<ActivityDiagnostic> diagnostics) => new(
        null,
        [],
        [],
        [],
        new(0, 0, 0, 0, 0, 0, 0),
        providerFingerprint,
        [],
        diagnostics);

    private static JsonElement EmptyArray()
    {
        using var document = JsonDocument.Parse("[]");
        return document.RootElement.Clone();
    }

    private static ActivityDiagnosticSubject ProposalSubject() => new("ActivityDefinition", Key);

    // A closed-scope body refers only to what the activity declares or contains.
    private void ValidateBodyReferences(
        ActivityGraphManifest graph,
        DesignActivityContract contract,
        IReadOnlyList<GraphNode> nodes,
        IReadOnlyDictionary<string, DesignActivityContract>? dependencyContracts,
        ActivityDiagnosticSubject subject,
        List<ActivityDiagnostic> diagnostics)
    {
        var bodyNodes = nodes
            .Select(node => new GraphBodyReferenceValidator.BodyNode(node.NodeId, node.JsonPointer, node.ParentOccurrenceId, EffectiveReferenceElement(node)))
            .ToArray();
        foreach (var finding in GraphBodyReferenceValidator.Validate(graph, contract, bodyNodes, dependencyContracts))
            diagnostics.Add(Diagnostic(finding.Code, finding.Message, subject, finding.JsonPointer, finding.ReferenceKey));
    }

    // Spec 266: captures into the activity's own variables whose order the body does not fix are reported as warnings,
    // alongside any errors; compilation still succeeds when there are no errors. Spec 1241 FR-009: the body's step writes
    // are checked as a workflow draft's are, and its step writers join the concurrent-write rule.
    private async ValueTask ValidateWriteOrderAsync(
        ActivityGraphManifest graph,
        IReadOnlyList<GraphNode> nodes,
        ActivityDiagnosticSubject subject,
        List<ActivityDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        if (nodes.FirstOrDefault(x => x.ParentOccurrenceId is null)?.Activity is not { } root)
            return;

        var pointers = nodes.GroupBy(x => x.NodeId, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.First().JsonPointer, StringComparer.Ordinal);
        var stepWrites = await AnalyzeStepWritesAsync(graph, root, cancellationToken);
        // A reference to a variable the body does not declare, or to a scope that is not around the node, is already
        // refused by the body-reference check for that input; one mistake gets one error.
        bool IsReportedByBodyReferences(ValidationError finding, string nodeId) =>
            finding.Type == StepVariableWriteRules.VariableReference &&
            finding.Path.Split('/') is [_, "inputs", var inputKey] &&
            pointers.GetValueOrDefault(nodeId) is { } nodePointer &&
            diagnostics.Any(diagnostic =>
                diagnostic.Code is GraphBodyReferenceValidator.VariableUnknown or GraphBodyReferenceValidator.VariableScopeInvisible &&
                StringComparer.Ordinal.Equals(diagnostic.Location?.ReferenceKey, inputKey) &&
                diagnostic.Location?.JsonPointer?.StartsWith($"{nodePointer}/inputs/", StringComparison.Ordinal) == true);
        foreach (var finding in stepWrites.Findings)
        {
            var nodeId = finding.Path.Split('/')[0];
            var (code, severity) = finding.Type switch
            {
                StepVariableWriteRules.VariableReference => (StepVariableReferenceCode, ActivityDiagnosticSeverity.Error),
                StepVariableWriteRules.RefusedScriptWrite => (StepScriptWriteCode, ActivityDiagnosticSeverity.Error),
                StepVariableWriteRules.StepWriteOverlapsCapture => (StepWriteOverlapsCaptureCode, ActivityDiagnosticSeverity.Warning),
                StepVariableWriteRules.ComputedScriptWrite => (StepScriptComputedWriteCode, ActivityDiagnosticSeverity.Warning),
                // Workflow-state findings (VF-STATE-*) are out of this check's scope (spec 1241): a workflow that places
                // the body refuses them (ActivityTemplatePlacer, VF-STATE-002).
                _ => (null, ActivityDiagnosticSeverity.Warning)
            };
            if (code is null || IsReportedByBodyReferences(finding, nodeId))
                continue;
            diagnostics.Add(new ActivityDiagnostic(
                code,
                severity,
                finding.Message,
                subject,
                new ActivityDiagnosticLocation(Key, pointers.GetValueOrDefault(nodeId)),
                Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["validationType"] = finding.Type,
                    ["validationPath"] = finding.Path
                }));
        }

        if (writeOrderAnalyzer is null)
            return;

        // Spec 1244 FR-007: a body Set is a writer, as in a workflow.
        var result = writeOrderAnalyzer.Analyze(root, activityStructureService, includeIntrinsics: true, stepWrites.Facts, cancellationToken);
        foreach (var finding in result.UnorderedWrites)
        {
            diagnostics.Add(Warning(
                UnorderedWriteCode,
                finding.Message,
                subject,
                pointers.GetValueOrDefault(finding.WriterNodeIds[0]),
                "ValueFlow/ConcurrentWrite",
                finding.ScopeId == "workflow" ? $"$workflow/variables/{finding.ReferenceKey}" : $"{finding.ScopeId}/variables/{finding.ReferenceKey}"));
        }

        foreach (var duplicate in result.DuplicateCaptureTargets)
        {
            diagnostics.Add(Warning(
                DuplicateCaptureTargetCode,
                duplicate.Message,
                subject,
                pointers.GetValueOrDefault(duplicate.NodeId),
                "ValueFlow/DuplicateCaptureTarget",
                $"{duplicate.NodeId}/outputs/{duplicate.OutputKeys[^1]}"));
        }
    }

    // Spec 1241 FR-009: the step-write checks a graph body shares with a workflow draft. GraphActivitiesDesignFeature
    // composes the provider with the shell's scope factory, where DataSelectionAnalyzerCompositionCheck guarantees one
    // analyzer; only a provider built directly without one checks captures only.
    private async ValueTask<StepVariableWriteAnalysis> AnalyzeStepWritesAsync(ActivityGraphManifest graph, ActivityNode root, CancellationToken cancellationToken)
    {
        if (scopeFactory is null)
            return StepVariableWriteAnalysis.None;

        await using var scope = scopeFactory.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IStepVariableWriteAnalyzer>() is not { } analyzer)
            return StepVariableWriteAnalysis.None;

        var variables = graph.Variables
            .Select(x => new VariableDefinition(x.ReferenceKey, x.Name, x.Type, x.StorageDriverKey,
                x.InitialValue is null ? null : new ArgumentValue(x.InitialValue.Value, x.InitialValue.Syntax)))
            .ToArray();
        return await analyzer.AnalyzeAsync(root, variables, cancellationToken);
    }

    private static ActivityDiagnostic Warning(
        string code,
        string message,
        ActivityDiagnosticSubject subject,
        string? jsonPointer,
        string validationType,
        string validationPath) => new(
        code,
        ActivityDiagnosticSeverity.Warning,
        message,
        subject,
        new ActivityDiagnosticLocation(Key, jsonPointer),
        Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["validationType"] = validationType,
            ["validationPath"] = validationPath
        });

    private static ActivityDiagnostic Diagnostic(
        string code,
        string message,
        ActivityDiagnosticSubject subject,
        string? jsonPointer = null,
        string? referenceKey = null,
        IReadOnlyDictionary<string, string>? metadata = null) => new(
        code,
        ActivityDiagnosticSeverity.Error,
        message,
        subject,
        new ActivityDiagnosticLocation(Key, jsonPointer, referenceKey),
        Metadata: metadata ?? new Dictionary<string, string>());

    private static string EscapePointer(string segment) => segment.Replace("~", "~0").Replace("/", "~1");

    private sealed record GraphNode(
        string NodeId,
        string ActivityVersionId,
        string JsonPointer,
        long Depth,
        JsonElement Element,
        ActivityNode Activity,
        string? ParentOccurrenceId,
        string ChildSlotName,
        int ChildIndex,
        IReadOnlyList<ActivityContractMemberUsage> MemberUsage)
    {
        public bool IsSetOutput => Activity.Intrinsic?.Kind == AuthoredWorkflowIntrinsicKind.SetOutput;
        public bool IsSetVariable => Activity.Intrinsic?.Kind == AuthoredWorkflowIntrinsicKind.Set;
        public bool IsIdentityIntrinsic => Activity.Intrinsic?.Kind is AuthoredWorkflowIntrinsicKind.SetCorrelationId or AuthoredWorkflowIntrinsicKind.SetInstanceName;
        public bool IsLocalIntrinsic => IsSetOutput || IsSetVariable || IsIdentityIntrinsic;
    }
    private sealed record NodeCandidate(JsonElement Element, string JsonPointer);
}
