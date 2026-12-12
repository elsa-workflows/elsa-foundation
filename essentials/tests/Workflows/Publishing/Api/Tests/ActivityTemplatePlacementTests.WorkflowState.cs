using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class ActivityTemplatePlacementTests
{
    [Fact]
    public async Task Known_native_type_cannot_hide_its_independent_capability_in_a_false_contract_pin()
    {
        var node = await new WorkflowExecutableCompilerTests().NativeStateScriptNodeAsync();
        var original = node.ActivityContract!;
        var contract = new Elsa.Activities.Runtime.Core.Models.ActivityContract(original.ActivityTypeKey, original.ContractVersion,
            original.DescriptorKind, original.DescriptorPayload, original.Inputs.Values, original.Result, original.Outcomes, original.Activation,
            original.SideEffectProfile, original.SupportsBackgroundExecution, original.AccessesUndeclaredVariables, accessesWorkflowState: false);
        var hidden = new ExecutableNode(node.ExecutableNodeId, node.AuthoredActivityId, node.ActivityType, node.ActivityTypeVersion,
            node.Descriptor, node.InputBindings, node.OutputCaptures, node.Metadata, activityContract: contract);
        var (placer, request) = ClosedScopeGraph("open", computeRoot: hidden, registry: WorkflowExecutableCompilerTests.StateScriptTypes());
        await RefusesState(placer, request);
    }

    [Theory]
    [InlineData("[]", true)]
    [InlineData("[{\"referenceKey\":\"script\",\"value\":{\"expressionType\":\"Input\",\"value\":{\"referenceKey\":\"amount\"}}}]", true)]
    [InlineData("[{\"referenceKey\":\"script\",\"value\":{\"expressionType\":\"Literal\",\"value\":\"function {\"}}]", true)]
    [InlineData("[{\"referenceKey\":\"script\",\"value\":{\"expressionType\":\"Literal\",\"value\":\"return 1;\"}}]", false)]
    public async Task Unknown_occurrence_body_cannot_retain_a_read_only_template_pin(string inputs, bool analyzer)
    {
        var node = await new WorkflowExecutableCompilerTests().EngineStateScriptNodeAsync();
        Assert.Equal("false", node.Metadata["accessesWorkflowState"]);
        var (placer, request) = ClosedScopeGraph("closed", includeGraphContract: true, computeRoot: node, computeInputs: inputs,
            readResolver: analyzer ? WorkflowExecutableCompilerTests.StateReadResolver() : null,
            registry: WorkflowExecutableCompilerTests.StateScriptTypes());
        await RefusesState(placer, request);
    }

    // #5686: an input expression has no workflow-state capability, so a runtime key cannot reach it.
    [Theory]
    [InlineData("const parts = ['a', 'b']; const index = 1; return parts[index];")]
    [InlineData("const copy = { a: 1, b: 2 }; const key = 'a'; delete copy[key]; return copy.b;")]
    public async Task Nested_occurrence_input_expressions_with_runtime_keys_are_placed(string source)
    {
        var inputs = System.Text.Json.JsonSerializer.Serialize(new[] { new { referenceKey = "total", value = new { expressionType = "JavaScript", value = source } } });
        var (placer, request) = ClosedScopeGraph("closed", formatInputs: inputs, readResolver: WorkflowExecutableCompilerTests.StateReadResolver());
        await placer.PlaceAsync(request);
    }

    [Theory]
    [InlineData("workflowState.setCorrelationId('new')")]
    [InlineData("workflowState.getOutput('x')")]
    [InlineData("workflowState['getOutput']('x')")]
    public async Task Nested_occurrence_input_expressions_refuse_state_access_without_variable_reads(string source)
    {
        var inputs = System.Text.Json.JsonSerializer.Serialize(new[] { new { referenceKey = "total", value = new { expressionType = "JavaScript", value = source } } });
        var (placer, request) = ClosedScopeGraph("closed", formatInputs: inputs, readResolver: WorkflowExecutableCompilerTests.StateReadResolver());
        await RefusesState(placer, request);
    }

    [Fact]
    public async Task Native_occurrence_keeps_literal_script_validation_in_addition_to_its_declaration()
    {
        var node = await new WorkflowExecutableCompilerTests().NativeStateScriptNodeAsync();
        var (placer, request) = ClosedScopeGraph("open", computeRoot: node,
            computeInputs: """[{"referenceKey":"script","value":{"expressionType":"Literal","value":"workflowState.setCorrelationId(42);"}}]""",
            readResolver: WorkflowExecutableCompilerTests.StateReadResolver(), registry: WorkflowExecutableCompilerTests.StateScriptTypes());
        await RefusesState(placer, request, "VF-STATE-001");
    }

    [Fact]
    public async Task Open_structural_template_cannot_bypass_state_placement_refusal()
    {
        var node = await new WorkflowExecutableCompilerTests().NativeStateScriptNodeAsync();
        var structure = new ExecutableActivityStructure("elsa.sequence.structure", "1.0.0", Json("""{"activities":[],"variables":[]}"""));
        var structural = new ExecutableNode(node.ExecutableNodeId, node.AuthoredActivityId, node.ActivityType, node.ActivityTypeVersion,
            node.Descriptor, node.InputBindings, node.OutputCaptures, node.Metadata, structure: structure, activityContract: node.ActivityContract);
        var template = Template("structural", "structural-hash", structural);
        var publication = Publication("structural-definition", "structural-version", "structural-type", template);
        var reference = Reference(publication, ExecutableLayoutSidecar.Empty);
        var placer = CreatePlacer(new PublicationStore([publication]), new TemplateReader([template]), new SourceReader([reference]), new Sha256ActivityPlacementHasher());
        await RefusesState(placer, new(publication, template, reference, ActivityInvocationOrigin.Empty, publication.ActivityTypeKey,
            node.InputBindings, node.OutputCaptures));
    }

    [Fact]
    public async Task Closed_ancestor_remains_closed_through_an_open_intermediate_template()
    {
        var node = await new WorkflowExecutableCompilerTests().NativeStateScriptNodeAsync();
        var leaf = Template("leaf-state", "leaf-state-hash", node);
        var middle = Template("middle", "middle-hash", Node("middle-root"),
            [new("leaf-def", "leaf-version", "1.0.0", leaf.TemplateId, leaf.TemplateHash, "leaf", ActivityInvocationOrigin.Empty)]);
        var closedRoot = new ExecutableNode("closed", "closed", "elsa.graph-activity", "1", new("elsa.graph-activity", "1",
            Json("""{"entryOccurrenceId":"middle","scopeModel":"closed","variables":[]}""")),
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>(), new Dictionary<string, string>());
        var outer = Template("outer", "outer-hash", closedRoot,
            [new("middle-def", "middle-version", "1.0.0", middle.TemplateId, middle.TemplateHash, "middle", ActivityInvocationOrigin.Empty)]);
        var publications = new[] { Publication("outer-def", "outer-version", "outer-type", outer),
            Publication("middle-def", "middle-version", "middle-type", middle), Publication("leaf-def", "leaf-version", "leaf-type", leaf) };
        var references = publications.Select(item => Reference(item, ExecutableLayoutSidecar.Empty)).ToArray();
        var placer = CreatePlacer(new PublicationStore(publications), new TemplateReader([outer, middle, leaf]), new SourceReader(references), new Sha256ActivityPlacementHasher());
        await RefusesState(placer, new(publications[0], outer, references[0], ActivityInvocationOrigin.Empty, "outer-type",
            new Dictionary<string, RuntimeInputBinding>(), new Dictionary<string, RuntimeOutputCapture>()));
    }

    // Spec 1234 FR-011 as amended (#6468): a closed graph's leaf body that may reach workflow state only indirectly is
    // placed, and pinned as such for the run-time check.
    [Theory]
    [InlineData("var payload = {}; var key = 'a'; payload[key] = 1; return payload;")]
    [InlineData("var payload = { a: 1 }; var key = 'a'; return payload[key];")]
    [InlineData("var payload = { a: 1 }; var key = 'a'; delete payload[key]; return payload;")]
    [InlineData("var payload = {}; return payload.constructor === Array;")]
    [InlineData("var payload = {}; return payload['constructor'].name;")]
    [InlineData("var make = Object; return make.keys({ a: 1 });")]
    [InlineData("var box = new Array(Object); return box[0].keys({ a: 1 });")]
    [InlineData("var payload = { a: 1 }; return payload[`a`];")]
    [InlineData("var payload = { a: 1 }; return Object.keys(payload).map(function (key) { return payload[key]; });")]
    [InlineData("var Reflect = {}; var key = 'a'; return Reflect[key];")]
    [InlineData("var payload = { a: 1 }; var key = 'a'; const { [key]: value } = payload; return value;")]
    [InlineData("const { constructor: make } = {}; return make === Array;")]
    public async Task Closed_graph_places_a_script_body_whose_state_access_is_only_indirect(string script)
    {
        var (placer, request) = await ClosedGraphWithScript(script);

        var placed = await placer.PlaceAsync(request);

        var body = placed.Root.DescendantsAndSelf().Single(node => node.Metadata.ContainsKey("workflowStateEffects"));
        Assert.Equal("true", body.Metadata["accessesWorkflowState"]);
        Assert.Contains("\"conservative\":true", body.Metadata["workflowStateEffects"], StringComparison.Ordinal);
        Assert.Contains("\"indirectOnly\":true", body.Metadata["workflowStateEffects"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closed_graph_places_a_read_only_script_body_without_the_indirect_pin()
    {
        var (placer, request) = await ClosedGraphWithScript("return 1;");

        var placed = await placer.PlaceAsync(request);

        var body = placed.Root.DescendantsAndSelf().Single(node => node.Metadata.ContainsKey("workflowStateEffects"));
        Assert.Equal("false", body.Metadata["accessesWorkflowState"]);
        Assert.DoesNotContain("indirectOnly", body.Metadata["workflowStateEffects"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("return eval('1');")]
    [InlineData("return Function('return 1')();")]
    [InlineData("return new Function('return 1')();")]
    [InlineData("return globalThis.total;")]
    [InlineData("return this;")]
    [InlineData("return Reflect.ownKeys({});")]
    [InlineData("var reflect = Reflect; return 1;")]
    [InlineData("return Object.getOwnPropertyDescriptor({}, 'a');")]
    [InlineData("return Object['getOwnPropertyDescriptors']({});")]
    [InlineData("const { getOwnPropertyDescriptor: read } = Object; return read({}, 'a');")]
    [InlineData("var getOwnPropertyDescriptors; ({ getOwnPropertyDescriptors } = Object); return 1;")]
    [InlineData("const { ['getOwnPropertyDescriptor']: read } = Object; return read({}, 'a');")]
    [InlineData("const { [`getOwnPropertyDescriptors`]: read } = Object; return read({});")]
    [InlineData("return Object[`getOwnPropertyDescriptor`]({}, 'a');")]
    [InlineData("var key = 'a'; var box = new Array(Reflect); var payload = {}; payload[key] = 1; return box[0].ownKeys(payload);")]
    [InlineData("const { constructor: make } = {}; const { getOwnPropertyDescriptor: read } = make; return read({}, 'a');")]
    [InlineData("return ({ Reflect }).Reflect;")]
    [InlineData("return Object?.getOwnPropertyDescriptor({}, 'a');")]
    [InlineData("return Reflect?.ownKeys({});")]
    // A `with` block resolves a bare name on its object, so the name of a descriptor reader would go unseen.
    [InlineData("with (Object) { return getOwnPropertyDescriptor({ a: 1 }, 'a').value; }")]
    [InlineData("return workflowState.getCorrelationId();")]
    [InlineData("var state = workflowState; return 1;")]
    [InlineData("var key = 'getCorrelationId'; return workflowState[key]();")]
    // One direct form beside an indirect one keeps the refusal.
    [InlineData("var payload = {}; var key = 'a'; payload[key] = eval('1'); return payload;")]
    [InlineData("var payload = {}; var key = 'a'; payload[key] = workflowState.getOutput('a'); return payload;")]
    public async Task Closed_graph_refuses_a_script_body_that_names_the_capability_or_runs_text_as_code(string script)
    {
        var (placer, request) = await ClosedGraphWithScript(script);
        await RefusesState(placer, request);
    }

    // #6477: the refusal names the step that holds the script and the reusable activity that step is in.
    [Fact]
    public async Task Closed_graph_refusal_names_the_step_and_the_reusable_activity_that_holds_the_script()
    {
        var (placer, request) = await ClosedGraphWithScript("return Reflect.ownKeys({});");

        var error = await Assert.ThrowsAsync<ActivityDataSelectionRejectedException>(() => placer.PlaceAsync(request).AsTask());

        var finding = Assert.Single(error.Findings);
        Assert.Equal(("VF-STATE-002", "compute/variables"), (finding.Type, finding.Path));
        Assert.StartsWith("Step 'compute' of reusable activity 'definition-graph' cannot use", finding.Message, StringComparison.Ordinal);
    }

    // The step is not a node of the workflow that uses the activity, so the path names the node that uses it.
    [Fact]
    public async Task Closed_graph_refusal_is_located_at_the_workflow_node_that_uses_the_reusable_activity()
    {
        var (placer, request) = await ClosedGraphWithScript("return Reflect.ownKeys({});");
        var used = request with
        {
            InvocationOrigin = new ActivityInvocationOrigin([
                new(ActivityInvocationOriginSegmentKind.WorkflowRoot, "workflow-version"),
                new(ActivityInvocationOriginSegmentKind.AuthoredNode, "use-graph"),
                new(ActivityInvocationOriginSegmentKind.TemplateBoundary, "version-graph")])
        };

        var error = await Assert.ThrowsAsync<ActivityDataSelectionRejectedException>(() => placer.PlaceAsync(used).AsTask());

        var finding = Assert.Single(error.Findings);
        Assert.Equal(("VF-STATE-002", "use-graph/variables"), (finding.Type, finding.Path));
        Assert.StartsWith("Step 'compute' of reusable activity 'definition-graph' cannot use", finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Closed_graph_refuses_a_native_state_declaration_beside_an_indirect_script()
    {
        var node = await new WorkflowExecutableCompilerTests().NativeStateScriptNodeAsync();
        var (placer, request) = ClosedScopeGraph("closed", includeGraphContract: true, computeRoot: node,
            computeInputs: ScriptInput("var payload = {}; var key = 'a'; payload[key] = 1; return payload;"),
            readResolver: WorkflowExecutableCompilerTests.StateReadResolver(), registry: WorkflowExecutableCompilerTests.StateScriptTypes());
        await RefusesState(placer, request);
    }

    private static async Task<(ActivityTemplatePlacer Placer, ActivityTemplatePlacementRequest Request)> ClosedGraphWithScript(string script)
    {
        var node = await new WorkflowExecutableCompilerTests().EngineStateScriptNodeAsync();
        return ClosedScopeGraph("closed", includeGraphContract: true, computeRoot: node, computeInputs: ScriptInput(script),
            readResolver: WorkflowExecutableCompilerTests.StateReadResolver(), registry: WorkflowExecutableCompilerTests.StateScriptTypes());
    }

    private static string ScriptInput(string script) => System.Text.Json.JsonSerializer.Serialize(
        new[] { new { referenceKey = "script", value = new { expressionType = "Literal", value = script } } });

    private static async Task RefusesState(ActivityTemplatePlacer placer, ActivityTemplatePlacementRequest request, string code = "VF-STATE-002")
    {
        var error = await Assert.ThrowsAsync<ActivityDataSelectionRejectedException>(() => placer.PlaceAsync(request).AsTask());
        Assert.Contains(error.Findings, finding => finding.Type == code);
    }
}
