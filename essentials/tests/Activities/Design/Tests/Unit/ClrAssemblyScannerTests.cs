using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Http.Activities;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Tests.ClrFixture;
using Elsa.Activities.Design.Tests.ClrIconFixture;
using Elsa.Activities.Runtime.Core;
using Elsa.Activities.Runtime.Core.Attributes;
using LegacyAttributes = Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using ParallelActivity = Elsa.Activities.Parallel.Activities.Parallel;
using Elsa.Testing;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>
/// Resilient-scan tests for <see cref="ClrAssemblyScanner"/>. Each case lays a
/// real folder of DLLs and asserts the scanner discovers activity-bearing assemblies, skips the
/// rest silently, and never aborts on an unreadable file.
/// </summary>
public sealed class ClrAssemblyScannerTests
{
    private static string CatalogHash(Type type)
    {
        using var stream = typeof(ClrAssemblyScannerTests).Assembly.GetManifestResourceStream("catalog-hash-vectors.json")
            ?? throw new InvalidOperationException("Missing independently hashed catalog projection fixtures.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateArray().Single(row => row.GetProperty("type").GetString() == type.FullName)
            .GetProperty("sha256").GetString()!;
    }

    private static ClrAssemblyScanner CreateScanner() =>
        new(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(), NullLogger<ClrAssemblyScanner>.Instance);

    private static ClrAssemblyScanner CreateScanner(ILogger<ClrAssemblyScanner> logger) =>
        new(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(), logger);

    [Fact]
    public void ImplementationOnlyActivity_IsExcludedWhileOrdinaryActivityRemainsDiscoverable()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(ImplementationOnlyFixtureActivity).Assembly);
        var models = CreateScanner().Scan(folder.Path);
        Assert.DoesNotContain(models, x => x.ActivityTypeKey == typeof(ImplementationOnlyFixtureActivity).FullName);
        Assert.DoesNotContain(models, x => x.ActivityTypeKey == typeof(ImplementationOnlyDerivedFixtureActivity).FullName);
        Assert.Contains(models, x => x.ActivityTypeKey == typeof(UnannotatedFixtureActivity).FullName);
    }

    [Fact]
    public void ActivityAssembly_IsDiscovered_WithResolvedVersions()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var models = CreateScanner().Scan(folder.Path);

        var byKey = models.ToDictionary(m => m.ActivityTypeKey, m => m.Version);
        Assert.Equal("2.1.0", byKey[typeof(UnannotatedFixtureActivity).FullName!]);
        Assert.Equal("3.0.0", byKey[typeof(VersionedFixtureActivity).FullName!]);
    }

    [Fact]
    public void TriggerActivityAttribute_DoesNotMutatePersistedCatalogExecutionType()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(TriggerFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(TriggerFixtureActivity).FullName);

        Assert.Equal(ActivityExecutionType.Action, model.ExecutionType);
    }

    [Fact]
    public void HttpEndpoint_ReconcilesWithDeclaredIdentityAndStableExecutionType()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(HttpEndpoint).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == "Elsa.HttpEndpoint");

        Assert.Equal("Elsa.HttpEndpoint", model.ActivityTypeKey);
        Assert.Equal(ActivityExecutionType.Action, model.ExecutionType);

        var supportedMethods = model.Inputs.Single(input => input.Name == nameof(HttpEndpoint.SupportedMethods));
        Assert.Equal(ActivityInputUIHints.CheckList, supportedMethods.UiHint);
        AssertOptions(
            supportedMethods,
            ("GET", "\"GET\""),
            ("POST", "\"POST\""),
            ("PUT", "\"PUT\""),
            ("HEAD", "\"HEAD\""),
            ("DELETE", "\"DELETE\""));
    }

    // Spec 1256 FR-002 to FR-004: the catalog shows the defaults the kernel uses when the inputs are not set.
    [Fact]
    public void Http_activities_show_the_kernels_defaults()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(HttpEndpoint).Assembly);
        var models = CreateScanner().Scan(folder.Path);

        var timeout = InputFor<SendHttpRequest>(models, nameof(SendHttpRequest.Timeout)).DefaultValue!.Value;
        Assert.Equal(TimeSpan.FromSeconds(60), TimeSpan.Parse(timeout.GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(JsonValueKind.False, InputFor<HttpEndpoint>(models, nameof(HttpEndpoint.CanStartWorkflow)).DefaultValue!.Value.ValueKind);
        Assert.Equal("[\"GET\"]", InputFor<HttpEndpoint>(models, nameof(HttpEndpoint.SupportedMethods)).DefaultValue!.Value.GetRawText());
    }

    [Fact]
    public void CollectionTypedInputs_CarryElementAliasAndCollectionKind()
    {
        // Issue #924: a collection-typed input must report its element type alias plus collection kind so the
        // authoring catalog can render a list editor instead of a scalar box. ExpectedStatusCodes (ICollection<int>)
        // and SupportedMethods (ICollection<string>) both decompose to a List of their element alias.
        using var httpFolder = TempAssemblyFolder.WithCopyOf(typeof(SendHttpRequest).Assembly);
        var models = CreateScanner().Scan(httpFolder.Path);

        var expectedStatusCodes = InputFor<SendHttpRequest>(models, nameof(SendHttpRequest.ExpectedStatusCodes));
        Assert.Equal("Int32", expectedStatusCodes.Type.Alias);
        Assert.Equal(CollectionKind.List, expectedStatusCodes.Type.CollectionKind);

        var supportedMethods = InputFor<HttpEndpoint>(models, nameof(HttpEndpoint.SupportedMethods));
        Assert.Equal("String", supportedMethods.Type.Alias);
        Assert.Equal(CollectionKind.List, supportedMethods.Type.CollectionKind);
    }

    public static TheoryData<Type, string> StableTriggerCatalogHashes => new()
    {
        { typeof(TriggerFixtureActivity), CatalogHash(typeof(TriggerFixtureActivity)) },
        // Approved UX wording change: Start new workflows plus its help text.
        // Spec 1208 FR-012a: SendHttpRequest's dynamic outcomes record that every completion selects one.
        // Spec 1228 schema2 and the S-9 descriptor baseline are pinned by independent literal catalog projections.
        { typeof(HttpEndpoint), CatalogHash(typeof(HttpEndpoint)) }
    };

    [Theory]
    [MemberData(nameof(StableTriggerCatalogHashes))]
    public void TriggerAnnotation_PreservesSameVersionActionCatalogHash(Type activityType, string expectedHash)
    {
        using var folder = TempAssemblyFolder.WithCopyOf(activityType.Assembly);
        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == CatalogKey(activityType));
        var version = CatalogVersion(model, model, activityType.Assembly);

        Assert.Equal(ActivityExecutionType.Action, version.ExecutionType);
        Assert.True(expectedHash == version.Hash, $"First-stable hash freeze: changes require an explicit identity/migration decision. Expected '{expectedHash}', actual '{version.Hash}'.");
    }

    [Fact]
    public void RefusesSecretBinding_DoesNotReachTheCatalogOrItsHash()
    {
        // Publication reads [RefusesSecretBinding] by reflection; the scanner never writes it, so
        // annotating a built-in changes no catalog hash. The two fixtures differ only by the declarations and their
        // names (type name and display name), so once the name is normalized every scanned field that feeds the catalog
        // hash, the descriptor included, must be identical.
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(SecretRefusingFixtureActivity).Assembly);
        var models = CreateScanner().Scan(folder.Path);
        var refusing = models.Single(model => model.ActivityTypeKey == typeof(SecretRefusingFixtureActivity).FullName);
        var accepting = models.Single(model => model.ActivityTypeKey == typeof(SecretAcceptingFixtureActivity).FullName);

        Assert.Equal(
            JsonSerializer.Serialize(accepting),
            JsonSerializer.Serialize(refusing).Replace("Refusing", "Accepting", StringComparison.Ordinal));
        Assert.Equal(
            CatalogVersion(accepting, accepting, typeof(SecretAcceptingFixtureActivity).Assembly).Hash,
            CatalogVersion(accepting, refusing, typeof(SecretRefusingFixtureActivity).Assembly).Hash);
    }

    [Fact]
    public void SensitivityDeclaration_IsRead_AndACredentialIsAlsoSensitive()
    {
        // The flags reach the catalog only where declared; an undeclared input keeps both null, and a
        // credential declared without IsSensitive is normalized to sensitive.
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(SensitivityFixtureActivity).Assembly);
        var inputs = CreateScanner().Scan(folder.Path)
            .Single(model => model.ActivityTypeKey == typeof(SensitivityFixtureActivity).FullName)
            .Inputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);

        Assert.Equal((true, null), Flags(inputs[nameof(SensitivityFixtureActivity.Note)]));
        Assert.Equal((true, true), Flags(inputs[nameof(SensitivityFixtureActivity.ApiKey)]));
        Assert.Equal((null, null), Flags(inputs[nameof(SensitivityFixtureActivity.Label)]));
        Assert.Equal((null, null), Flags(inputs[nameof(SensitivityFixtureActivity.Echoed)]));

        static (bool? IsSensitive, bool? IsCredential) Flags(InputDefinition input) => (input.IsSensitive, input.IsCredential);
    }

    public static TheoryData<Type, string> UndeclaredCatalogHashes => new()
    {
        // These inputs still declare no sensitivity metadata. Their complete catalog projection is independently pinned.
        // ComplexInputFixtureActivity declares input tiers, which are hashed, so its snapshot moves
        // with this PR rather than throwing on re-reconcile.
        // Spec 1228 provider schema2 plus the S-9 descriptor baseline use the retained catalog projection goldens.
        { typeof(PlainFixtureActivity), CatalogHash(typeof(PlainFixtureActivity)) },
        { typeof(ComplexInputFixtureActivity), CatalogHash(typeof(ComplexInputFixtureActivity)) }
    };

    [Theory]
    [MemberData(nameof(UndeclaredCatalogHashes))]
    public void UndeclaredInputs_SerializeWithoutSensitivityMembers_AndKeepTheirCatalogHash(Type activityType, string expectedHash)
    {
        using var folder = TempAssemblyFolder.WithCopyOf(activityType.Assembly);
        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == CatalogKey(activityType));

        var json = JsonSerializer.Serialize(model.Inputs);
        Assert.DoesNotContain(nameof(InputDefinition.IsSensitive), json, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(InputDefinition.IsCredential), json, StringComparison.Ordinal);
        var actualHash = CatalogVersion(model, model, activityType.Assembly).Hash;
        Assert.True(expectedHash == actualHash, $"First-stable hash freeze: changes require an explicit identity/migration decision. Expected '{expectedHash}', actual '{actualHash}'.");
    }

    [Theory]
    [InlineData(typeof(CredentialWithDefaultFixtureActivity), "default value")]
    [InlineData(typeof(CredentialOnCheckpointParticipantFixtureActivity), "checkpoint participant")]
    [InlineData(typeof(CredentialRefusingSecretFixtureActivity), "[RefusesSecretBinding]")]
    [InlineData(typeof(NonStringCredentialFixtureActivity), "'System.Int32' could never be bound")]
    public void CredentialDeclaration_ThatCouldNeverBeBound_IsRefusedNamingTypeAndInput(Type activityType, string reason)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => BuildModelReflectionOnly(activityType));

        Assert.Contains($"'{activityType.FullName}.ApiKey'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates the catalog version reconciliation would store, taking its identity (type key, descriptor) from
    /// <paramref name="identity"/> and its scanned content (inputs, outputs, facets) from <paramref name="content"/>.
    /// </summary>
    private static IActivityDefinitionVersion CatalogVersion(
        ActivityVersionReconciliationModel identity,
        ActivityVersionReconciliationModel content,
        Assembly assembly)
    {
        var identityGenerator = new TestIdentityGenerator();
        var definition = new ActivityDefinitionFactory(identityGenerator).Create(
            identity.ActivityTypeKey,
            identity.Category ?? string.Empty,
            identity.DisplayName,
            identity.Description,
            "stable-definition-id");
        return new ActivityDefinitionVersionFactory(identityGenerator, new DefaultActivityDefinitionHasher()).Create(
            definition,
            identity.Version,
            identity.ProviderKey,
            identity.ProviderSchemaVersion,
            identity.ConsumerKey,
            identity.ConsumerSchemaVersion,
            JsonSerializer.SerializeToElement(identity.Descriptor, identity.Descriptor.GetType(), Elsa.Serialization.Core.JsonBaseline.Options),
            "CLR",
            assembly.GetName().Name!,
            content.Inputs,
            content.Outputs,
            content.DesignFacets,
            content.ExecutionType,
            "stable-version-id");
    }

    [Fact]
    public void SelfDeclaredRequiredInput_MapsIsRequired()
    {
        // Guards the pre-existing (previously unasserted) self-declared [Required] → IsRequired mapping
        // so the base-chain refactor (issue #417 item 3) provably preserves it.
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var input = InputFor<UnannotatedFixtureActivity>(CreateScanner().Scan(folder.Path), nameof(UnannotatedFixtureActivity.Message));

        Assert.True(input.IsRequired);
    }

    [Fact]
    public void CSharpRequiredMember_MapsIsRequired()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(RequiredKeywordFixtureActivity).Assembly);

        var input = InputFor<RequiredKeywordFixtureActivity>(
            CreateScanner().Scan(folder.Path),
            nameof(RequiredKeywordFixtureActivity.Message));

        Assert.True(input.IsRequired);
    }

    [Fact]
    public void NullableReferenceMetadata_MapsIndependentlyFromRequiredness()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(RequiredKeywordFixtureActivity).Assembly);
        var models = CreateScanner().Scan(folder.Path);

        var nonNullableRequired = InputFor<RequiredKeywordFixtureActivity>(
            models,
            nameof(RequiredKeywordFixtureActivity.Message));
        var nullableOptional = InputFor<RequiredKeywordFixtureActivity>(
            models,
            nameof(RequiredKeywordFixtureActivity.OptionalNote));
        var nullableRequired = InputFor<RequiredKeywordFixtureActivity>(
            models,
            nameof(RequiredKeywordFixtureActivity.RequiredNullableNote));
        var nullableValue = InputFor<RequiredKeywordFixtureActivity>(
            models,
            nameof(RequiredKeywordFixtureActivity.OptionalCount));

        Assert.True(nonNullableRequired.IsRequired);
        Assert.False(nonNullableRequired.IsNullable);
        Assert.False(nullableOptional.IsRequired);
        Assert.True(nullableOptional.IsNullable);
        Assert.True(nullableRequired.IsRequired);
        Assert.True(nullableRequired.IsNullable);
        Assert.False(nullableValue.IsRequired);
        Assert.True(nullableValue.IsNullable);
        Assert.Equal("Int32?", nullableValue.Type.Alias);
    }

    [Fact]
    public void InheritedRequiredInput_MapsIsRequired()
    {
        // The derived activity re-declares its input with `new` and no [Required]; the attribute lives
        // only on the base declaration. The reflection-only scanner reads the attribute-less derived
        // declaration first, so it must walk the base-property chain to find [Required] (issue #417 item 3).
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var inputs = InputsFor<InheritsRequiredFixtureActivity>(CreateScanner().Scan(folder.Path), nameof(RequiredInputBaseActivity.InheritedRequired));

        // Whatever the scanner surfaces for the hidden/new pair, the inherited [Required] must win.
        Assert.All(inputs, input => Assert.True(input.IsRequired));
        Assert.NotEmpty(inputs);
    }

    [Fact]
    public void ActivityInputAttribute_MapsOrderAndDefaultMetadata()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(ComplexInputFixtureActivity).FullName);
        var inputs = model.Inputs.ToDictionary(i => i.Name, StringComparer.Ordinal);

        Assert.Equal(10, inputs[nameof(ComplexInputFixtureActivity.Mode)].Order);
        Assert.Equal("Simple", inputs[nameof(ComplexInputFixtureActivity.Mode)].Category);
        Assert.Equal("Auto", inputs[nameof(ComplexInputFixtureActivity.Mode)].DefaultValue?.GetString());
        Assert.Equal("Literal", inputs[nameof(ComplexInputFixtureActivity.Mode)].DefaultSyntax);
        Assert.Equal(ActivityInputTiers.Essential, inputs[nameof(ComplexInputFixtureActivity.Mode)].Tier);
        Assert.Equal(20, inputs[nameof(ComplexInputFixtureActivity.Payload)].Order);
        Assert.Null(inputs[nameof(ComplexInputFixtureActivity.Payload)].Category);
        Assert.Equal(ActivityInputTiers.Optional, inputs[nameof(ComplexInputFixtureActivity.Payload)].Tier);
        Assert.Equal(30, inputs[nameof(ComplexInputFixtureActivity.Label)].Order);
        Assert.Null(inputs[nameof(ComplexInputFixtureActivity.Label)].Tier);
        Assert.Equal(ActivityInputTiers.Setting, inputs[nameof(ComplexInputFixtureActivity.Count)].Tier);
    }

    [Fact]
    public void InputDisplayName_IsHumanized_WhenNotExplicitlyAuthored()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(DisplayNameFixtureActivity).Assembly);

        var input = InputFor<DisplayNameFixtureActivity>(
            CreateScanner().Scan(folder.Path),
            nameof(DisplayNameFixtureActivity.ExpectedStatusCodes));

        Assert.Equal("Expected Status Codes", input.DisplayName);
        Assert.Null(input.Description);
    }

    [Fact]
    public void InputDisplayNameAndDescription_AreRespected_WhenAuthored()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(DisplayNameFixtureActivity).Assembly);

        var input = InputFor<DisplayNameFixtureActivity>(
            CreateScanner().Scan(folder.Path),
            nameof(DisplayNameFixtureActivity.ContentType));

        Assert.Equal("Custom Label", input.DisplayName);
        Assert.Equal("A hand-authored description.", input.Description);
    }

    [Fact]
    public void OutputDisplayName_IsHumanized_WhenNotExplicitlyAuthored()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(DisplayNameFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(DisplayNameFixtureActivity).FullName);
        var output = model.Outputs.Single(o => o.Name == nameof(DisplayNameFixtureResult.ResponseStatusCode));

        Assert.Equal("Response Status Code", output.DisplayName);
    }

    [Fact]
    public void ActivityDisplayName_IsHumanizedTypeName()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(DisplayNameFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(DisplayNameFixtureActivity).FullName);

        Assert.Equal("Display Name Fixture Activity", model.DisplayName);
    }

    [Fact]
    public void Category_IsHumanized_FromAssemblySegment()
    {
        // The fixture assembly's last name segment ("ClrFixture") humanizes to "Clr Fixture", proving the
        // category resolver spaces PascalCase segments instead of emitting the raw token.
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(DisplayNameFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(DisplayNameFixtureActivity).FullName);

        Assert.Equal("Clr Fixture", model.Category);
    }

    [Fact]
    public void Plain_typed_activity_maps_stable_input_and_result_projection_keys()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(PlainFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == typeof(PlainFixtureActivity).FullName);
        var input = Assert.Single(model.Inputs);
        var output = Assert.Single(model.Outputs);

        Assert.Equal("message", input.ReferenceKey);
        Assert.Equal(nameof(PlainFixtureActivity.Message), input.Name);
        Assert.True(input.IsRequired);
        Assert.Equal("length", output.ReferenceKey);
        Assert.Equal(nameof(PlainFixtureResult.Length), output.Name);
        Assert.True(output.IsRequired);
    }

    [Fact]
    public void ActivityInputAttribute_ParsesIntegerDefaultAsNumber()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var input = InputFor<ComplexInputFixtureActivity>(CreateScanner().Scan(folder.Path), nameof(ComplexInputFixtureActivity.Count));

        Assert.Equal(40, input.Order);
        Assert.Equal(JsonValueKind.Number, input.DefaultValue?.ValueKind);
        Assert.Equal(1, input.DefaultValue?.GetInt32());
        Assert.Equal("Literal", input.DefaultSyntax);
    }

    [Theory]
    [InlineData(nameof(JsonDefaultFixtureActivity.Element), "{}")]
    [InlineData(nameof(JsonDefaultFixtureActivity.NullableElement), "{\"a\":1}")]
    [InlineData(nameof(JsonDefaultFixtureActivity.Node), "[1,2]")]
    [InlineData(nameof(JsonDefaultFixtureActivity.Object), "{}")]
    [InlineData(nameof(JsonDefaultFixtureActivity.Array), "[]")]
    [InlineData(nameof(JsonDefaultFixtureActivity.Methods), "[\"GET\"]")]
    [InlineData(nameof(JsonDefaultFixtureActivity.Numbers), "[1,2]")]
    public void ActivityInputAttribute_ParsesJsonTypedDefaultAsJson(string inputName, string expectedJson)
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var input = InputFor<JsonDefaultFixtureActivity>(CreateScanner().Scan(folder.Path), inputName);

        Assert.Equal(expectedJson, input.DefaultValue?.GetRawText());
    }

    [Fact]
    public void Nullable_scalar_defaults_use_the_underlying_metadata_type_without_accepting_quoted_numbers()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(NullableDefaultFixtureActivity).Assembly);
        var models = CreateScanner().Scan(folder.Path);
        var enabled = InputFor<NullableDefaultFixtureActivity>(models, nameof(NullableDefaultFixtureActivity.Enabled)).DefaultValue!.Value;
        var count = InputFor<NullableDefaultFixtureActivity>(models, nameof(NullableDefaultFixtureActivity.Count)).DefaultValue!.Value;
        var multiplier = InputFor<NullableDefaultFixtureActivity>(models, nameof(NullableDefaultFixtureActivity.Multiplier)).DefaultValue!.Value;
        var quoted = InputFor<NullableDefaultFixtureActivity>(models, nameof(NullableDefaultFixtureActivity.QuotedMultiplier)).DefaultValue!.Value;

        Assert.Equal(JsonValueKind.True, enabled.ValueKind);
        Assert.Equal(7, count.GetInt32());
        Assert.Equal(2.5, multiplier.GetDouble());
        Assert.Equal(JsonValueKind.String, quoted.ValueKind);
        Assert.ThrowsAny<Exception>(() => Elsa.Serialization.Core.JsonConversionContract.Deserialize<double?>(quoted));
    }

    [Theory]
    [InlineData(nameof(JsonDefaultFixtureActivity.NotJson), "not json")]
    [InlineData(nameof(JsonDefaultFixtureActivity.Text), "{}")]
    [InlineData(nameof(JsonDefaultFixtureActivity.NotArray), "GET")]
    [InlineData(nameof(JsonDefaultFixtureActivity.ObjectText), "[\"GET\"]")]
    public void ActivityInputAttribute_KeepsStringDefault_WhenInputIsNotJsonOrDefaultIsNotJson(string inputName, string expected)
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var input = InputFor<JsonDefaultFixtureActivity>(CreateScanner().Scan(folder.Path), inputName);

        Assert.Equal(JsonValueKind.String, input.DefaultValue?.ValueKind);
        Assert.Equal(expected, input.DefaultValue?.GetString());
    }

    [Fact]
    public void InheritedActivityInputAttribute_MapsMetadata()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var inputs = InputsFor<InheritsRequiredFixtureActivity>(CreateScanner().Scan(folder.Path), nameof(RequiredInputBaseActivity.InheritedRequired));

        Assert.All(inputs, input =>
        {
            Assert.Equal(42, input.Order);
            Assert.Equal("Advanced", input.Category);
            Assert.Equal("inherited-default", input.DefaultValue?.GetString());
            Assert.Equal("Literal", input.DefaultSyntax);
        });
        Assert.NotEmpty(inputs);
    }

    [Fact]
    public void ActivityInputOptions_MapStaticTypedEnumAndProviderMetadata()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(InputOptionsFixtureActivity).Assembly);
        var models = CreateScanner().Scan(folder.Path);

        var color = InputFor<InputOptionsFixtureActivity>(models, nameof(InputOptionsFixtureActivity.Color));
        Assert.Equal(ActivityInputUIHints.Dropdown, color.UiHint);
        AssertOptions(color, ("red", "\"red\""), ("green", "\"green\""));

        var priority = InputFor<InputOptionsFixtureActivity>(models, nameof(InputOptionsFixtureActivity.Priority));
        AssertOptions(priority, ("Low", "1"), ("High", "10"));

        var mode = InputFor<InputOptionsFixtureActivity>(models, nameof(InputOptionsFixtureActivity.Mode));
        AssertOptions(mode, ("Automatic", "\"Auto\""), ("Disabled", "\"Off\""));

        var enabled = InputFor<InputOptionsFixtureActivity>(models, nameof(InputOptionsFixtureActivity.Enabled));
        AssertOptions(enabled, ("Enabled", "true"), ("Disabled", "false"));

        var boundaries = InputFor<InputOptionsFixtureActivity>(models, nameof(InputOptionsFixtureActivity.JsSafeIntegerBoundary));
        AssertOptions(
            boundaries,
            ("Minimum JS-safe integer", "-9007199254740991"),
            ("Maximum JS-safe integer", "9007199254740991"));

        var field = InputFor<InputOptionsFixtureActivity>(models, nameof(InputOptionsFixtureActivity.Field));
        var provider = field.UISpecifications!.Value.GetProperty("optionsProvider");
        Assert.Equal("fixture.fields", provider.GetProperty("key").GetString());
        Assert.Equal([nameof(InputOptionsFixtureActivity.Entity)], provider.GetProperty("dependsOn").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void ActivityInputOptions_InheritUntilNearestPropertyReplacesThem()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(InputOptionsFixtureActivity).Assembly);
        var models = CreateScanner().Scan(folder.Path);

        AssertOptions(
            InputFor<InheritedInputOptionsFixtureActivity>(models, nameof(InheritedInputOptionsFixtureActivity.Choice)),
            ("base-a", "\"base-a\""),
            ("base-b", "\"base-b\""));
        AssertOptions(
            InputFor<ReplacedInputOptionsFixtureActivity>(models, nameof(ReplacedInputOptionsFixtureActivity.Choice)),
            ("Derived first", "2"),
            ("Derived second", "3"));
    }

    [Theory]
    [InlineData(typeof(ConflictingOptionsActivity), nameof(ConflictingOptionsActivity.Value), "conflicting")]
    [InlineData(typeof(DuplicateOptionsActivity), nameof(DuplicateOptionsActivity.Value), "duplicate")]
    [InlineData(typeof(BlankOptionActivity), nameof(BlankOptionActivity.Value), "blank")]
    [InlineData(typeof(IncompatibleOptionActivity), nameof(IncompatibleOptionActivity.Value), "compatible")]
    [InlineData(typeof(UnknownDependencyActivity), nameof(UnknownDependencyActivity.Value), "dependency")]
    [InlineData(typeof(DependenciesWithoutProviderActivity), nameof(DependenciesWithoutProviderActivity.Value), "provider")]
    [InlineData(typeof(UnsafePositiveIntegerOptionActivity), nameof(UnsafePositiveIntegerOptionActivity.Value), "safe integer")]
    [InlineData(typeof(UnsafeNegativeIntegerOptionActivity), nameof(UnsafeNegativeIntegerOptionActivity.Value), "safe integer")]
    [InlineData(typeof(NonFiniteOptionActivity), nameof(NonFiniteOptionActivity.Value), "finite")]
    [InlineData(typeof(NumericDuplicateOptionsActivity), nameof(NumericDuplicateOptionsActivity.Value), "duplicate")]
    public void InvalidActivityInputOptions_AreRejectedWithInputIdentity(Type activityType, string inputName, string expectedMessage)
    {
        var property = activityType.GetProperty(inputName)!;
        var exception = Assert.Throws<InvalidOperationException>(() => InvokeReadActivityInputMetadata(property, property.PropertyType, activityType));

        Assert.Contains(activityType.FullName!, exception.Message, StringComparison.Ordinal);
        Assert.Contains(inputName, exception.Message, StringComparison.Ordinal);
        Assert.Contains(expectedMessage, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string CatalogKey(Type type) => type.GetCustomAttribute<LegacyAttributes.ActivityAttribute>(inherit: false)?.Type ?? type.FullName!;

    private static InputDefinition InputFor<TActivity>(IReadOnlyList<ActivityVersionReconciliationModel> models, string inputName) =>
        models.Single(m => m.ActivityTypeKey == CatalogKey(typeof(TActivity))).Inputs.Single(i => i.Name == inputName);

    private static IReadOnlyList<InputDefinition> InputsFor<TActivity>(IReadOnlyList<ActivityVersionReconciliationModel> models, string inputName) =>
        models.Single(m => m.ActivityTypeKey == CatalogKey(typeof(TActivity))).Inputs.Where(i => i.Name == inputName).ToList();

    private static void AssertOptions(InputDefinition input, params (string Label, string RawValue)[] expected)
    {
        var options = input.UISpecifications!.Value.GetProperty("options").EnumerateArray().ToArray();
        Assert.Equal(expected.Length, options.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i].Label, options[i].GetProperty("label").GetString());
            Assert.Equal(expected[i].RawValue, options[i].GetProperty("value").GetRawText());
        }
    }

    /// <summary>
    /// Builds one fixture type's catalog model the way a scan does, through a reflection-only load of its assembly. The
    /// invalid credential fixtures are abstract, which keeps them out of every scan of the fixture assembly.
    /// </summary>
    private static ActivityVersionReconciliationModel BuildModelReflectionOnly(Type activityType)
    {
        var scanner = CreateScanner();
        var assemblyPath = activityType.Assembly.Location;
        using var context = new MetadataLoadContext(new PathAssemblyResolver(InvokeBuildResolverPaths(scanner, [assemblyPath])));
        var assembly = context.LoadFromAssemblyPath(assemblyPath);
        var method = typeof(ClrAssemblyScanner).GetMethod("BuildModel", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingMethodException(nameof(ClrAssemblyScanner), "BuildModel");

        try
        {
            return (ActivityVersionReconciliationModel)method.Invoke(scanner, [assembly.GetType(activityType.FullName!, throwOnError: true), assembly])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private static object InvokeReadActivityInputMetadata(PropertyInfo property, Type valueType, Type activityType)
    {
        var method = typeof(ClrAssemblyScanner).GetMethod("ReadActivityInputMetadata", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(nameof(ClrAssemblyScanner), "ReadActivityInputMetadata");
        var inputNames = activityType.GetProperties().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);

        try
        {
            return method.Invoke(null, [property, valueType, inputNames, activityType.FullName!])!;
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }

    private abstract class ConflictingOptionsActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput(Options = ["one"])]
        [LegacyAttributes.ActivityInputOption("Two", "two")]
        public string Value { get; set; } = null!;
    }

    private abstract class DuplicateOptionsActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput]
        [LegacyAttributes.ActivityInputOption("One", 1)]
        [LegacyAttributes.ActivityInputOption("Also one", 1)]
        public int Value { get; set; }
    }

    private abstract class BlankOptionActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput(Options = [""])]
        public string Value { get; set; } = null!;
    }

    private abstract class IncompatibleOptionActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput]
        [LegacyAttributes.ActivityInputOption("Wrong", true)]
        public int Value { get; set; }
    }

    private abstract class UnknownDependencyActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput(OptionsProvider = "fixture", OptionsProviderDependencies = ["Missing"])]
        public string Value { get; set; } = null!;
    }

    private abstract class DependenciesWithoutProviderActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput(OptionsProviderDependencies = [nameof(Other)])]
        public string Value { get; set; } = null!;

        [LegacyAttributes.ActivityInput]
        public string Other { get; set; } = null!;
    }

    private abstract class UnsafePositiveIntegerOptionActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput]
        [LegacyAttributes.ActivityInputOption("Unsafe", 9007199254740992L)]
        public long Value { get; set; }
    }

    private abstract class UnsafeNegativeIntegerOptionActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput]
        [LegacyAttributes.ActivityInputOption("Unsafe", -9007199254740992L)]
        public long Value { get; set; }
    }

    private abstract class NonFiniteOptionActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput]
        [LegacyAttributes.ActivityInputOption("Infinite", double.PositiveInfinity)]
        public double Value { get; set; }
    }

    private abstract class NumericDuplicateOptionsActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput]
        [LegacyAttributes.ActivityInputOption("Integer", 1)]
        [LegacyAttributes.ActivityInputOption("Floating point", 1.0)]
        public double Value { get; set; }
    }

    [Fact]
    public void DecimalOption_MustRoundTripExactlyThroughDouble()
    {
        var method = typeof(ClrAssemblyScanner).GetMethod("ValidateNumericFidelity", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(nameof(ClrAssemblyScanner), "ValidateNumericFidelity");

        var exception = Assert.Throws<TargetInvocationException>(() =>
            method.Invoke(null, [0.1000000000000000000000000001m, typeof(decimal), typeof(DecimalFidelityActivity).FullName!, nameof(DecimalFidelityActivity.Value)]));

        var error = Assert.IsType<InvalidOperationException>(exception.InnerException);
        Assert.Contains("round-trip", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(nameof(DecimalFidelityActivity.Value), error.Message, StringComparison.Ordinal);
    }

    private abstract class DecimalFidelityActivity : Elsa.Activities.Runtime.Core.Models.Activity
    {
        [LegacyAttributes.ActivityInput]
        public decimal Value { get; set; }
    }

    [Fact]
    public void ApplicationOutputFolder_DiscoversPrimitiveActivities()
    {
        var models = CreateScanner().Scan(AppContext.BaseDirectory);

        Assert.Contains(models, m => m.ActivityTypeKey == "Elsa.WriteLine");
    }

    [Fact]
    public void ControlFlowAssembly_DiscoversParallelActivity()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(ParallelActivity).Assembly);

        var models = CreateScanner().Scan(folder.Path);

        Assert.Contains(models, model => model.ActivityTypeKey == "Elsa.Parallel");
    }

    [Fact]
    public void StructureAttributes_MapToDesignFacet()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(StructuredFixtureActivity).FullName);
        var facet = Assert.Single(model.DesignFacets);
        var output = Assert.Single(model.Outputs);

        Assert.Equal("summary", output.ReferenceKey);
        Assert.Equal(nameof(StructuredFixtureResult.Summary), output.Name);

        Assert.Equal("fixture.structure", facet.Kind);
        Assert.Equal("1.0.0", facet.SchemaVersion);

        var payload = facet.Payload;
        Assert.Equal("sequence", payload.GetProperty("mode").GetString());
        Assert.True(payload.GetProperty("supportsScopedVariables").GetBoolean());

        var slots = payload.GetProperty("slots").EnumerateArray().ToArray();
        Assert.Equal(2, slots.Length);
        Assert.Contains(slots, slot =>
            slot.GetProperty("name").GetString() == "Fixture.Activities" &&
            slot.GetProperty("property").GetString() == "activities" &&
            slot.GetProperty("cardinality").GetString() == ActivityChildSlotCardinalities.Many);
        Assert.Contains(slots, slot =>
            slot.GetProperty("name").GetString() == "Fixture.Body" &&
            slot.GetProperty("property").GetString() == "body" &&
            slot.GetProperty("cardinality").GetString() == ActivityChildSlotCardinalities.Single);

        var initialPayload = payload.GetProperty("initialPayload");
        Assert.Equal(JsonValueKind.Array, initialPayload.GetProperty("activities").ValueKind);
        Assert.Equal(JsonValueKind.Null, initialPayload.GetProperty("body").ValueKind);
    }

    [Fact]
    public void ActivityOutcomeAttributes_MapToDesignFacetPorts()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(OutcomeFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(OutcomeFixtureActivity).FullName);
        var facet = model.DesignFacets.Single(f => f.Kind == "elsa.outcomes");

        Assert.Equal("1", facet.SchemaVersion);
        var ports = facet.Payload.GetProperty("ports").EnumerateArray().ToArray();
        var portNames = ports.Select(p => p.GetProperty("name").GetString()).ToArray();
        Assert.Equal(new[] { "Done", "Success", "Failed" }, portNames);
        Assert.All(ports, p => Assert.Equal("outcome", p.GetProperty("type").GetString()));
    }

    [Fact]
    public void InheritedOutcomeAttributes_CollectedFromBaseChain()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(InheritedOutcomeFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(InheritedOutcomeFixtureActivity).FullName);
        var facet = model.DesignFacets.Single(f => f.Kind == "elsa.outcomes");
        var portNames = facet.Payload.GetProperty("ports").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString())
            .ToArray();

        Assert.Contains("DerivedOutcome", portNames);
        Assert.Contains("Done", portNames);
        Assert.Contains("BaseOutcome", portNames);
    }

    [Theory]
    [InlineData(typeof(Inline))]
    [InlineData(typeof(Elsa.Activities.Graph.Runtime.Activities.Complete))]
    public void NativeBlockCompletionProof_UsesExplicitProductionOutcomeMetadata(Type activityType)
    {
        using var folder = TempAssemblyFolder.WithCopyOf(activityType.Assembly);
        var model = Assert.Single(CreateScanner().Scan(folder.Path), item => item.ActivityTypeKey == CatalogKey(activityType));
        var facet = Assert.Single(model.DesignFacets, item => item.Kind == "elsa.outcomes");
        Assert.Equal("1", facet.SchemaVersion);
        var completion = Assert.Single(facet.Payload.GetProperty("ports").EnumerateArray());
        Assert.Equal("Done", completion.GetProperty("name").GetString());
        Assert.Equal("outcome", completion.GetProperty("type").GetString());
        Assert.False(facet.Payload.TryGetProperty("dynamicOutcomes", out _));
    }

    [Fact]
    public void PaletteHints_AreReadWithoutExecutingAttributeConstructors()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(PaletteFixtureActivity).Assembly);
        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == typeof(PaletteFixtureActivity).FullName);
        var facet = Assert.Single(model.DesignFacets, candidate => candidate.Kind == "elsa.activity-palette");
        Assert.Equal("1", facet.SchemaVersion);
        Assert.Equal("bpmn", facet.Payload.GetProperty("containerModes")[0].GetString());
        Assert.Equal("Bpmn.Activities", facet.Payload.GetProperty("slotIds")[0].GetString());
        Assert.Equal("Acme.Owner", facet.Payload.GetProperty("ancestorActivityTypes")[0].GetString());
        Assert.Equal("activity-definition-graph", facet.Payload.GetProperty("resourceKinds")[0].GetString());
        Assert.Equal("Use in a BPMN scope.", facet.Payload.GetProperty("description").GetString());
    }

    [Theory]
    [InlineData(typeof(LucideIconFixtureActivity), "Rocket")]
    [InlineData(typeof(KebabLucideIconFixtureActivity), "git-branch")]
    [InlineData(typeof(AssetIconFixtureActivity), "asset:Acme.Slack/icons/slack.svg")]
    [InlineData(typeof(ExtensionIconFixtureActivity), "ext:slack")]
    [InlineData(typeof(InheritedIconFixtureActivity), "Boxes")]
    public void ActivityIcon_MapsToDesignFacet(Type activityType, string expectedIcon)
    {
        using var folder = TempAssemblyFolder.WithCopyOf(activityType.Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == CatalogKey(activityType));
        var facet = Assert.Single(model.DesignFacets, candidate => candidate.Kind == ActivityIconName.FacetKind);

        Assert.Equal(ActivityIconName.FacetSchemaVersion, facet.SchemaVersion);
        Assert.Equal(expectedIcon, facet.Payload.GetProperty(ActivityIconName.PayloadProperty).GetString());
    }

    [Fact]
    public void ReplacesActivityType_IsRecordedTrimmedDistinctAndSorted()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(ReplacingFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == typeof(ReplacingFixtureActivity).FullName);
        var facet = Assert.Single(model.DesignFacets, candidate => candidate.Kind == ClrAssemblyScanner.ReplacedActivityTypesFacetKind);

        Assert.Equal("1", facet.SchemaVersion);
        Assert.Equal(
            ["Acme.Legacy.SendInvoice", "Acme.SendInvoice"],
            facet.Payload.GetProperty("typeNames").EnumerateArray().Select(name => name.GetString()));
        Assert.False(facet.Payload.TryGetProperty("ports", out _));
    }

    [Theory]
    [InlineData(typeof(DerivedFromReplacingFixtureActivity))]
    [InlineData(typeof(LucideIconFixtureActivity))]
    public void ReplacesActivityType_IsNotInheritedAndAbsentWithoutADeclaration(Type activityType)
    {
        // No facet means the activity's catalog content, and so its hash, is what it was before the attribute existed.
        using var folder = TempAssemblyFolder.WithCopyOf(activityType.Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == CatalogKey(activityType));

        Assert.DoesNotContain(model.DesignFacets, facet => facet.Kind == ClrAssemblyScanner.ReplacedActivityTypesFacetKind);
    }

    [Fact]
    public void ReplacesActivityType_RefusesABlankName() =>
        Assert.Throws<ArgumentException>(() => new ReplacesActivityTypeAttribute(" "));

    [Fact]
    public void ActivityIconFacet_IsExcludedFromTheCatalogHash()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(LucideIconFixtureActivity).Assembly);
        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == typeof(LucideIconFixtureActivity).FullName);
        Assert.Contains(model.DesignFacets, facet => facet.Kind == ActivityIconName.FacetKind);

        var withIcon = CatalogVersion(model, model, typeof(LucideIconFixtureActivity).Assembly);
        var withoutIcon = CatalogVersion(
            model,
            model with { DesignFacets = model.DesignFacets.Where(facet => facet.Kind != ActivityIconName.FacetKind).ToArray() },
            typeof(LucideIconFixtureActivity).Assembly);

        Assert.Equal(withoutIcon.Hash, withIcon.Hash);
    }

    public static TheoryData<Type, string> BuiltInCatalogHashGoldens => new()
    {
        // These pins record the approved S-9 hash migration, including activities with no declared tier.
        // HttpEndpoint's version and ResponseMode default changed; SendHttpRequest
        // declares tiers; #3064 promotes only its Connection tier to Essential. Those catalog changes move
        // their snapshots with their owning changes. Icon facets are present
        // on the descriptors but excluded from descriptor hashes.
        // Approved UX wording change: Start new workflows plus its help text.
        // Spec 1208 FR-012a: SendHttpRequest's dynamic outcomes record that every completion selects one.
        // Spec 1228 schema2 and the S-9 descriptor baseline are pinned by independent literal catalog projections.
        // Regenerated in place before first stable (2026-12-09) for declarations made on purpose after the pin:
        // HttpEndpoint's upload inputs and File/Files outputs (spec 1247) and its RouteValues input, SendHttpRequest's
        // header element type (spec 1250), and the nullable Text of WriteLine and Method of SendHttpRequest.
        // Regenerated in place (2026-12-11, spec 1256): the kernel's defaults on HttpEndpoint's Start new workflows and
        // Supported methods and SendHttpRequest's Timeout, and SendHttpRequest's ResponseTooLarge outcome.
        { typeof(HttpEndpoint), CatalogHash(typeof(HttpEndpoint)) },
        { typeof(WriteLine), CatalogHash(typeof(WriteLine)) },
        { typeof(ParallelActivity), CatalogHash(typeof(ParallelActivity)) },
        { typeof(SendHttpRequest), CatalogHash(typeof(SendHttpRequest)) }
    };

    [Theory]
    [MemberData(nameof(BuiltInCatalogHashGoldens))]
    public void BuiltInDescriptorHashes_PinTheCatalogMigrationSnapshot(Type activityType, string expectedHash)
    {
        using var folder = TempAssemblyFolder.WithCopyOf(activityType.Assembly);
        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == CatalogKey(activityType));

        // Icons remain available as presentation metadata; the descriptor hash deliberately ignores them.
        Assert.Contains(model.DesignFacets, facet => facet.Kind == ActivityIconName.FacetKind);
        var actualHash = CatalogVersion(model, model, activityType.Assembly).Hash;
        Assert.True(expectedHash == actualHash, $"First-stable hash freeze: changes require an explicit identity/migration decision. Expected '{expectedHash}', actual '{actualHash}'.");
    }

    [Fact]
    public void BuiltInHttpActivities_DeclareTheObviousInputTiers()
    {
        using var httpFolder = TempAssemblyFolder.WithCopyOf(typeof(SendHttpRequest).Assembly);
        var send = CreateScanner().Scan(httpFolder.Path).Single(candidate => candidate.ActivityTypeKey == "Elsa.SendHttpRequest");
        var sendInputs = send.Inputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);

        Assert.Equal(ActivityInputTiers.Essential, sendInputs[nameof(SendHttpRequest.Url)].Tier);
        Assert.Equal(ActivityInputTiers.Essential, sendInputs[nameof(SendHttpRequest.Method)].Tier);
        Assert.Equal(ActivityInputTiers.Essential, sendInputs[nameof(SendHttpRequest.Content)].Tier);
        Assert.Equal(ActivityInputTiers.Optional, sendInputs[nameof(SendHttpRequest.ContentType)].Tier);
        Assert.Equal(ActivityInputTiers.Optional, sendInputs[nameof(SendHttpRequest.RequestHeaders)].Tier);
        Assert.Equal(ActivityInputTiers.Essential, sendInputs[nameof(SendHttpRequest.Connection)].Tier);
        Assert.False(sendInputs[nameof(SendHttpRequest.Connection)].IsRequired);
        Assert.Equal(ActivityInputTiers.Optional, sendInputs[nameof(SendHttpRequest.ExpectedStatusCodes)].Tier);
        Assert.Equal(ActivityInputTiers.Optional, sendInputs[nameof(SendHttpRequest.Timeout)].Tier);

        var endpoint = CreateScanner().Scan(httpFolder.Path).Single(candidate => candidate.ActivityTypeKey == "Elsa.HttpEndpoint");
        var endpointInputs = endpoint.Inputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);

        Assert.Equal(ActivityInputTiers.Essential, endpointInputs[nameof(HttpEndpoint.Path)].Tier);
        Assert.Equal(ActivityInputTiers.Essential, endpointInputs[nameof(HttpEndpoint.SupportedMethods)].Tier);
        Assert.Equal(ActivityInputTiers.Essential, endpointInputs[nameof(HttpEndpoint.ResponseMode)].Tier);
        Assert.Equal(ActivityInputTiers.Optional, endpointInputs[nameof(HttpEndpoint.RequestTimeout)].Tier);
        Assert.Equal(ActivityInputTiers.Optional, endpointInputs[nameof(HttpEndpoint.RequestSizeLimit)].Tier);
        Assert.Equal(ActivityInputTiers.Setting, endpointInputs[nameof(HttpEndpoint.CanStartWorkflow)].Tier);
        Assert.Equal(ActivityInputTiers.Setting, endpointInputs[nameof(HttpEndpoint.Authorize)].Tier);
        Assert.Equal(ActivityInputTiers.Setting, endpointInputs[nameof(HttpEndpoint.Policy)].Tier);
    }

    [Fact]
    public void InvalidActivityIcon_DoesNotEmitAFacet()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(InvalidIconFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(candidate => candidate.ActivityTypeKey == typeof(InvalidIconFixtureActivity).FullName);

        Assert.DoesNotContain(model.DesignFacets, facet => facet.Kind == ActivityIconName.FacetKind);
    }

    [Fact]
    public void ActivityWithoutOutcomeAttributes_HasNoOutcomeFacet()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == typeof(UnannotatedFixtureActivity).FullName);

        Assert.DoesNotContain(model.DesignFacets, f => f.Kind == "elsa.outcomes");
    }

    [Fact]
    public void SendHttpRequest_OutcomeFacet_ContainsStaticOutcomesAndDynamicStatusCodeDescriptor()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(SendHttpRequest).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == "Elsa.SendHttpRequest");
        var facet = model.DesignFacets.Single(f => f.Kind == "elsa.outcomes");
        var portNames = facet.Payload.GetProperty("ports").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString())
            .ToHashSet(StringComparer.Ordinal);

        // Static base ports (issue #926 replaced Matched/Unmatched with per-status dynamic outcomes).
        Assert.Contains("Done", portNames);
        Assert.Contains("Failed", portNames);
        Assert.Contains("Timeout", portNames);
        // Spec 1256 FR-001: the kernel ends on ResponseTooLarge when the body is larger than the host allows.
        Assert.Contains("ResponseTooLarge", portNames);
        Assert.Equal(4, portNames.Count);

        // The dynamic-outcomes descriptor tells the designer to render one port per authored ExpectedStatusCodes item.
        var dynamicOutcomes = facet.Payload.GetProperty("dynamicOutcomes");
        Assert.Equal("valuePerItem", dynamicOutcomes.GetProperty("kind").GetString());
        Assert.Equal(nameof(SendHttpRequest.ExpectedStatusCodes), dynamicOutcomes.GetProperty("source").GetString());
        Assert.Equal("Unmatched status code", dynamicOutcomes.GetProperty("unmatched").GetString());
    }

    // Spec 1256 FR-005, FR-006: a Switch ends on one outcome per case, named after its label, and on every matching
    // label in MatchAny mode. The descriptor names the case slot and carries no source, so a reader of outcomes taken from
    // an input's values does not read the slot as an input.
    [Fact]
    public void Switch_OutcomeFacet_DescribesOneOutcomePerCaseLabel()
    {
        var switchType = typeof(Elsa.Activities.Switch.Activities.Switch);
        using var folder = TempAssemblyFolder.WithCopyOf(switchType.Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == CatalogKey(switchType));
        var facet = model.DesignFacets.Single(f => f.Kind == "elsa.outcomes");

        var ports = facet.Payload.GetProperty("ports").EnumerateArray().Select(port => port.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(["Default", "Break"], ports);
        var dynamicOutcomes = facet.Payload.GetProperty("dynamicOutcomes");
        Assert.Equal("labelPerCase", dynamicOutcomes.GetProperty("kind").GetString());
        Assert.Equal("Switch.Case", dynamicOutcomes.GetProperty("slot").GetString());
        Assert.Equal("mode", dynamicOutcomes.GetProperty("modeProperty").GetString());
        Assert.Equal("MatchAny", dynamicOutcomes.GetProperty("everyMatchMode").GetString());
        Assert.False(dynamicOutcomes.TryGetProperty("source", out _));
        var slot = model.DesignFacets.Single(f => f.Kind == "elsa.switch.structure").Payload.GetProperty("slots").EnumerateArray()
            .Single(candidate => candidate.GetProperty("name").GetString() == "Switch.Case");
        Assert.Equal("match", slot.GetProperty("labelProperty").GetString());
    }

    // Spec 1208: RunJavaScript's outcome facet names its script input, so draft validation can read the script, and
    // declares that a completion need not select one of the configured outcomes (it keeps Done) with no catch-all.
    [Fact]
    public void RunJavaScript_OutcomeFacet_NamesTheScriptInputAndKeepsDoneWithoutACatchAll()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(Elsa.Activities.Scripting.Activities.RunJavaScript).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == CatalogKey(typeof(Elsa.Activities.Scripting.Activities.RunJavaScript)));
        var facet = model.DesignFacets.Single(f => f.Kind == "elsa.outcomes");

        Assert.Equal("script", facet.Payload.GetProperty("scriptInput").GetString());
        var dynamicOutcomes = facet.Payload.GetProperty("dynamicOutcomes");
        Assert.Equal(Elsa.Activities.Scripting.Activities.RunJavaScript.PossibleOutcomesInputKey, dynamicOutcomes.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.False, dynamicOutcomes.GetProperty("selectsOnEveryCompletion").ValueKind);
        Assert.False(dynamicOutcomes.TryGetProperty("unmatched", out _), "RunJavaScript declares no catch-all outcome.");
    }

    [Fact]
    public void SendHttpRequest_ResponseBody_IsDiscoveredAsFormattedContent()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(SendHttpRequest).Assembly);

        var model = CreateScanner().Scan(folder.Path).Single(m => m.ActivityTypeKey == "Elsa.SendHttpRequest");
        var responseBody = model.Outputs.Single(output => output.ReferenceKey == "ResponseBody");

        Assert.Equal(ValueRepresentation.FormattedContent, responseBody.SourceRepresentation);
    }

    // Spec 1231 FR-022, FR-026 (User Story 2 scenario 6, User Story 4 scenario 5): a variable-reference input reaches the
    // catalog with its value type and direction, and the free-name marker as a design facet.
    [Fact]
    public void Variable_reference_inputs_carry_their_value_type_and_direction()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(VariableReferenceFixtureActivity).Assembly);
        var inputs = CreateScanner().Scan(folder.Path)
            .Single(model => model.ActivityTypeKey == typeof(VariableReferenceFixtureActivity).FullName)
            .Inputs.ToDictionary(input => input.ReferenceKey, StringComparer.Ordinal);

        var balance = inputs[nameof(VariableReferenceFixtureActivity.Balance)];
        Assert.Equal((InputVariableAccess.ReadWrite, "Decimal"), (balance.VariableAccess, balance.Type.Alias));
        Assert.Equal((InputVariableAccess.UiHint, InputVariableAccess.ExpressionType, true), (balance.UiHint, balance.DefaultSyntax, balance.IsRequired));
        var currency = inputs[nameof(VariableReferenceFixtureActivity.Currency)];
        Assert.Equal((InputVariableAccess.Read, "String"), (currency.VariableAccess, currency.Type.Alias));
        Assert.Null(inputs[nameof(VariableReferenceFixtureActivity.Label)].VariableAccess);
    }

    [Fact]
    public void The_free_name_marker_is_a_design_facet()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(FreeNameFixtureActivity).Assembly);
        var models = CreateScanner().Scan(folder.Path);

        Assert.True(VariableAccessDesignFacet.AccessesUndeclaredVariables(
            models.Single(model => model.ActivityTypeKey == typeof(FreeNameFixtureActivity).FullName).DesignFacets));
        Assert.True(VariableAccessDesignFacet.AccessesUndeclaredVariables(
            models.Single(model => model.ActivityTypeKey == typeof(InheritedFreeNameFixtureActivity).FullName).DesignFacets));
        Assert.False(VariableAccessDesignFacet.AccessesUndeclaredVariables(
            models.Single(model => model.ActivityTypeKey == typeof(VariableReferenceFixtureActivity).FullName).DesignFacets));
        // A declared marker says so, so an analyzed script body never narrows it (spec 1231 FR-028).
        Assert.True(VariableAccessDesignFacet.DeclaresAccessesUndeclaredVariables(
            models.Single(model => model.ActivityTypeKey == typeof(InheritedFreeNameFixtureActivity).FullName).DesignFacets));
        Assert.True(VariableAccessDesignFacet.DeclaresAccessesUndeclaredVariables(
            models.Single(model => model.ActivityTypeKey == typeof(FreeNameFixtureActivity).FullName).DesignFacets));
    }

    [Fact]
    public void SendHttpRequest_DeclaresConnectionAsAnHttpActivityConnection_AndNoCredentialInput()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(SendHttpRequest).Assembly);
        var inputs = CreateScanner().Scan(folder.Path)
            .Single(model => model.ActivityTypeKey == "Elsa.SendHttpRequest")
            .Inputs;

        var connection = Assert.Single(inputs, input => input.Name == nameof(SendHttpRequest.Connection));
        Assert.Equal(typeof(ConnectionReference).FullName, connection.Type.Alias);
        Assert.Equal("http", connection.ConnectionType);
        Assert.Equal("connection-picker", connection.UiHint);
        Assert.Equal("Connection", connection.DefaultSyntax);
        Assert.Null(connection.IsCredential);
        Assert.Null(connection.IsSensitive);
        Assert.DoesNotContain(inputs, input => input.Name == "Authorization");
        Assert.All(inputs, input => Assert.Null(input.IsCredential));
    }

    [Fact]
    public void DiscoveredActivities_AreCategorised_ByAssemblyNameLastSegment()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var models = CreateScanner().Scan(folder.Path);

        // The fixture assembly is "Elsa.Activities.Design.Tests.ClrFixture" → segment "ClrFixture",
        // humanized to "Clr Fixture" for display (issue #928).
        Assert.All(models, m => Assert.Equal("Clr Fixture", m.Category));
    }

    [Fact]
    public void OpenGenericActivities_AreNotCataloged_ButAClosedGenericSubclassIs()
    {
        // The runtime registry skips types with unbound generic parameters, so a cataloged open generic could
        // never be activated (issue #385).
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);

        var keys = CreateScanner().Scan(folder.Path).Select(m => m.ActivityTypeKey).ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain(typeof(OpenGenericFixtureActivity<>).FullName!, keys);
        Assert.DoesNotContain(typeof(GenericFixtureHost<>.NestedFixtureActivity).FullName!, keys);
        Assert.Contains(typeof(ClosedGenericFixtureActivity).FullName!, keys);
    }

    [Fact]
    public void NonActivityAssembly_IsSilentlySkipped()
    {
        // Elsa.Primitives carries no IActivity implementations.
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(ClrActivityDescriptor).Assembly);

        Assert.Empty(CreateScanner().Scan(folder.Path));
    }

    [Fact]
    public void DuplicateAssemblyName_WithDivergentIdentity_AcrossResolverSources_IsWarned()
    {
        // The folder DLL is added to the resolver map first (author-wins precedence), then the same
        // simple-name is re-encountered while enumerating the AppDomain — Elsa.Primitives is already
        // loaded into the test host's AppDomain. The folder copy carries another version, so the kept
        // path can mask the one the author shipped: the scanner keeps the first (folder) path but must
        // surface the drop (issue #417 item 4).
        var simpleName = typeof(ClrActivityDescriptor).Assembly.GetName().Name!;
        using var folder = TempAssemblyFolder.Empty();
        WriteEmptyAssembly(System.IO.Path.Combine(folder.Path, simpleName + ".dll"), simpleName, new Version(99, 0, 0, 0));
        var logger = new RecordingLogger<ClrAssemblyScanner>();

        _ = CreateScanner(logger).Scan(folder.Path);

        Assert.Contains(logger.Warnings, w => IsDuplicateWarningFor(w, simpleName));
    }

    [Fact]
    public void DuplicateAssemblyName_WithIdenticalIdentity_AcrossResolverSources_IsNotWarned()
    {
        // The normal layout of one package: a second file with the same name, version, culture and public key
        // token (a bin-root copy beside its runtimes/<rid>/lib asset). Keeping the first copy hides nothing.
        var primitives = typeof(ClrActivityDescriptor).Assembly;
        var simpleName = primitives.GetName().Name!;
        using var folder = TempAssemblyFolder.WithCopyOf(primitives);
        var logger = new RecordingLogger<ClrAssemblyScanner>();

        _ = CreateScanner(logger).Scan(folder.Path);

        Assert.DoesNotContain(logger.Warnings, w => IsDuplicateWarningFor(w, simpleName));
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Debug && entry.Message.Contains(simpleName, StringComparison.Ordinal));
    }

    [Fact]
    public void DuplicateAssemblyName_WhoseIdentityCannotBeRead_IsWarned()
    {
        // A same-named file that is not a readable managed assembly cannot be proven identical, so the drop is
        // reported rather than assumed harmless.
        var simpleName = typeof(ClrActivityDescriptor).Assembly.GetName().Name!;
        using var folder = TempAssemblyFolder.Empty();
        var unreadable = System.IO.Path.Combine(folder.Path, simpleName + ".dll");
        File.WriteAllText(unreadable, "this is not a portable executable");
        var logger = new RecordingLogger<ClrAssemblyScanner>();

        _ = InvokeBuildResolverPaths(CreateScanner(logger), [unreadable]);

        Assert.Contains(logger.Warnings, w => IsDuplicateWarningFor(w, simpleName));
    }

    [Fact]
    public void DuplicateResolverPath_IsIgnoredWithoutWarning()
    {
        var logger = new RecordingLogger<ClrAssemblyScanner>();
        var scanner = CreateScanner(logger);
        var path = typeof(ClrActivityDescriptor).Assembly.Location;

        var paths = InvokeBuildResolverPaths(scanner, [path, path]);

        Assert.Equal(1, paths.Count(candidate => candidate == path));
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public void UnreadableDll_IsLoggedAndSkipped_ScanStillCompletes()
    {
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);
        File.WriteAllText(Path.Combine(folder.Path, "garbage.dll"), "this is not a portable executable");

        // The junk DLL is skipped; discovery of activities from the valid fixture assembly still completes.
        Assert.Contains(
            CreateScanner().Scan(folder.Path),
            model => model.ActivityTypeKey == typeof(UnannotatedFixtureActivity).FullName);
    }

    [Fact]
    public void RepeatedScans_YieldIdenticalResults_WithCachedFrameworkPaths()
    {
        // The framework resolver paths (base dir, TPA, runtime dir) are cached across Scan() calls
        // (issue #417 item 2). A second scan must resolve exactly the same activities and versions —
        // proving the cached overlay is re-applied intact and per-call state is not corrupted.
        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);
        var scanner = CreateScanner();

        var first = scanner.Scan(folder.Path).ToDictionary(m => m.ActivityTypeKey, m => m.Version);
        var second = scanner.Scan(folder.Path).ToDictionary(m => m.ActivityTypeKey, m => m.Version);

        Assert.Equal(first, second);
        Assert.Equal("2.1.0", second[typeof(UnannotatedFixtureActivity).FullName!]);
        Assert.Equal("3.0.0", second[typeof(VersionedFixtureActivity).FullName!]);
    }

    [Fact]
    public void FolderAssembly_IsResolvable_EvenAfterCachedFrameworkPathsAreWarm()
    {
        // Warm the framework-path cache with a base-directory scan first, then scan a temp folder.
        // The folder DLLs must still be added ahead of the cached framework closure so the author's
        // assembly resolves (folder-precedence overlay preserved) — a broken overlay would drop these
        // activities.
        var scanner = CreateScanner();
        _ = scanner.Scan(AppContext.BaseDirectory);

        using var folder = TempAssemblyFolder.WithCopyOf(typeof(UnannotatedFixtureActivity).Assembly);
        var models = scanner.Scan(folder.Path);

        Assert.Contains(models, m => m.ActivityTypeKey == typeof(UnannotatedFixtureActivity).FullName);
    }

    [Fact]
    public void EmptyFolder_YieldsNoModels()
    {
        using var folder = TempAssemblyFolder.Empty();

        Assert.Empty(CreateScanner().Scan(folder.Path));
    }

    [Fact]
    public void NonexistentFolder_YieldsNoModels()
    {
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));

        Assert.Empty(CreateScanner().Scan(missing));
    }

    private static bool IsDuplicateWarningFor(LogEntry warning, string simpleName) =>
        warning.Message.StartsWith("Duplicate assembly name", StringComparison.Ordinal) &&
        warning.Message.Contains($"'{simpleName}'", StringComparison.Ordinal);

    /// <summary>Writes a type-less assembly with the given identity, so a test can lay a divergent copy of a real one.</summary>
    private static void WriteEmptyAssembly(string path, string name, Version version)
    {
        var builder = new System.Reflection.Emit.PersistedAssemblyBuilder(new AssemblyName(name) { Version = version }, typeof(object).Assembly);
        builder.DefineDynamicModule(name);
        builder.Save(path);
    }

    private static IReadOnlyCollection<string> InvokeBuildResolverPaths(ClrAssemblyScanner scanner, IEnumerable<string> folderDlls)
    {
        var method = typeof(ClrAssemblyScanner).GetMethod("BuildResolverPaths", BindingFlags.Instance | BindingFlags.NonPublic);
        var result = method?.Invoke(scanner, [folderDlls]);
        return Assert.IsAssignableFrom<IReadOnlyCollection<string>>(result);
    }

    private sealed class TempAssemblyFolder : IDisposable
    {
        public string Path { get; }

        private TempAssemblyFolder(string path) => Path = path;

        public static TempAssemblyFolder Empty()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "clr-scan-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return new TempAssemblyFolder(dir);
        }

        public static TempAssemblyFolder WithCopyOf(Assembly assembly)
        {
            var folder = Empty();
            var source = assembly.Location;
            File.Copy(source, System.IO.Path.Combine(folder.Path, System.IO.Path.GetFileName(source)), overwrite: true);
            return folder;
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup; a locked file must not fail the test.
            }
        }
    }
}
