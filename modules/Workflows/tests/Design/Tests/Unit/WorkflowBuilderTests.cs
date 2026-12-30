using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.If.Models;
using Elsa.Activities.Sequence;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using IfActivity = Elsa.Activities.If.Activities.If;

namespace Elsa.Workflows.Design.Tests.Unit;

public sealed class WorkflowBuilderTests
{
    [Fact]
    public void Sequence_preserves_call_order_and_two_compilations_are_equal()
    {
        var first = new TestWorkflow().Compile();
        var second = new TestWorkflow().Compile();

        Assert.Equal(["write-1", "write-2", "intrinsic-3", "intrinsic-4"], Children(first).Select(node => node.NodeId));
        Assert.Equal(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
    }

    [Fact]
    public void Request_properties_are_the_workflow_inputs()
    {
        var inputs = new OrderWorkflow().Compile().Inputs;

        Assert.Equal(
            [("order-id", "OrderId", "String", true), ("quantity", "Quantity", "Int32", true), ("coupon-code", "CouponCode", "String", false)],
            inputs.Select(input => (input.Name, input.DisplayName, input.Type.Alias, input.IsRequired)));
        Assert.Equal(
            new Dictionary<string, object?> { ["order-id"] = "A-1", ["quantity"] = 2, ["coupon-code"] = null },
            WorkflowRequestInputs.Read(new OrderRequest("A-1", 2, null)));
    }

    private sealed record OrderRequest(string OrderId, int Quantity, string? CouponCode);

    private sealed class OrderWorkflow : WorkflowDefinition<OrderRequest, string>
    {
        protected override void Build(IWorkflowBuilder<OrderRequest, string> workflow) => workflow.Return(workflow.From(order => order.OrderId));
    }

    [Fact]
    public void Arguments_distinguish_source_literal_null_default_and_omitted()
    {
        var state = new ArgumentWorkflow().Compile();
        var node = Assert.Single(Children(state));
        var inputs = node.Inputs.ToDictionary(input => input.ReferenceKey);

        Assert.Equal("WorkflowRequest", inputs["source"].Value.ExpressionType);
        Assert.Equal("Literal", inputs["literal"].Value.ExpressionType);
        Assert.Equal("Literal", inputs["null"].Value.ExpressionType);
        Assert.Null(inputs["null"].Value.Value);
        Assert.Equal("Default", inputs["default"].Value.ExpressionType);
        Assert.DoesNotContain("omitted", inputs.Keys);
    }

    [Fact]
    public void A_request_property_is_read_whole_and_a_nested_one_by_its_json_path()
    {
        var node = Assert.Single(Children(new RequestReadWorkflow().Compile()));
        var inputs = node.Inputs.ToDictionary(input => input.ReferenceKey, input => input.Value);

        Assert.Equal("WorkflowRequest", inputs["direct"].ExpressionType);
        Assert.Equal("""{"memberKey":"is-enabled"}""", inputs["direct"].Value!.Value.GetRawText());
        Assert.Equal("WorkflowRequestMember", inputs["nested"].ExpressionType);
        Assert.Equal("""{"memberKey":"details","memberPath":["isEnabled"]}""", inputs["nested"].Value!.Value.GetRawText());
        Assert.Equal("""{"memberKey":"details","memberPath":["renamed"]}""", inputs["renamed"].Value!.Value.GetRawText());
    }

    [Fact]
    public void An_expression_refuses_a_nested_request_property_as_an_argument()
    {
        var exception = Assert.Throws<ArgumentException>(() => new NestedArgumentWorkflow().Compile());

        Assert.Contains("Pass the whole 'details'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_expression_refuses_a_secret_as_an_argument()
    {
        var exception = Assert.Throws<ArgumentException>(() => new SecretArgumentWorkflow().Compile());

        Assert.Contains("cannot take a secret", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Return_refuses_a_value_of_another_type()
    {
        var exception = Assert.Throws<ArgumentException>(() => new WrongReturnWorkflow().Compile());

        Assert.Contains("returns 'System.String', not 'System.Int32'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_workflow_that_never_returns_its_result_is_refused()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new ForgottenReturnWorkflow().Compile());

        Assert.Contains("never returns one", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_workflow_without_a_result_refuses_to_return_one()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new UnexpectedReturnWorkflow().Compile());

        Assert.Contains("The workflow has no result", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Static_and_captured_reads_are_not_request_members(bool staticMember)
    {
        var workflow = new InvalidRequestReadWorkflow(staticMember);

        var exception = Assert.Throws<ArgumentException>(() => workflow.Compile());

        Assert.Contains("Select a property of the request", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(PublicInput), "payload-custom", "member_name")]
    [InlineData(typeof(ImplicitInput), "Payload", "member_name")]
    [InlineData(typeof(InheritedInput), "payload-custom", "member_name")]
    [InlineData(typeof(PlainInput), "payload-custom", "name")]
    public void Literal_arguments_use_the_declared_input_member(Type activityType, string inputKey, string wireName)
    {
        var workflow = (ICodeFirstWorkflow)Activator.CreateInstance(
            typeof(MemberLiteralWorkflow<>).MakeGenericType(activityType), inputKey)!;

        var nodes = Children(workflow.Compile()).ToArray();

        Assert.Equal(["direct", "from"], nodes.Select(node => node.NodeId));
        foreach (var node in nodes)
        {
            var input = Assert.Single(node.Inputs);
            Assert.Equal(inputKey, input.ReferenceKey);
            Assert.Equal("Literal", input.Value.ExpressionType);
            var member = Assert.Single(input.Value.Value!.Value.EnumerateObject());
            Assert.Equal(wireName, member.Name);
            Assert.Equal("sample", member.Value.GetString());
        }
    }

    [Fact]
    public void Call_handle_separates_the_result_from_its_named_outputs()
    {
        var definition = new HandleWorkflow();
        definition.Compile();

        Assert.Equal(("probe", "$result"), (definition.Call!.Result.ProducerNodeId, definition.Call.Result.ProjectionKey));
        Assert.Equal("length", definition.Length!.ProjectionKey);
    }

    [Fact]
    public void Compiled_authored_state_contains_no_builder_carriers_or_callbacks()
    {
        var state = new ArgumentWorkflow().Compile();

        var json = JsonSerializer.Serialize(state);

        Assert.DoesNotContain(nameof(ActivityArgument), json, StringComparison.Ordinal);
        Assert.DoesNotContain("WorkflowValue", json, StringComparison.Ordinal);
        Assert.DoesNotContain("System.Action", json, StringComparison.Ordinal);
        Assert.Contains("WorkflowRequest", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Structured_conditionals_lower_lexical_regions_and_derive_connections_deterministically()
    {
        var definition = new StructuredWorkflow();

        var state = definition.Compile();

        var root = Children(state).ToArray();
        Assert.Equal(["before", "decision", "after"], root.Select(node => node.NodeId));

        var decision = root[1];
        Assert.Equal("Condition", Assert.Single(decision.Inputs).ReferenceKey);
        var conditional = decision.Structure!.Payload.Deserialize<IfAuthoredStructure>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("decision-then", conditional.Then!.NodeId);
        Assert.All([state.RootActivity!, conditional.Then, conditional.Else!],
            sequence => Assert.Equal(WorkflowBuilderTestExtensions.SequenceVersionId, sequence.ActivityVersionId));
        Assert.Equal("decision-else", conditional.Else!.NodeId);

        var thenChildren = Children(conditional.Then).ToArray();
        Assert.Equal(["then-first", "then-second", "intrinsic-5"], thenChildren.Select(node => node.NodeId));
        Assert.Equal(definition.ThenVariable!.Value.DeclaringScopeId, definition.ThenFirst!.Result.ProducerScopeId);
        Assert.Equal(definition.ThenFirst.Result.ProducerScopeId, definition.ThenSecond!.Result.ProducerScopeId);
        var priorResult = Assert.Single(thenChildren[1].Inputs);
        var priorResultBinding = Assert.IsType<JsonElement>(priorResult.Value.Value);
        Assert.Equal("then-first", priorResultBinding.GetProperty("producerNodeId").GetString());
        Assert.Equal(definition.ThenFirst.Result.ProducerScopeId, priorResultBinding.GetProperty("producerScopeId").GetString());
        Assert.Single(conditional.Then.Structure!.Payload.GetProperty("variables").EnumerateArray());
        Assert.Empty(state.Variables);
        Assert.Equal(JsonSerializer.Serialize(state), JsonSerializer.Serialize(new StructuredWorkflow().Compile()));
    }

    [Theory]
    [InlineData(false, false, "VF-AUTH-003")]
    [InlineData(false, true, "VF-AUTH-003")]
    [InlineData(true, true, "VF-AUTH-004")]
    public void Lexical_values_cannot_escape_to_a_sibling_or_parent_scope(bool resultSource, bool fromParent, string diagnostic)
    {
        var definition = new InvalidLexicalWorkflow(resultSource, fromParent);

        var exception = Assert.Throws<InvalidOperationException>(() => definition.Compile());

        Assert.Contains(diagnostic, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Branch_variables_lower_to_their_authored_declaring_nodes()
    {
        var state = new ScopedVariableWorkflow().Compile();
        var outer = Assert.Single(Children(state)).Structure!.Payload.Deserialize<IfAuthoredStructure>(JsonBaseline.Options)!;
        var nested = Assert.Single(Children(outer.Then!)).Structure!.Payload.Deserialize<IfAuthoredStructure>(JsonBaseline.Options)!;
        var nestedChildren = Children(nested.Then!);
        var nestedReads = nestedChildren.Single(child => child.NodeId == "nested-reads");
        var siblingRead = Assert.Single(Children(outer.Else!));

        var services = new ServiceCollection();
        new ActivitiesSequenceFeature().ConfigureServices(services);
        new ActivitiesControlFlowFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var structures = new DefaultActivityStructureService(provider.GetServices<IActivityStructureHandler>());
        var visibility = new ScopedVariableResolver(structures).Resolve(state.Variables, state.RootActivity, ScopedVariablePicker.DefaultMaxDepth);

        AssertRead(nestedReads, "outer", "outer-local-region");
        AssertRead(nestedReads, "nested", "nested-decision-then");
        AssertRead(nestedReads, "root", VariableReference.WorkflowScopeId);
        AssertRead(siblingRead, "sibling", "other-local-region");

        var writes = nestedChildren.Where(child => child.Intrinsic is not null).ToArray();
        Assert.Equal(
            [
                (AuthoredWorkflowIntrinsicKind.Set, new VariableReference("memo", "outer-local-region")),
                (AuthoredWorkflowIntrinsicKind.Set, new VariableReference("memo", "nested-decision-then"))
            ],
            writes.Select(node => (node.Intrinsic!.Kind, node.Intrinsic.Variable!)));
        Assert.All(writes, node => Assert.True(visibility.IsReferenceVisible(node.NodeId, node.Intrinsic!.Variable!)));

        void AssertRead(ActivityNode consumer, string inputKey, string scopeId)
        {
            var input = consumer.Inputs.Single(argument => argument.ReferenceKey == inputKey);
            Assert.Equal("Variable", input.Value.ExpressionType);
            Assert.True(VariableReference.TryParse(input.Value.Value, out var reference));
            Assert.Equal(new VariableReference("memo", scopeId), reference);
            Assert.True(visibility.IsReferenceVisible(consumer.NodeId, reference!));
        }
    }

    [Fact]
    public void Local_variables_cannot_use_the_workflow_scope_sentinel_as_their_declaring_node()
    {
        var workflow = new ScopedVariableWorkflow(VariableReference.WorkflowScopeId);

        var exception = Assert.Throws<InvalidOperationException>(() => workflow.Compile());

        Assert.Contains("reserved for workflow variables", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Variables_and_value_operations_lower_to_typed_graph_visible_intrinsics()
    {
        var state = new IntrinsicWorkflow().Compile();
        var children = Children(state).ToArray();

        Assert.Equal(
            [
                AuthoredWorkflowIntrinsicKind.Set,
                AuthoredWorkflowIntrinsicKind.SetOutput,
                AuthoredWorkflowIntrinsicKind.Finish
            ],
            children.Select(node => node.Intrinsic!.Kind));

        var write = children[0];
        Assert.Equal(new VariableReference("items", VariableReference.WorkflowScopeId), write.Intrinsic!.Variable);
        Assert.Equal("String", write.Intrinsic.ValueType!.Alias);
        Assert.Equal(CollectionKind.List, write.Intrinsic.ValueType.CollectionKind);
        Assert.Equal("value", Assert.Single(write.Inputs).ReferenceKey);

        Assert.Equal("String", children[1].Intrinsic!.ValueType!.Alias);
        Assert.Equal(["name", "value"], children[1].Inputs.Select(input => input.ReferenceKey).Order(StringComparer.Ordinal));
        var result = Assert.Single(state.Outputs);
        Assert.Equal("result", result.Name);
        Assert.Equal("String", result.Type.Alias);
        var json = JsonSerializer.Serialize(state);
        Assert.DoesNotContain("ActivityArgument", json, StringComparison.Ordinal);
        var roundTripped = JsonSerializer.Deserialize<WorkflowDefinitionState>(json)!;
        Assert.Equal(
            children.Select(node => node.Intrinsic!.Kind),
            Children(roundTripped).Select(node => node.Intrinsic!.Kind));
    }

    [Fact]
    public void Workflow_effects_lower_to_graph_visible_intrinsics_with_static_targets()
    {
        var children = Children(new WorkflowEffectsWorkflow().Compile()).ToArray();

        Assert.Equal(
            [
                AuthoredWorkflowIntrinsicKind.SetCorrelationId,
                AuthoredWorkflowIntrinsicKind.SetInstanceName,
                AuthoredWorkflowIntrinsicKind.SetOutput,
                AuthoredWorkflowIntrinsicKind.Finish
            ],
            children.Select(node => node.Intrinsic!.Kind));
        Assert.Equal("value", Assert.Single(children[0].Inputs).ReferenceKey);
        Assert.Equal(["name", "value"], children[2].Inputs.Select(input => input.ReferenceKey).Order(StringComparer.Ordinal));
        var outputName = Assert.IsType<JsonElement>(children[2].Inputs.Single(input => input.ReferenceKey == "name").Value.Value);
        Assert.Equal("result", outputName.GetString());
        var outcome = Assert.IsType<JsonElement>(Assert.Single(children[3].Inputs).Value.Value);
        Assert.Equal("Aborted", outcome.GetString());
        Assert.All(children, child => Assert.StartsWith("elsa.intrinsic.", child.ActivityVersionId, StringComparison.Ordinal));
    }

    private static IReadOnlyCollection<ActivityNode> Children(WorkflowDefinitionState state) =>
        state.RootActivity!.Structure!.Payload.GetProperty("activities").Deserialize<ActivityNode[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private static IReadOnlyCollection<ActivityNode> Children(ActivityNode node) =>
        node.Structure!.Payload.GetProperty("activities").Deserialize<ActivityNode[]>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private sealed record Request(string Message);
    private sealed record Result(string Message);
    private sealed class Write;
    private sealed class Probe;

    private sealed class TestWorkflow : WorkflowDefinition<Request, Result>
    {
        protected override void Build(IWorkflowBuilder<Request, Result> workflow)
        {
            workflow.Add<Write, string>("test/write@1", nodeId: "write-1");
            workflow.Add<Write, string>("test/write@1", nodeId: "write-2");
            workflow.Return(workflow.Value(new Result("done")));
        }
    }

    private sealed class ArgumentWorkflow : WorkflowDefinition<Request>
    {
        protected override void Build(IWorkflowBuilder<Request> workflow)
        {
            var source = workflow.From(request => request.Message);
            workflow.Add<Write, string>("test/write@1", inputs => inputs
                .From("source", source)
                .Set("literal", ActivityArgument.Value("hello"))
                .Set("null", ActivityArgument.Null<string>())
                .Set("default", ActivityArgument.Default<string>())
                .Set<string>("omitted", default), nodeId: "write");
        }
    }

    private sealed record RequestFields(bool IsEnabled, RequestDetails Details)
    {
        public static bool StaticFlag => true;
    }

    private sealed record RequestDetails(bool IsEnabled, [property: JsonPropertyName("renamed")] bool Other = false);

    private sealed class RequestReadWorkflow : WorkflowDefinition<RequestFields>
    {
        protected override void Build(IWorkflowBuilder<RequestFields> workflow) =>
            workflow.Add<Probe, string>("test/probe@1", inputs => inputs
                .From("direct", workflow.From(request => request.IsEnabled))
                .From("nested", workflow.From(request => request.Details.IsEnabled))
                .From("renamed", workflow.From(request => request.Details.Other)));
    }

    private sealed class NestedArgumentWorkflow : WorkflowDefinition<RequestFields, bool>
    {
        protected override void Build(IWorkflowBuilder<RequestFields, bool> workflow) =>
            workflow.Return(workflow.Expression<bool>("JavaScript", "args.enabled", ("enabled", workflow.From(request => request.Details.IsEnabled))));
    }

    private sealed class SecretArgumentWorkflow : WorkflowDefinition<RequestFields, string>
    {
        protected override void Build(IWorkflowBuilder<RequestFields, string> workflow) =>
            workflow.Return(workflow.Expression<string>("JavaScript", "args.key", ("key", workflow.Secret("shop-api-key"))));
    }

    private sealed class WrongReturnWorkflow : WorkflowDefinition<RequestFields, string>
    {
        protected override void Build(IWorkflowBuilder<RequestFields, string> workflow) => workflow.Return(workflow.Value(1));
    }

    private sealed class ForgottenReturnWorkflow : WorkflowDefinition<Request, string>
    {
        protected override void Build(IWorkflowBuilder<Request, string> workflow) => workflow.SetInstanceName(workflow.Value("no result"));
    }

    private sealed class UnexpectedReturnWorkflow : WorkflowDefinition<Request>
    {
        protected override void Build(IWorkflowBuilder<Request> workflow) => workflow.Return(workflow.Value("unexpected"));
    }

    private sealed class InvalidRequestReadWorkflow(bool staticMember) : WorkflowDefinition<RequestFields>
    {
        protected override void Build(IWorkflowBuilder<RequestFields> workflow)
        {
            var captured = new RequestDetails(true);
            if (staticMember)
                workflow.From(_ => RequestFields.StaticFlag);
            else
                workflow.From(_ => captured.IsEnabled);
        }
    }

    private sealed class HandleWorkflow : WorkflowDefinition<Request>
    {
        public ActivityCall<string>? Call { get; private set; }
        public ActivityResultSource<int>? Length { get; private set; }

        protected override void Build(IWorkflowBuilder<Request> workflow)
        {
            Call = workflow.Add<Write, string>("test/write@1", nodeId: "probe");
            Length = Call.Output<int>("length");
        }
    }

    private sealed record StructuredRequest(bool Enabled);

    private sealed class StructuredWorkflow : WorkflowDefinition<StructuredRequest>
    {
        public ActivityCall<string>? Before { get; private set; }
        public ActivityCall<string>? After { get; private set; }
        public Variable<int>? ThenVariable { get; private set; }
        public ActivityCall<string>? ThenFirst { get; private set; }
        public ActivityCall<string>? ThenSecond { get; private set; }

        protected override void Build(IWorkflowBuilder<StructuredRequest> workflow)
        {
            Before = workflow.Add<Probe, string>("test/probe@1", nodeId: "before");
            workflow.If(
                workflow.From(request => request.Enabled),
                then: branch =>
                {
                    ThenVariable = branch.Variable<int>("attempts", 1);
                    ThenFirst = branch.Add<Probe, string>("test/probe@1", nodeId: "then-first");
                    ThenSecond = branch.Add<Probe, string>(
                        "test/probe@1",
                        inputs => inputs.From("prior", ThenFirst.Result),
                        "then-second");
                    branch.Set(ThenVariable, workflow.Value(2));
                },
                @else: branch => branch.Add<Probe, string>("test/probe@1", nodeId: "else-only"),
                nodeId: "decision");
            After = workflow.Add<Probe, string>("test/probe@1", nodeId: "after");
        }
    }

    private sealed class MemberLiteralWorkflow<TActivity>(string inputKey) : WorkflowDefinition<object>
    {
        protected override void Build(IWorkflowBuilder<object> workflow)
        {
            var value = new Payload("sample");
            workflow.Add<TActivity, string>("probe@1", inputs => inputs.Value(inputKey, value), "direct");
            workflow.Add<TActivity, string>("probe@1", inputs => inputs.From(inputKey, workflow.Value(value)), "from");
        }
    }

    private sealed record Payload(string Name);

    private class PublicInput
    {
        [ActivityInput(Key = "payload-custom")]
        [JsonConversion(MemberMappings = ["member_name=Name"], RefuseUnmatchedMembers = true)]
        public virtual Payload Payload { get; set; } = new("");
    }

    private sealed class ImplicitInput
    {
        [ActivityInput]
        [JsonConversion(MemberMappings = ["member_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload Payload { get; set; } = new("");
    }

    private sealed class InheritedInput : PublicInput
    {
        public override Payload Payload { get; set; } = new("");
    }

    private sealed class PlainInput
    {
        [JsonConversion(MemberMappings = ["member_name=Name"], RefuseUnmatchedMembers = true)]
        public Payload Payload { get; set; } = new("");
    }

    private sealed class ScopedVariableWorkflow(string outerNodeId = "outer-local-region") : WorkflowDefinition<object>
    {
        protected override void Build(IWorkflowBuilder<object> workflow)
        {
            var root = workflow.Variable("memo", "root");
            workflow.AddStructured<IfActivity, object?>(
                structure =>
                {
                    var outer = structure.Sequence("then", branch =>
                    {
                        var outerLocal = branch.Variable("memo", "outer");
                        branch.If(workflow.Value(true), nested =>
                        {
                            var nestedLocal = nested.Variable("memo", "nested");
                            nested.Add<Probe, string>("test/probe@1", inputs => inputs
                                .From("outer", outerLocal.Value)
                                .From("nested", nestedLocal.Value)
                                .From("root", root.Value), "nested-reads");
                            nested.Set(outerLocal, nestedLocal.Value);
                            nested.Set(nestedLocal, outerLocal.Value);
                        }, nodeId: "nested-decision");
                    }, nodeId: outerNodeId);
                    var other = structure.Sequence("else", sibling =>
                    {
                        var siblingLocal = sibling.Variable("memo", "sibling");
                        sibling.Add<Probe, string>("test/probe@1", inputs => inputs.From("sibling", siblingLocal.Value), "sibling-read");
                    }, nodeId: "other-local-region");
                    var payload = JsonSerializer.SerializeToElement(new IfAuthoredStructure(outer, other), JsonBaseline.Options);
                    return new ActivityNodeStructure(IfActivity.StructureKind, IfActivity.StructureSchemaVersion, payload);
                },
                inputs => inputs.From("Condition", workflow.Value(true)),
                "outer-decision");
        }
    }

    private sealed class InvalidLexicalWorkflow(bool resultSource, bool fromParent) : WorkflowDefinition<StructuredRequest>
    {
        protected override void Build(IWorkflowBuilder<StructuredRequest> workflow)
        {
            Variable<int>? branchVariable = null;
            ActivityCall<string>? branchResult = null;
            workflow.If(
                workflow.From(request => request.Enabled),
                then: branch =>
                {
                    branchVariable = branch.Variable<int>("branch-value", 1);
                    branchResult = branch.Add<Probe, string>("test/probe@1", nodeId: "branch-result");
                },
                @else: fromParent ? null : ReadEscapedValue,
                nodeId: "decision");

            if (fromParent)
                ReadEscapedValue(workflow);

            void ReadEscapedValue(ISequenceBuilder consumer)
            {
                consumer.Add<Probe, string>(
                    "test/probe@1",
                    inputs =>
                    {
                        if (resultSource)
                            inputs.From("invalid", branchResult!.Result);
                        else
                            inputs.From("invalid", branchVariable!.Value);
                    },
                    "invalid");
            }
        }
    }

    private sealed class IntrinsicWorkflow : WorkflowDefinition<Request, string>
    {
        protected override void Build(IWorkflowBuilder<Request, string> workflow)
        {
            var items = workflow.Variable<IReadOnlyList<string>>("items", []);
            workflow.Set(items, workflow.Value<IReadOnlyList<string>>(["set"]));
            workflow.Return(workflow.Value("done"));
        }
    }

    private sealed class WorkflowEffectsWorkflow : WorkflowDefinition<Request>
    {
        protected override void Build(IWorkflowBuilder<Request> workflow)
        {
            workflow.SetCorrelationId(workflow.Value("correlation"));
            workflow.SetInstanceName(workflow.Value("instance"));
            workflow.SetOutput("result", workflow.Value("accepted"));
            workflow.Finish("Aborted");
        }
    }
}

internal static class WorkflowBuilderTestExtensions
{
    public const string SequenceVersionId = "test/sequence@1";

    public static WorkflowDefinitionState Compile(this ICodeFirstWorkflow workflow) => workflow.Compile(SequenceVersionId);
}
