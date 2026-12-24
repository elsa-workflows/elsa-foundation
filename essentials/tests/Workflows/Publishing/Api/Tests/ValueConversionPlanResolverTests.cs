using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Design.Core.Models;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Values;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class ValueConversionPlanResolverTests
{
    [Theory]
    [InlineData("String", CollectionKind.Single, "System.Text.Json.JsonElement")]
    [InlineData("Int64", CollectionKind.Single, "System.Text.Json.JsonElement?")]
    [InlineData("Object", CollectionKind.Single, "System.Text.Json.JsonElement")]
    [InlineData("System.Text.Json.JsonElement?", CollectionKind.Single, "System.Text.Json.JsonElement")]
    [InlineData("String", CollectionKind.Array, "System.Text.Json.JsonElement")]
    public void Any_activity_can_bind_a_json_compatible_value_to_a_json_contract(string alias, CollectionKind collection, string target)
    {
        var sourceType = new ValueTypeDescriptor(alias, collection);
        var plan = new ValueConversionPlanResolver().Resolve(sourceType, ValueRepresentationDefaults.Infer(sourceType), new ValueTypeDescriptor(target));

        Assert.Equal(ValueConversionOperation.CanonicalAny, plan.Operation);
    }

    private readonly ValueConversionPlanResolver resolver = new();

    [Fact]
    public void Default_representations_distinguish_text_binary_structured_and_typed_values()
    {
        Assert.Equal(ValueRepresentation.TextValue, ValueRepresentationDefaults.Infer(Type("String")));
        Assert.Equal(ValueRepresentation.BinaryContent, ValueRepresentationDefaults.Infer(Type("Byte", CollectionKind.Array)));
        Assert.Equal(ValueRepresentation.StructuredValue, ValueRepresentationDefaults.Infer(Type("Customer", CollectionKind.List)));
        Assert.Equal(ValueRepresentation.TypedValue, ValueRepresentationDefaults.Infer(Type("Customer")));
    }

    [Fact]
    public void Auto_pins_identity_nullable_numeric_collection_and_canonical_any_operations()
    {
        Assert.Equal(ValueConversionOperation.Identity, resolver.Resolve(Type("String"), ValueRepresentation.TextValue, Type("String")).Operation);
        Assert.Equal(ValueConversionOperation.NullableCompatibility, resolver.Resolve(Type("Int32"), ValueRepresentation.TypedValue, Type("Int32?")).Operation);
        Assert.Equal(ValueConversionOperation.NumericWidening, resolver.Resolve(Type("UInt32"), ValueRepresentation.TypedValue, Type("Int64")).Operation);
        Assert.Equal(ValueConversionOperation.NumericWidening, resolver.Resolve(Type("System.UInt32"), ValueRepresentation.TypedValue, Type("System.Int64")).Operation);
        Assert.Equal(ValueConversionOperation.RecursiveCollection, resolver.Resolve(Type("UInt16", CollectionKind.List), ValueRepresentation.TypedValue, Type("Int32", CollectionKind.List)).Operation);
        Assert.Equal(ValueConversionOperation.RecursiveCollection, resolver.Resolve(Type("UInt16", CollectionKind.Array), ValueRepresentation.TypedValue, Type("Int32", CollectionKind.List)).Operation);
        Assert.Equal(ValueConversionOperation.CanonicalAny, resolver.Resolve(Type("Customer"), ValueRepresentation.TypedValue, Type("Any")).Operation);
    }

    [Fact]
    public void Auto_does_not_infer_json_string_serialization_for_a_typed_model()
    {
        Assert.Throws<ValueConversionPublicationException>(() =>
            resolver.Resolve(Type("Acme.Customer"), ValueRepresentation.TypedValue, Type("String")));
    }

    [Theory]
    [InlineData("Int64", "Int32")]
    [InlineData("Double", "Decimal")]
    [InlineData("UInt64", "Int64")]
    [InlineData("Int32?", "Int64")]
    public void Auto_rejects_lossy_numeric_conversions_with_complete_contract_diagnostics(string sourceAlias, string targetAlias)
    {
        var exception = Assert.Throws<ValueConversionPublicationException>(() =>
            resolver.Resolve(Type(sourceAlias), ValueRepresentation.TypedValue, Type(targetAlias)));

        Assert.Equal("VF-COER-001", exception.Message[..11]);
        Assert.Contains(sourceAlias, exception.Message, StringComparison.Ordinal);
        Assert.Contains(targetAlias, exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ValueRepresentation.TypedValue), exception.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ValueConversionMode.Auto), exception.Message, StringComparison.Ordinal);
        Assert.Contains("lossy", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Double", "String")]
    [InlineData("System.Double", "System.String")]
    public void Auto_pins_a_numeric_to_string_operation_on_a_typed_double(string source, string target)
    {
        var plan = resolver.Resolve(Type(source), ValueRepresentation.TypedValue, Type(target));

        Assert.Equal(ValueConversionOperation.NumericToString, plan.Operation);
        Assert.Equal(ValueConversionMode.Auto, plan.Mode);
    }

    [Fact]
    public void Numeric_formatting_requires_the_declared_scalar_contracts_and_auto_mode()
    {
        var source = Type("Double");
        var target = Type("String");
        Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(source, ValueRepresentation.TypedValue, target, ValueConversionMode.None));
        Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(target, ValueRepresentation.TextValue, source));
        Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(source, ValueRepresentation.BinaryContent, target));
        Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(Type("Double", CollectionKind.Array), ValueRepresentation.TypedValue, target));
        Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(source, ValueRepresentation.TypedValue, new ValueTypeDescriptor("String", schemaVersion: 1)));
    }

    [Fact]
    public void Explicit_json_profile_requires_declared_formatted_content_and_pins_the_builtin_version()
    {
        var rawText = Assert.Throws<ValueConversionPublicationException>(() =>
            resolver.Resolve(Type("String"), ValueRepresentation.TextValue, Type("Customer"), ValueConversionMode.Json));
        var unknownProfile = Assert.Throws<ValueConversionPublicationException>(() =>
            resolver.Resolve(
                Type("String"),
                ValueRepresentation.FormattedContent,
                Type("Customer"),
                ValueConversionMode.Profile,
                new ValueConversionProfileReference("partner.json", "8")));
        var explicitJson = resolver.Resolve(Type("String"), ValueRepresentation.FormattedContent, Type("Any"), ValueConversionMode.Json);
        var autoJson = resolver.Resolve(Type("String"), ValueRepresentation.FormattedContent, Type("JsonObject"));

        Assert.Contains("not format-sniffed", rawText.Message, StringComparison.Ordinal);
        Assert.Contains("not available", unknownProfile.Message, StringComparison.Ordinal);
        Assert.Equal(ValueConversionOperation.Profile, explicitJson.Operation);
        Assert.Equal("elsa.json", explicitJson.Profile!.Id);
        Assert.Equal(ValueConversionMode.Json, explicitJson.Mode);
        Assert.Equal(ValueConversionOperation.Profile, autoJson.Operation);
        Assert.Equal("JsonObject", autoJson.TargetType.Alias);
    }

    [Theory]
    [InlineData("Acme.Customer", ValueRepresentation.TypedValue, CollectionKind.Single, "String")]
    [InlineData("JsonNode", ValueRepresentation.StructuredValue, CollectionKind.List, "System.String")]
    public void Named_json_string_profile_pins_typed_and_structured_values_to_plain_string(
        string sourceAlias, ValueRepresentation representation, CollectionKind collection, string targetAlias)
    {
        var plan = resolver.Resolve(
            Type(sourceAlias, collection),
            representation,
            Type(targetAlias),
            ValueConversionMode.Profile,
            new ValueConversionProfileReference("elsa.json-string", "1"));

        Assert.Equal(ValueConversionOperation.Profile, plan.Operation);
        Assert.Equal(ValueConversionMode.Profile, plan.Mode);
        Assert.Equal("elsa.json-string", plan.Profile!.Id);
        Assert.Equal("1", plan.Profile.Version);
        Assert.Equal("String", ValueConversionCompatibility.NormalizeAlias(plan.TargetType.Alias));
    }

    [Theory]
    [InlineData(ValueRepresentation.TextValue)]
    [InlineData(ValueRepresentation.FormattedContent)]
    [InlineData(ValueRepresentation.BinaryContent)]
    [InlineData(ValueRepresentation.DurableReference)]
    public void Named_json_string_profile_rejects_non_json_value_representations(ValueRepresentation representation)
    {
        var exception = Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(
            Type("Acme.Customer"), representation, Type("String"), ValueConversionMode.Profile,
            new ValueConversionProfileReference("elsa.json-string", "1")));

        Assert.Equal(ValueConversionRejectionReason.ProfileUnsupportedContract, exception.ReasonCode);
    }

    [Fact]
    public void Named_json_string_profile_requires_a_plain_scalar_string_target()
    {
        var profile = new ValueConversionProfileReference("elsa.json-string", "1");

        Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(
            Type("Acme.Customer"), ValueRepresentation.TypedValue, Type("Int32"), ValueConversionMode.Profile, profile));
        Assert.Throws<ValueConversionPublicationException>(() => resolver.Resolve(
            Type("Acme.Customer"), ValueRepresentation.TypedValue, Type("String", CollectionKind.List), ValueConversionMode.Profile, profile));
    }

    [Fact]
    public void Authored_json_string_mode_pins_its_builtin_profile_and_preview_advertises_eligibility()
    {
        var authored = new AuthoredValueConversionRequest(AuthoredValueConversionMode.JsonString);
        var plan = resolver.Resolve(
            Type("Acme.Customer"),
            ValueRepresentation.StructuredValue,
            Type("String"),
            AuthoredValueConversionMapper.Mode(authored),
            AuthoredValueConversionMapper.Profile(authored));
        var previewer = new ActivityBindingConversionPreviewer(resolver);
        var eligible = previewer.Preview(new("Acme.Customer"), ValueRepresentation.StructuredValue, new("String"), null);
        var ineligible = previewer.Preview(new("String"), ValueRepresentation.TextValue, new("String"), null);

        Assert.Equal(ValueConversionMode.JsonString, plan.Mode);
        Assert.Equal("elsa.json-string", plan.Profile!.Id);
        Assert.True(eligible.CanSerializeJsonString);
        Assert.False(ineligible.CanSerializeJsonString);
    }

    [Fact]
    public void Built_in_profile_registry_lists_profiles_for_authoring_surfaces()
    {
        var profiles = BuiltInValueConversionProfileRegistry.Instance.List();

        Assert.Equal(["elsa.json", "elsa.json-string", "elsa.xml"], profiles.Select(profile => profile.Profile.Id));
        Assert.All(profiles, profile => Assert.Equal("1", profile.Profile.Version));
    }

    [Fact]
    public void Json_profile_pins_registered_typed_aliases_from_formatted_and_structured_sources()
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(CustomerContract), "Acme.Customer");
        var typedResolver = new ValueConversionPlanResolver(wellKnownTypeRegistry: registry);

        var formatted = typedResolver.Resolve(Type("String"), ValueRepresentation.FormattedContent, Type("Acme.Customer"));
        var structured = typedResolver.Resolve(
            Type("JsonNode"),
            ValueRepresentation.StructuredValue,
            Type("Acme.Customer", CollectionKind.List));
        var unregistered = Assert.Throws<ValueConversionPublicationException>(() =>
            typedResolver.Resolve(Type("String"), ValueRepresentation.FormattedContent, Type("Acme.Unknown")));

        Assert.Equal(ValueConversionOperation.Profile, formatted.Operation);
        Assert.Equal("elsa.json", formatted.Profile!.Id);
        Assert.Equal(ValueConversionOperation.Profile, structured.Operation);
        Assert.Equal(CollectionKind.List, structured.TargetType.CollectionKind);
        Assert.Contains("registered typed target alias", unregistered.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("System.Text.Json.JsonElement", "Boolean")]
    [InlineData("System.Text.Json.JsonElement?", "Boolean")]
    [InlineData("System.Text.Json.JsonElement", "JsonObject")]
    [InlineData("System.Text.Json.JsonElement?", "JsonObject")]
    [InlineData("System.Text.Json.JsonElement", "String")]
    public void A_json_element_source_binds_to_a_typed_or_json_object_input_through_the_json_profile(string sourceAlias, string target)
    {
        var typedResolver = new ValueConversionPlanResolver(wellKnownTypeRegistry: TestWellKnownTypeRegistry.Create());
        var source = Type(sourceAlias);

        var plan = typedResolver.Resolve(source, ValueRepresentationDefaults.Infer(source), Type(target));

        Assert.Equal(ValueRepresentation.StructuredValue, plan.SourceRepresentation);
        Assert.Equal(ValueConversionOperation.Profile, plan.Operation);
        Assert.Equal("elsa.json", plan.Profile!.Id);
    }

    [Theory]
    [InlineData("Boolean")]
    [InlineData("String")]
    [InlineData("Int32")]
    [InlineData("Int64")]
    [InlineData("Double")]
    [InlineData("Decimal")]
    public void A_dynamic_result_binds_to_a_scalar_input_through_the_json_profile(string target)
    {
        // Spec 1228 FR-025, US6: an Elsa 4 dynamic value (a script result is Any) converts into a scalar input at run
        // time when its JSON kind matches; publication plans it rather than refusing with VF-COER-001.
        var typedResolver = new ValueConversionPlanResolver(wellKnownTypeRegistry: TestWellKnownTypeRegistry.Create());
        var source = Type("Any");

        var plan = typedResolver.Resolve(source, ValueRepresentationDefaults.Infer(source), Type(target));

        Assert.Equal(ValueRepresentation.StructuredValue, plan.SourceRepresentation);
        Assert.Equal(ValueConversionOperation.Profile, plan.Operation);
        Assert.Equal("elsa.json", plan.Profile!.Id);
    }

    [Theory]
    [InlineData("JsonArray", CollectionKind.Single, "JsonObject", CollectionKind.Single, "a JSON array can never fill a JSON object.")]
    [InlineData("System.Text.Json.Nodes.JsonArray", CollectionKind.Single, "Boolean", CollectionKind.Single, "a JSON array can never fill a single JSON value.")]
    [InlineData("JsonObject", CollectionKind.Single, "String", CollectionKind.Single, "a JSON object can never fill a single JSON value.")]
    [InlineData("JsonObject", CollectionKind.Single, "String", CollectionKind.List, "a JSON object can never fill a JSON array.")]
    [InlineData("Int32", CollectionKind.Dictionary, "Int32", CollectionKind.Array, "a JSON object can never fill a JSON array.")]
    [InlineData("String", CollectionKind.List, "System.Text.Json.Nodes.JsonObject", CollectionKind.Single, "a JSON array can never fill a JSON object.")]
    [InlineData("JsonValue", CollectionKind.Single, "JsonArray", CollectionKind.Single, "a single JSON value can never fill a JSON array.")]
    [InlineData("String", CollectionKind.Single, "JsonObject", CollectionKind.Single, "a single JSON value can never fill a JSON object.")]
    [InlineData("Acme.Status", CollectionKind.Single, "JsonObject", CollectionKind.Single, "a single JSON value can never fill a JSON object.")]
    public void An_automatic_binding_whose_declared_shapes_never_match_is_refused(
        string source, CollectionKind sourceKind, string target, CollectionKind targetKind, string reason)
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(DayOfWeek), "Acme.Status");
        var sourceType = Type(source, sourceKind);

        var refusal = Assert.Throws<ValueConversionPublicationException>(() => new ValueConversionPlanResolver(wellKnownTypeRegistry: registry)
            .Resolve(sourceType, ValueRepresentationDefaults.Infer(sourceType), Type(target, targetKind)));

        Assert.Equal((ValueConversionRejectionReason.JsonShapeMismatch, reason), (refusal.ReasonCode, refusal.Reason));
        Assert.StartsWith("VF-COER-001", refusal.Message, StringComparison.Ordinal);
        Assert.Contains($"'{source}/{sourceKind}/", refusal.Message, StringComparison.Ordinal);
        Assert.Contains($"'{target}/{targetKind}/", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Any", CollectionKind.Single, "JsonArray")]
    [InlineData("Any", CollectionKind.List, "JsonArray")]
    [InlineData("Int32", CollectionKind.Dictionary, "System.Text.Json.Nodes.JsonObject")]
    [InlineData("System.Text.Json.Nodes.JsonValue", CollectionKind.Single, "Boolean")]
    public void A_source_whose_shape_may_fit_is_planned_and_checked_at_run_time(string source, CollectionKind sourceKind, string target)
    {
        var sourceType = Type(source, sourceKind);

        var plan = new ValueConversionPlanResolver(wellKnownTypeRegistry: TestWellKnownTypeRegistry.Create())
            .Resolve(sourceType, ValueRepresentationDefaults.Infer(sourceType), Type(target));

        Assert.Equal((ValueConversionOperation.Profile, "elsa.json"), (plan.Operation, plan.Profile!.Id));
    }

    [Fact]
    public void Formatted_content_and_an_explicit_json_string_conversion_are_outside_the_shape_check()
    {
        var content = resolver.Resolve(Type("String"), ValueRepresentation.FormattedContent, Type("JsonArray"));
        var text = resolver.Resolve(Type("JsonObject"), ValueRepresentation.StructuredValue, Type("String"), ValueConversionMode.JsonString);

        Assert.Equal("elsa.json", content.Profile!.Id);
        Assert.Equal("elsa.json-string", text.Profile!.Id);
    }

    [Theory]
    [InlineData("JsonObject", "Any")]
    [InlineData("System.Text.Json.Nodes.JsonArray", "Any")]
    [InlineData("JsonElement", null)]
    [InlineData("Boolean", null)]
    public void An_expression_on_a_shaped_json_input_pins_the_run_time_shape_check(string target, string? evaluatedAs)
    {
        var binding = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create(), resolver)
            .Compile("reader", Input(target), ArgumentValue.FromClr("args.order", "JavaScript"));

        Assert.Equal(evaluatedAs, binding.ConversionPlan?.SourceType.Alias);
        Assert.Equal(evaluatedAs is null ? null : "elsa.json", binding.ConversionPlan?.Profile?.Id);
    }

    [Theory]
    [InlineData("System.Text.Json.JsonElement")]
    [InlineData("System.Text.Json.JsonElement?")]
    public void A_json_element_source_needs_a_registered_typed_target(string sourceAlias)
    {
        var source = Type(sourceAlias);

        var exception = Assert.Throws<ValueConversionPublicationException>(() =>
            resolver.Resolve(source, ValueRepresentationDefaults.Infer(source), Type("Acme.Unknown")));

        Assert.Equal(ValueConversionRejectionReason.JsonTypedTargetRequired, exception.ReasonCode);
    }

    [Fact]
    public void Xml_profile_pins_registered_typed_aliases_and_rejects_any_projection()
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(CustomerContract), "Acme.Customer");
        var typedResolver = new ValueConversionPlanResolver(wellKnownTypeRegistry: registry);

        var explicitXml = typedResolver.Resolve(
            Type("String"),
            ValueRepresentation.FormattedContent,
            Type("Acme.Customer"),
            ValueConversionMode.Xml);
        var namedProfile = typedResolver.Resolve(
            Type("String"),
            ValueRepresentation.FormattedContent,
            Type("Acme.Customer"),
            ValueConversionMode.Profile,
            new ValueConversionProfileReference("elsa.xml", "1"));
        var anyProjection = Assert.Throws<ValueConversionPublicationException>(() =>
            typedResolver.Resolve(
                Type("String"),
                ValueRepresentation.FormattedContent,
                Type("Any"),
                ValueConversionMode.Xml));

        Assert.Equal(ValueConversionOperation.Profile, explicitXml.Operation);
        Assert.Equal("elsa.xml", explicitXml.Profile!.Id);
        Assert.Equal("1", explicitXml.Profile.Version);
        Assert.Equal(ValueConversionMode.Xml, explicitXml.Mode);
        Assert.Equal("elsa.xml", namedProfile.Profile!.Id);
        Assert.Equal(ValueConversionMode.Profile, namedProfile.Mode);
        Assert.Contains("XML has no universal canonical Any projection", anyProjection.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Transient_values_cannot_be_pinned_across_a_durable_binding()
    {
        var exception = Assert.Throws<ValueConversionPublicationException>(() =>
            resolver.Resolve(Type("Stream"), ValueRepresentation.TransientResource, Type("Any")));

        Assert.Contains("transient resources", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Output_capture_resolves_against_the_declared_variable_target_and_input_compiler_leaves_unknown_sources_unplanned()
    {
        var outputCompiler = new RuntimeOutputCaptureCompiler(new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()]), resolver);
        var captures = outputCompiler.CompileBoundaryOutputs(
            "writer",
            [new ActivityOutputContract(
                "result",
                "Result",
                new TypeReference("UInt32"),
                IsRequired: true,
                IsNullable: false,
                StorageDriverKey: "elsa.json")],
            [new ArgumentState(
                "result",
                ArgumentValue.FromClr("total", "Variable"),
                null,
                null,
                null,
                null,
                new AuthoredValueConversionRequest())],
            [new VariableDefinition("total", "Total", new TypeReference("Int64"), null, null)]);

        var capture = Assert.Single(captures).Value;
        Assert.Equal("Int64", capture.Type.Kind);
        Assert.Equal("elsa.json", capture.Type.Id);
        Assert.Equal(ValueConversionOperation.NumericWidening, capture.ConversionPlan!.Operation);

        var input = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create(), resolver).Compile(
            "reader",
            Input("String"),
            ArgumentValue.FromClr("total", "Variable"));

        Assert.Null(input.ConversionPlan);
    }

    [Fact]
    public void Authored_literal_json_conversion_pins_formatted_content_source_plan()
    {
        var input = new RuntimeInputBindingCompiler(TestWellKnownTypeRegistry.Create(), resolver).Compile(
            "reader",
            Input("Any"),
            new ArgumentState(
                "value",
                ArgumentValue.FromClr("""{"name":"Grace"}""", "Literal"),
                null,
                null,
                null,
                null,
                new AuthoredValueConversionRequest(AuthoredValueConversionMode.Json)));

        Assert.Equal(RuntimeInputBindingSource.Literal, input.Source);
        Assert.Equal("String", input.ConversionPlan!.SourceType.Alias);
        Assert.Equal(ValueRepresentation.FormattedContent, input.ConversionPlan.SourceRepresentation);
        Assert.Equal(ValueConversionMode.Json, input.ConversionPlan.Mode);
        Assert.Equal("elsa.json", input.ConversionPlan.Profile!.Id);
        Assert.Equal("""{"name":"Grace"}""", input.Literal!.InlineValue!.Value.GetString());
    }

    [Fact]
    public void Output_capture_honors_explicit_authored_conversion_mode_and_profile()
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(CustomerContract), "Acme.Customer");
        var outputCompiler = new RuntimeOutputCaptureCompiler(
            new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()]),
            new ValueConversionPlanResolver(wellKnownTypeRegistry: registry));

        var captures = outputCompiler.CompileBoundaryOutputs(
            "writer",
            [new ActivityOutputContract(
                "result",
                "Result",
                new TypeReference("String"),
                IsRequired: true,
                IsNullable: false,
                StorageDriverKey: "elsa.json",
                SourceRepresentation: ValueRepresentation.FormattedContent)],
            [new ArgumentState(
                "result",
                ArgumentValue.FromClr("customer", "Variable"),
                null,
                null,
                null,
                null,
                new AuthoredValueConversionRequest(AuthoredValueConversionMode.Xml))],
            [new VariableDefinition("customer", "Customer", new TypeReference("Acme.Customer"), null, null)]);

        var capture = Assert.Single(captures).Value;
        Assert.Equal(ValueConversionMode.Xml, capture.ConversionPlan!.Mode);
        Assert.Equal("elsa.xml", capture.ConversionPlan.Profile!.Id);
        Assert.Equal("Acme.Customer", capture.ConversionPlan.TargetType.Alias);
    }

    [Fact]
    public void Output_capture_rejects_transient_resources_before_durable_variable_publication()
    {
        var outputCompiler = new RuntimeOutputCaptureCompiler(new RuntimeDurableValueStorageDriverRegistry([new JsonRuntimeDurableValueStorageDriver()]), resolver);

        var exception = Assert.Throws<ArgumentException>(() => outputCompiler.CompileBoundaryOutputs(
            "reader",
            [new ActivityOutputContract(
                "stream",
                "Stream",
                new TypeReference("Stream"),
                IsRequired: true,
                IsNullable: false,
                StorageDriverKey: "elsa.json")],
            [new ArgumentState("stream", ArgumentValue.FromClr("payload", "Variable"), null, null, null, null)],
            [new VariableDefinition("payload", "Payload", new TypeReference("Stream"), null, null)]));

        Assert.Contains("VF-ACT-005", exception.Message, StringComparison.Ordinal);
        Assert.Contains("TransientResource", exception.Message, StringComparison.Ordinal);
        Assert.Contains("destination storage policy 'Custom'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("execution-local activity-result binding", exception.Message, StringComparison.Ordinal);
        Assert.Contains("DurableReference/resource-handle", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Conversion_fingerprints_are_behavioral_but_missing_legacy_plans_keep_the_legacy_shape()
    {
        var plan = resolver.Resolve(Type("Int32"), ValueRepresentation.TypedValue, Type("Int64"));
        var withPlan = Binding(plan);
        var differentPlan = Binding(resolver.Resolve(Type("Int16"), ValueRepresentation.TypedValue, Type("Int64")));
        var legacy = Binding(null);
        var alsoLegacy = Binding(null);
        var hasher = new WorkflowExecutableHasher();

        Assert.NotEqual(hasher.ComputeHash(Node(withPlan)), hasher.ComputeHash(Node(differentPlan)));
        Assert.Equal(hasher.ComputeHash(Node(legacy)), hasher.ComputeHash(Node(alsoLegacy)));
    }

    private static ValueTypeDescriptor Type(string alias, CollectionKind kind = CollectionKind.Single) => new(alias, kind);

    private static InputDefinition Input(string alias) => new(
        "value",
        "Value",
        new TypeReference(alias),
        StorageDriverType: "elsa.json",
        DisplayName: "Value",
        Category: null,
        IsNullable: false);

    private static RuntimeInputBinding Binding(ValueConversionPlan? plan) => new(
        "value",
        Type("Int64"),
        ValueProtectionPolicy.InstanceInline,
        RuntimeInputBindingSource.Literal,
        ValueEnvelope.Inline(Type("Int64"), System.Text.Json.JsonSerializer.SerializeToElement(1), ValueProtectionPolicy.InstanceInline),
        conversionPlan: plan);

    private static ExecutableNode Node(RuntimeInputBinding binding) => new(
        "node", "node", "test", "1",
        new RuntimeActivityDescriptor("test", "1", System.Text.Json.JsonSerializer.SerializeToElement(new { })),
        new Dictionary<string, RuntimeInputBinding> { ["value"] = binding },
        new Dictionary<string, RuntimeOutputCapture>(),
        new Dictionary<string, string>());

    private sealed record CustomerContract(string Name);
}
