using Elsa.Workflows.Publishing.Services;
using System.Text.Json;
using Elsa.Primitives.Models;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Serialization.Testing;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class RoleOwnedInputBindingContractTests
{
    private static readonly ValueTypeDescriptor StringType = new("System.String");

    [Fact]
    public void CanonicalBinding_CarriesExactlyOneRoleOwnedSource()
    {
        var request = new RuntimeInputBinding(
            inputKey: "customer-id",
            targetType: StringType,
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.WorkflowRequest,
            workflowRequest: new RuntimeWorkflowRequestReference("customer-id"));
        var variable = new RuntimeInputBinding(
            inputKey: "customer-id",
            targetType: StringType,
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.VariableRead,
            variable: new RuntimeVariableReference("customer", "scope-root"));
        var result = new RuntimeInputBinding(
            inputKey: "customer-id",
            targetType: StringType,
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.ActivityResult,
            activityResult: new RuntimeActivityResultReference("node-fetch", "customer-id", "scope-root"));

        Assert.Equal("customer-id", request.WorkflowRequest!.MemberKey);
        Assert.Equal("customer", variable.Variable!.VariableKey);
        Assert.Equal("node-fetch", result.ActivityResult!.ProducerExecutableNodeId);
        Assert.Throws<ArgumentException>(() => new RuntimeInputBinding(
            inputKey: "invalid",
            targetType: StringType,
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.WorkflowRequest,
            workflowRequest: new RuntimeWorkflowRequestReference("customer-id"),
            variable: new RuntimeVariableReference("customer", "scope-root")));
    }

    [Fact]
    public void LiteralBinding_OwnsAliasTypedEnvelopeAndDistinguishesNull()
    {
        var binding = new RuntimeInputBinding(
            inputKey: "customer-id",
            targetType: StringType,
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Null(StringType, ValueProtectionPolicy.InstanceInline));

        Assert.Equal(ValuePresence.ExplicitNull, binding.Literal!.Presence);
        Assert.Equal("System.String", binding.TargetType.Alias);
        Assert.Equal(ValueProtectionPolicy.InstanceInline, binding.EffectivePolicy);
    }

    [Fact]
    public void ActivityResultReference_UsesStructuralIdentityNotConcreteExecutionIdentity()
    {
        var properties = typeof(RuntimeActivityResultReference).GetProperties();

        Assert.Contains(properties, property => property.Name == nameof(RuntimeActivityResultReference.ProducerExecutableNodeId));
        Assert.Contains(properties, property => property.Name == nameof(RuntimeActivityResultReference.ProjectionKey));
        Assert.Contains(properties, property => property.Name == nameof(RuntimeActivityResultReference.ProducerScopeId));
        Assert.DoesNotContain(properties, property => property.Name.Contains("ActivityExecutionId", StringComparison.Ordinal));
    }

    [Fact]
    public void CanonicalBindingSerialization_DoesNotContainAssemblyQualifiedTypeMetadata()
    {
        var binding = new RuntimeInputBinding(
            inputKey: "customer-id",
            targetType: StringType,
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(
                StringType,
                JsonSerializer.SerializeToElement("customer-1"),
                ValueProtectionPolicy.InstanceInline));

        var json = JsonSerializer.Serialize(binding);

        Assert.Contains("System.String", json);
        Assert.DoesNotContain("typeName", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Version=", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExecutableHash_CoversCanonicalRolePayloadAndNormalizesMetadataOrder()
    {
        var first = ResultBinding("customer-id", new Dictionary<string, string>
        {
            ["z"] = "last",
            ["a"] = "first"
        });
        var reordered = ResultBinding("customer-id", new Dictionary<string, string>
        {
            ["a"] = "first",
            ["z"] = "last"
        });
        var changedProjection = ResultBinding("account-id", first.Metadata);
        var hasher = new WorkflowExecutableHasher();

        Assert.Equal(hasher.ComputeHash(Node(first)), hasher.ComputeHash(Node(reordered)));
        Assert.NotEqual(hasher.ComputeHash(Node(first)), hasher.ComputeHash(Node(changedProjection)));
    }

    [Fact]
    public void ExecutableHash_NormalizesExpressionParametersAndCoversOptionsAndCapabilities()
    {
        var first = ExpressionBinding(
            new Dictionary<string, ExpressionParameterBinding>
            {
                ["tax"] = new VariableExpressionParameterBinding("workflow", "tax"),
                ["subtotal"] = new WorkflowRequestExpressionParameterBinding("subtotal")
            },
            JsonSerializer.SerializeToElement(new { strict = true }),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        var reordered = ExpressionBinding(
            new Dictionary<string, ExpressionParameterBinding>
            {
                ["subtotal"] = new WorkflowRequestExpressionParameterBinding("subtotal"),
                ["tax"] = new VariableExpressionParameterBinding("workflow", "tax")
            },
            JsonSerializer.SerializeToElement(new { strict = true }),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        var changedOptions = ExpressionBinding(
            first.Expression!.Parameters,
            JsonSerializer.SerializeToElement(new { strict = false }),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        var changedCapability = ExpressionBinding(
            first.Expression.Parameters,
            first.Expression.Options,
            "test/non-binding-capability-v1");
        var hasher = new WorkflowExecutableHasher();

        Assert.Equal(hasher.ComputeHash(Node(first)), hasher.ComputeHash(Node(reordered)));
        Assert.NotEqual(hasher.ComputeHash(Node(first)), hasher.ComputeHash(Node(changedOptions)));
        Assert.NotEqual(hasher.ComputeHash(Node(first)), hasher.ComputeHash(Node(changedCapability)));
    }

    [Fact]
    public void ExecutableHash_CoversIntrinsicKindAndVariableTarget()
    {
        var value = new RuntimeInputBinding(
            WorkflowIntrinsicInputKeys.Value,
            StringType,
            ValueProtectionPolicy.InstanceInline,
            RuntimeInputBindingSource.Literal,
            literal: ValueEnvelope.Inline(
                StringType,
                JsonSerializer.SerializeToElement("updated"),
                ValueProtectionPolicy.InstanceInline));
        var first = IntrinsicNode(value, "scope-root", "first");
        var changedTarget = IntrinsicNode(value, "scope-root", "second");
        var hasher = new WorkflowExecutableHasher();

        Assert.NotEqual(hasher.ComputeHash(first), hasher.ComputeHash(changedTarget));
    }

    /// <summary>
    /// A result binding the server returned declares no scope and compiles to a reference without one. A scope an
    /// existing document declares is kept, and one that is declared but unusable is still refused.
    /// </summary>
    [Theory]
    [InlineData("""{"producerNodeId":"node-fetch","projectionKey":"$result"}""", null)]
    [InlineData("""{"producerNodeId":"node-fetch","projectionKey":"$result","producerScopeId":null}""", null)]
    [InlineData("""{"producerNodeId":"node-fetch","projectionKey":"$result","producerScopeId":"scope:root"}""", "scope:root")]
    [InlineData("""{"producerNodeId":"node-fetch","projectionKey":"$result","producerScopeId":" "}""", "refused")]
    [InlineData("""{"producerNodeId":"node-fetch","projectionKey":"$result","producerScopeId":7}""", "refused")]
    public void Compiler_ReadsTheActivityResultScopeAsOptional(string payload, string? expectedScope)
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition("message", "Text", new TypeReference("String"), null, "Text", null, IsNullable: false);
        using var json = JsonDocument.Parse(payload);
        var value = ArgumentValue.FromClr(json.RootElement.Clone(), "ActivityResult");

        if (expectedScope == "refused")
        {
            Assert.Contains("producerScopeId", Assert.Throws<ArgumentException>(() => compiler.Compile("node-write", input, value)).Message);
            return;
        }

        var reference = compiler.Compile("node-write", input, value).ActivityResult!;
        Assert.Equal("node-fetch", reference.ProducerExecutableNodeId);
        Assert.Equal(expectedScope, reference.ProducerScopeId);
    }

    [Fact]
    public void Compiler_EmitsAliasTypedCanonicalLiteralWithoutClrTypeMetadata()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition(
            ReferenceKey: "message",
            Name: "Text",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            DisplayName: "Text",
            Category: null,
            IsNullable: false);

        var binding = compiler.Compile("node-write", input, ArgumentValue.FromClr("hello", "Literal"));

        Assert.Equal("message", binding.InputKey);
        Assert.Equal("String", binding.TargetType.Alias);
        Assert.Equal("hello", binding.Literal!.InlineValue!.Value.GetString());
        Assert.DoesNotContain("typeName", binding.Metadata);
        Assert.DoesNotContain(", System.", JsonSerializer.Serialize(binding), StringComparison.Ordinal);
    }

    [Fact]
    public void Compiler_PreservesAuthoredInputSensitivity()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition(
            ReferenceKey: "message",
            Name: "Text",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            DisplayName: "Text",
            Category: null,
            IsNullable: false);
        var state = new ArgumentState(
            "message",
            ArgumentValue.FromClr("secret", "Literal"),
            AutoEvaluate: null,
            EvaluatorType: null,
            StorageDriverType: null,
            IsSensitive: true);

        var binding = compiler.Compile("node-write", input, state);

        Assert.True(binding.EffectivePolicy.IsSensitive);
        Assert.Equal(binding.EffectivePolicy, binding.Literal!.Policy);
    }

    [Theory]
    [InlineData("JavaScript", CollectionKind.Single)]
    [InlineData("JavaScript", CollectionKind.Array)]
    [InlineData("Liquid", CollectionKind.Single)]
    [InlineData("Liquid", CollectionKind.Array)]
    public void Promoting_raw_source_preserves_existing_pure_compiler_defaults(string language, CollectionKind collectionKind)
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var type = new TypeReference("String", collectionKind);
        var input = new InputDefinition("message", "Text", type, null, "Text", null, false);
        var portable = new ExpressionDefinition(language, "42", type, new Dictionary<string, ExpressionParameterBinding>(),
            JsonSerializer.SerializeToElement(new { }), ExpressionCapabilityProfiles.BindingReadonlyV1);
        var raw = compiler.Compile("node", input, global::Elsa.Expressions.Core.Models.ArgumentValue.FromClr("42", language));
        var promoted = compiler.Compile("node", input, new ArgumentValue(JsonSerializer.SerializeToElement(portable, Elsa.Serialization.Core.JsonBaseline.Options), language));
        Assert.Equal(raw.Source, promoted.Source); Assert.Equal(raw.TargetType, promoted.TargetType);
        Assert.Equal(raw.Expression!.Language, promoted.Expression!.Language);
        Assert.Equal(raw.Expression.Expression, promoted.Expression.Expression);
        Assert.Equal(raw.Expression.ResultType, promoted.Expression.ResultType);
        Assert.Equal(raw.Expression.CapabilityProfile, promoted.Expression.CapabilityProfile);
        Assert.Equal(raw.Expression.Options.GetRawText(), promoted.Expression.Options.GetRawText());
        Assert.Empty(raw.Expression.Parameters); Assert.Empty(promoted.Expression.Parameters);
        Assert.Empty(raw.Expression.Metadata); Assert.Empty(promoted.Expression.Metadata);
    }

    [Fact]
    public void Compiler_PreservesPortableExpressionDefinitionWithoutAmbientCompatibility()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition(
            ReferenceKey: "message",
            Name: "Text",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            DisplayName: "Text",
            Category: null,
            IsNullable: false);
        var definition = new ExpressionDefinition(
            "JavaScript",
            "args.customerId",
            new TypeReference("String"),
            new Dictionary<string, ExpressionParameterBinding>
            {
                ["customerId"] = new WorkflowRequestExpressionParameterBinding("customer-id")
            },
            JsonSerializer.SerializeToElement(new { }),
            ExpressionCapabilityProfiles.BindingReadonlyV1,
            new Dictionary<string, string> { ["origin"] = "elsa3-import" });

        var binding = compiler.Compile(
            "node-write",
            input,
            ArgumentValue.FromClr(Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(definition), "JavaScript"));

        Assert.Equal(RuntimeInputBindingSource.Expression, binding.Source);
        var expression = Assert.IsType<RuntimeExpressionBinding>(binding.Expression);
        Assert.Equal("args.customerId", expression.Expression);
        Assert.Equal(ExpressionCapabilityProfiles.BindingReadonlyV1, expression.CapabilityProfile);
        Assert.Equal("customer-id", Assert.IsType<WorkflowRequestExpressionParameterBinding>(expression.Parameters["customerId"]).MemberKey);
        Assert.Equal("elsa3-import", expression.Metadata["origin"]);
    }

    [Fact]
    public void Compiler_ReadsPortableExpressionDefinitionSerializedByCanonicalPayloadSerializer()
    {
        var input = new InputDefinition(
            ReferenceKey: "total",
            Name: "Total",
            Type: new TypeReference("Int32"),
            StorageDriverType: null,
            DisplayName: "Total",
            Category: null,
            IsNullable: false);
        var definition = new ExpressionDefinition(
            "JavaScript",
            "args.subtotal + args.shipping",
            new TypeReference("Int32"),
            new Dictionary<string, ExpressionParameterBinding>(),
            JsonSerializer.SerializeToElement(new { }),
            ExpressionCapabilityProfiles.BindingReadonlyV1);
        var payload = SerializationServices.PayloadSerializer().SerializeToElement(definition);

        var binding = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create())
            .Compile("node-calculate", input, ArgumentValue.FromClr(payload, "JavaScript"));

        Assert.Equal("alias", binding.Expression!.ResultType!.Kind);
        Assert.Equal("Int32", binding.Expression.ResultType.Id);
    }

    [Fact]
    public void Compiler_requires_a_json_array_for_a_string_collection()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = CollectionInput("SupportedMethods", "String");

        Assert.Throws<ValueConversionPublicationException>(() => compiler.Compile("node-endpoint", input, ArgumentValue.FromClr("GET", "Literal")));
        var binding = compiler.Compile("node-endpoint", input, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new[] { "GET" }), "Literal"));

        var array = binding.Literal!.InlineValue!.Value;
        Assert.Equal(JsonValueKind.Array, array.ValueKind);
        Assert.Equal(["GET"], array.EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public void Compiler_refuses_comma_separated_text_and_accepts_a_numeric_json_array()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = CollectionInput("ExpectedStatusCodes", "Int32");

        var exception = Assert.Throws<ValueConversionPublicationException>(() =>
            compiler.Compile("node-send", input, ArgumentValue.FromClr("200, 404", "Literal")));
        Assert.Equal(ValueConversionRejectionReason.LiteralCoercionFailed, exception.ReasonCode);
        Assert.StartsWith("VF-COER-001", exception.Message, StringComparison.Ordinal);
        var binding = compiler.Compile("node-send", input, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new[] { 200, 404 }), "Literal"));

        var array = binding.Literal!.InlineValue!.Value;
        Assert.Equal(JsonValueKind.Array, array.ValueKind);
        Assert.Equal([200, 404], array.EnumerateArray().Select(item => item.GetInt32()));
    }

    [Fact]
    public void Compiler_UnconvertibleLiteral_RaisesStructuredCoercionDiagnostic_NotRawException()
    {
        // Issue #924: a literal that cannot be coerced surfaces as the structured VF-COER-001 diagnostic (with node id
        // and reference key) rather than letting a raw FormatException/JsonException escape as an unstructured 500.
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition(
            ReferenceKey: "count",
            Name: "Count",
            Type: new TypeReference("Int32"),
            StorageDriverType: null,
            DisplayName: "Count",
            Category: null,
            IsNullable: false);

        var exception = Assert.Throws<ValueConversionPublicationException>(() =>
            compiler.Compile("node-send", input, ArgumentValue.FromClr("not-a-number", "Literal")));

        Assert.Equal(ValueConversionRejectionReason.LiteralCoercionFailed, exception.ReasonCode);
        Assert.StartsWith("VF-COER-001", exception.Message, StringComparison.Ordinal);
        Assert.Equal("node-send", exception.Binding!.NodeId);
        Assert.Equal("count", exception.Binding.ReferenceKey);
    }

    [Fact]
    public void Compiler_RawJsonArrayUnderLiteral_CompilesIdenticallyToTheObjectRoute()
    {
        // Issue #1143: a real JSON array authored under "Literal" is a first-class collection value — it takes the
        // structured branch in ConvertLiteral and lands on the same binding as the legacy stringified "Object" route.
        // Pinning the equivalence is what lets a client drop the Object promotion.
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = CollectionInput("SupportedMethods", "String");

        var literal = compiler.Compile("node-endpoint", input, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new[] { "GET", "POST" }), "Literal"));
        var promoted = compiler.Compile("node-endpoint", input, ArgumentValue.FromClr("[\"GET\",\"POST\"]", "Object"));

        Assert.Equal(RuntimeInputBindingSource.Literal, literal.Source);
        var array = literal.Literal!.InlineValue!.Value;
        Assert.Equal(JsonValueKind.Array, array.ValueKind);
        Assert.Equal(["GET", "POST"], array.EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(JsonSerializer.Serialize(promoted), JsonSerializer.Serialize(literal), StringComparer.Ordinal);
    }

    [Fact]
    public void Compiler_RawJsonObjectUnderLiteral_CompilesToStructuredLiteral()
    {
        // Issue #1143: the same structured branch covers object-typed inputs, so a client never needs "Object" to
        // author a JSON object either.
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition(
            ReferenceKey: "payload",
            Name: "Payload",
            Type: new TypeReference("Object"),
            StorageDriverType: null,
            DisplayName: "Payload",
            Category: null,
            IsNullable: true);

        var binding = compiler.Compile("node-send", input, ArgumentValue.FromClr(JsonSerializer.SerializeToElement(new { a = 1 }), "Literal"));

        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        var value = binding.Literal!.InlineValue!.Value;
        Assert.Equal(JsonValueKind.Object, value.ValueKind);
        Assert.Equal(1, value.GetProperty("a").GetInt32());
    }

    [Fact]
    public void Compiler_refuses_a_stringified_json_array_under_literal()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = CollectionInput("SupportedMethods", "String");

        Assert.Throws<ValueConversionPublicationException>(() => compiler.Compile("node-endpoint", input, ArgumentValue.FromClr("[\"GET\",\"POST\"]", "Literal")));
    }

    [Fact]
    public void VariableDefault_ParsesJsonArrayTextAndPreservesStringItems()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var type = new TypeReference("String", CollectionKind.List);
        var items = new[] { "first,second", "quoted \"value\"" };
        var variable = new VariableDefinition("items", "Items", type, null,
            ArgumentValue.FromClr(JsonSerializer.Serialize(items), "Literal"));

        var declaration = compiler.CompileVariableDeclaration("scope", variable);

        Assert.Equal(items, declaration.InitialBinding!.Literal!.InlineValue!.Value.EnumerateArray().Select(item => item.GetString()));
    }

    [Theory]
    [InlineData(CollectionKind.Array)]
    [InlineData(CollectionKind.List)]
    [InlineData(CollectionKind.HashSet)]
    public void VariableDefault_ParsesJsonArrayTextForTheDeclaredNumericCollection(CollectionKind kind)
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var variable = new VariableDefinition("items", "Items", new TypeReference("Int32", kind), null,
            ArgumentValue.FromClr("[1,2]", "Literal"));

        var declaration = compiler.CompileVariableDeclaration("scope", variable);

        Assert.Equal([1, 2], declaration.InitialBinding!.Literal!.InlineValue!.Value.EnumerateArray().Select(item => item.GetInt32()));
    }

    [Fact]
    public void VariableDefault_PreservesTheAuthoredNumericTokens()
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        const string text = "[9007199254740993,1234567890.123456789012345]";
        var variable = new VariableDefinition("items", "Items", new TypeReference("System.Text.Json.JsonElement", CollectionKind.Array), null,
            ArgumentValue.FromClr(text, "Literal"));

        var declaration = compiler.CompileVariableDeclaration("scope", variable);

        Assert.Equal(text, declaration.InitialBinding!.Literal!.InlineValue!.Value.GetRawText());
    }

    [Theory]
    [InlineData("Int32", "1", "1")]
    [InlineData("Int64", "9007199254740993", "9007199254740993")]
    [InlineData("Decimal", "1234567890.123456789012345", "1234567890.123456789012345")]
    [InlineData("Boolean", "true", "true")]
    [InlineData("String", "1", "\"1\"")]
    public void VariableDefault_ReadsNumberAndBooleanTextAsTheDeclaredType(string alias, string text, string expected)
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var variable = new VariableDefinition("count", "Count", new TypeReference(alias), null, ArgumentValue.FromClr(text, "Literal"));

        var declaration = compiler.CompileVariableDeclaration("scope", variable);

        Assert.Equal(expected, declaration.InitialBinding!.Literal!.InlineValue!.Value.GetRawText());
    }

    [Theory]
    [InlineData("Int32", "abc")]
    [InlineData("Int32", "1.5")]
    [InlineData("Boolean", "1")]
    public void VariableDefault_RefusesTextOfAnotherType(string alias, string text)
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var variable = new VariableDefinition("count", "Count", new TypeReference(alias), null, ArgumentValue.FromClr(text, "Literal"));

        Assert.Throws<ValueConversionPublicationException>(() => compiler.CompileVariableDeclaration("scope", variable));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1, 2")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("42")]
    [InlineData("""[1,"invalid"]""")]
    public void VariableDefault_RefusesInvalidCollectionTextWithStructuredDiagnostic(string text)
    {
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var variable = new VariableDefinition("items", "Items", new TypeReference("Int32", CollectionKind.Array), null,
            ArgumentValue.FromClr(text, "Literal"));

        var exception = Assert.Throws<ValueConversionPublicationException>(() => compiler.CompileVariableDeclaration("scope", variable));

        Assert.Equal(ValueConversionRejectionReason.LiteralCoercionFailed, exception.ReasonCode);
        Assert.StartsWith("VF-COER-001", exception.Message, StringComparison.Ordinal);
        Assert.Equal("items", exception.Binding!.ReferenceKey);
    }

    [Fact]
    public void Compiler_NullSupportedMethods_RemainsAnExplicitNullCollection()
    {
        // Spec 267 imports a null Elsa 3 member as a typed Literal null. HttpEndpoint then defaults to GET.
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = CollectionInput("SupportedMethods", "String");

        var binding = compiler.Compile("node-endpoint", input, new ArgumentValue(null, "Literal"));

        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        Assert.Equal(ValuePresence.ExplicitNull, binding.Literal!.Presence);
    }

    [Fact]
    public void CompileAll_UnboundOptionalNonNullableValueType_PinsClrDefault()
    {
        // Issue #925: an omitted optional input whose non-nullable CLR type has a natural default is pinned to it
        // (bool → false) instead of raising VF-ACT-003, so a UI that authors no value can still publish.
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition(
            ReferenceKey: "Authorize",
            Name: "Authorize",
            Type: new TypeReference("Boolean"),
            StorageDriverType: null,
            DisplayName: "Authorize",
            Category: null,
            IsNullable: false,
            IsRequired: false);

        var binding = compiler.CompileAll("node-omitted", [input], [])[input.ReferenceKey];

        Assert.Equal(RuntimeInputBindingSource.Literal, binding.Source);
        Assert.Equal(ValuePresence.Present, binding.Literal!.Presence);
        Assert.False(binding.Literal.InlineValue!.Value.GetBoolean());
    }

    [Fact]
    public void CompileAll_UnboundOptionalNonNullableReferenceType_StillRaisesVfAct003()
    {
        // A non-nullable reference type has no fabricable non-null default, so omission remains a hard contract error.
        var compiler = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create());
        var input = new InputDefinition(
            ReferenceKey: "message",
            Name: "Text",
            Type: new TypeReference("String"),
            StorageDriverType: null,
            DisplayName: "Text",
            Category: null,
            IsNullable: false,
            IsRequired: false);

        var exception = Assert.Throws<ArgumentException>(() => compiler.CompileAll("node-omitted", [input], []));
        Assert.Contains("VF-ACT-003", exception.Message);
    }

    private static InputDefinition CollectionInput(string key, string elementAlias) =>
        new(
            ReferenceKey: key,
            Name: key,
            Type: new TypeReference(elementAlias, CollectionKind.List),
            StorageDriverType: null,
            DisplayName: key,
            Category: null,
            IsNullable: true);

    private static RuntimeInputBinding ResultBinding(
        string projectionKey,
        IReadOnlyDictionary<string, string> metadata) =>
        new(
            inputKey: "customer-id",
            targetType: StringType,
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.ActivityResult,
            activityResult: new RuntimeActivityResultReference("node-fetch", projectionKey, "scope-root"),
            metadata: metadata);

    private static RuntimeInputBinding ExpressionBinding(
        IReadOnlyDictionary<string, ExpressionParameterBinding> parameters,
        JsonElement options,
        string capabilityProfile) =>
        new(
            inputKey: "total",
            targetType: new ValueTypeDescriptor("Decimal"),
            effectivePolicy: ValueProtectionPolicy.InstanceInline,
            source: RuntimeInputBindingSource.Expression,
            expression: new RuntimeExpressionBinding(
                "JavaScript",
                "args.subtotal + args.tax",
                new RuntimeValueTypeDescriptor("alias", "Decimal", null),
                parameters: parameters,
                options: options,
                capabilityProfile: capabilityProfile));

    private static ExecutableNode Node(RuntimeInputBinding binding) =>
        new(
            executableNodeId: "node-consumer",
            authoredActivityId: "consumer",
            activityType: "Tests.Consumer",
            activityTypeVersion: "1.0.0",
            descriptorType: "clr",
            descriptorPayload: JsonSerializer.SerializeToElement(new { type = "Tests.Consumer" }),
            inputBindings: new Dictionary<string, RuntimeInputBinding> { [binding.InputKey] = binding },
            metadata: new Dictionary<string, string>());

    private static ExecutableNode IntrinsicNode(RuntimeInputBinding binding, string scopeId, string variableKey) =>
        new(
            executableNodeId: "node-set",
            authoredActivityId: "set",
            activityType: "elsa.intrinsic.set",
            activityTypeVersion: "1.0.0",
            descriptorType: "intrinsic",
            descriptorPayload: JsonSerializer.SerializeToElement(new { }),
            inputBindings: new Dictionary<string, RuntimeInputBinding> { [binding.InputKey] = binding },
            metadata: new Dictionary<string, string>(),
            intrinsicKind: WorkflowIntrinsicKind.Set,
            intrinsicVariable: new RuntimeVariableReference(variableKey, scopeId));
}
