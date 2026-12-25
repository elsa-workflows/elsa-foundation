using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Requests;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Elsa.Activities.Design.Tests.Api;

/// <summary>
/// Compile-time and reflection checks for the stable Activities Design API contract boundary.
/// The explicit type list is deliberately kept next to the forwarders: removing or renaming a public
/// request/response/enum requires an intentional compatibility decision rather than a silent source break.
/// </summary>
public sealed class ActivitiesDesignApiContractCompatibilityTests
{
    [Theory]
    [InlineData(typeof(CreateReusableActivityDefinition), 7)]
    [InlineData(typeof(CreateReusableActivityDraft), 6)]
    [InlineData(typeof(CreateReusableActivityDraftRequest), 6)]
    [InlineData(typeof(CreateReusableActivityDraftConflictCopy), 6)]
    [InlineData(typeof(ReplaceReusableActivityDraft), 6)]
    public void Node_presentation_preserves_existing_positional_constructor_and_deconstructor(Type type, int count)
    {
        Assert.Equal(count, Assert.Single(type.GetConstructors()).GetParameters().Length);
        Assert.Equal(count, type.GetMethod("Deconstruct")!.GetParameters().Length);
        Assert.NotNull(type.GetProperty("ActivityPresentation")!.SetMethod);
    }

    private static readonly Type[] ContractTypes =
    [
        typeof(ActivityActionAvailabilityView),
        typeof(ActivityAuthoringCapabilitiesView),
        typeof(ActivityAuthoringCatalogView),
        typeof(ActivityAuthoringDescriptorView),
        typeof(ActivityAuthoringIntrinsicView),
        typeof(ActivityAuthoringProvenanceView),
        typeof(ActivityAuthoringStructureView),
        typeof(ActivityAuthoringTemplateView),
        typeof(ActivityContractProposalChangeView),
        typeof(ActivityContractProposalView),
        typeof(ActivityContractTypeCapabilityView),
        typeof(ActivityContractView),
        typeof(ActivityDefinitionIdentityView),
        typeof(ActivityDefinitionLifecycleSummaryView),
        typeof(ActivityDefinitionRecommendationView),
        typeof(ActivityDefinitionReferenceView),
        typeof(ActivityDefinitionVersionReferenceView),
        typeof(ActivityDependencyConsistencyView),
        typeof(ActivityDependencyItemView),
        typeof(ActivityDependencyOccurrenceView),
        typeof(ActivityDependencyPageView),
        typeof(ActivityDependencyQueryView),
        typeof(ActivityDraftValidationView),
        typeof(ActivityForkAccessBindingView),
        typeof(ActivityForkCandidateLifecycleView),
        typeof(ActivityForkContractChangeView),
        typeof(ActivityForkContractComparisonView),
        typeof(ActivityForkOutcomeView),
        typeof(ActivityForkPresentationView),
        typeof(ActivityForkPreviewView),
        typeof(ActivityForkProviderMigrationView),
        typeof(ActivityForkReceiptView),
        typeof(ActivityForkSourceView),
        typeof(ActivityForkTargetView),
        typeof(ActivityInputContractView),
        typeof(ActivityInputDefaultView),
        typeof(ActivityInputDescriptorView),
        typeof(ActivityLayoutRecordsPayload),
        typeof(ActivityNodePresentationPayload),
        typeof(CreateReusableActivityDraftBody),
        typeof(CreateReusableActivityDefinitionRequest),
        typeof(ReplaceReusableActivityDraftRequest),
        typeof(DraftConflictCopyRequest),
        typeof(ActivityManagementPageView<>),
        typeof(ActivityManagementSnapshotView),
        typeof(ActivityOutcomeContractView),
        typeof(ActivityOutputContractView),
        typeof(ActivityOutputDescriptorView),
        typeof(ActivityPortDescriptorView),
        typeof(ActivityProblemDetailsView),
        typeof(ActivityProviderAuthoringCapabilityView),
        typeof(ActivityProviderManifestSchemaCapabilityView),
        typeof(ActivityProviderManifestSourceView),
        typeof(ActivityProviderManifestView),
        typeof(ActivityPublishedTemplateView),
        typeof(ActivityRecoveryView),
        typeof(ActivityTypeReferenceView),
        typeof(ActivityUpgradeApplyReceiptView),
        typeof(ActivityUpgradeApplyResultView),
        typeof(ActivityUpgradePlanView),
        typeof(ActivityUpgradeReplacementView),
        typeof(ActivityUpgradeVersionIdentityView),
        typeof(ActivityVersionChangeSubjectView),
        typeof(ActivityVersionChangeView),
        typeof(ActivityVersionDiffIdentityView),
        typeof(ActivityVersionDiffSummaryView),
        typeof(ActivityVersionDiffView),
        typeof(ActivityVersionProviderDiffView),
        typeof(ApplyActivityUpgradePlan),
        typeof(ApplyReusableActivityContractProposal),
        typeof(ApplyReusableActivityFork),
        typeof(CompareActivityVersions),
        typeof(CreateActivityUpgradePlan),
        typeof(CreateReusableActivityDefinition),
        typeof(CreateReusableActivityDraft),
        typeof(CreateReusableActivityDraftRequest),
        typeof(CreateReusableActivityDraftConflictCopy),
        typeof(DiscardReusableActivityDraft),
        typeof(ExportReusableActivityVersion),
        typeof(GetActivityAuthoringCapabilities),
        typeof(GetActivityAvailabilitySettings),
        typeof(GetActivityDependencies),
        typeof(GetActivityUpgradeApplyReceipt),
        typeof(GetActivityUpgradePlan),
        typeof(GetReusableActivityDefinition),
        typeof(GetReusableActivityDraft),
        typeof(GetReusableActivityForkStatus),
        typeof(GetReusableActivityVersion),
        typeof(ListActivityAuthoringCatalog),
        typeof(ListActivityAvailabilityDiagnostics),
        typeof(ListRecommendedActivityDefinitions),
        typeof(ListReusableActivityDefinitions),
        typeof(ListReusableActivityDrafts),
        typeof(ListReusableActivityVersions),
        typeof(MigrateReusableActivityDraft),
        typeof(PreviewActivityDraftDiff),
        typeof(PreviewReusableActivityFork),
        typeof(ProposeReusableActivityContract),
        typeof(RecommendedActivityDefinitionPageView),
        typeof(RecommendedActivityDefinitionView),
        typeof(RefreshActivityUpgradePlan),
        typeof(ReplaceReusableActivityDraft),
        typeof(RestoreReusableActivityVersion),
        typeof(RetireReusableActivityVersion),
        typeof(ReusableActivityDefinitionManagementView),
        typeof(ReusableActivityDefinitionMutationView),
        typeof(ReusableActivityDraftManagementView),
        typeof(ReusableActivityDraftSummaryView),
        typeof(ReusableActivityDraftView),
        typeof(ReusableActivityVersionLifecycleView),
        typeof(ReusableActivityVersionManagementView),
        typeof(ReusableActivityVersionSummaryView),
        typeof(ReusableActivityVersionView),
        typeof(RevokeReusableActivityVersion),
        typeof(SaveActivityAvailabilitySettings),
        typeof(SetRecommendedReusableActivityVersion),
        typeof(UpdateReusableActivityDefinition),
        typeof(UpdateReusableActivityDraftPresentation),
        typeof(ValidateReusableActivityDraft),
        typeof(ActivityCatalogAvailability)
    ];

    /// <summary>
    /// Interfaces, exceptions, mapping helpers, and policies that share the contract namespaces but
    /// never appear on the wire. They stayed out of the former Api.Core assembly for the same reason.
    /// </summary>
    private static readonly Type[] ImplementationOnlyTypes =
    [
        typeof(DefaultActivityVersionSelectionPolicy),
        typeof(IActivityAuthoringContextAsync),
        typeof(IActivityVersionSelectionPolicy),
        typeof(ActivityAuthoringException),
        typeof(ActivityContractViewMappings),
        typeof(ActivityDependencyViewMappings),
        typeof(ActivityProblemDetails),
        typeof(ActivityUpgradeViewMappings),
        typeof(ActivityVersionDiffViewMappings)
    ];

    // Additive #3922 contracts have their own explicit surface below. Keep the legacy fingerprint
    // intact so introducing the context cannot silently ratify a change to an existing contract.
    private static readonly Type[] ActivityDataSelectionContractTypes =
        [typeof(ActivityDataSelectionContextRequest), typeof(ActivityDataSelectionContextResponse)];

    // T003's request-only candidate validation is additive. The 119 legacy contracts and their
    // fingerprint stay unchanged, as do the separately reviewed data-context contracts.
    private static readonly Type[] NativeBlockCandidateContractTypes =
        [typeof(ValidateReusableActivityCandidate), typeof(ActivityCandidateValidationView)];

    private static readonly Type[] ActivityDefinitionArchiveContractTypes =
        [typeof(ArchiveReusableActivityDefinition)];

    private static readonly Type[] ActivityDefinitionRestoreContractTypes =
        [typeof(RestoreReusableActivityDefinition)];

    // Published-version candidate validation is additive and reuses ActivityCandidateValidationView.
    private static readonly Type[] VersionCandidateContractTypes =
        [typeof(ValidateReusableActivityVersionCandidate)];

    [Fact]
    public void Every_contract_type_is_publicly_exported_by_the_api_assembly()
    {
        Assert.Equal(120, ContractTypes.Length);

        var apiAssembly = typeof(ActivitiesDesignApiFeature).Assembly;

        Assert.Equal("Elsa.Activities.Design.Api", apiAssembly.GetName().Name);

        foreach (var contractType in ContractTypes.Concat(ActivityDataSelectionContractTypes).Concat(NativeBlockCandidateContractTypes).Concat(ActivityDefinitionArchiveContractTypes).Concat(ActivityDefinitionRestoreContractTypes).Concat(VersionCandidateContractTypes))
        {
            Assert.Same(apiAssembly, contractType.Assembly);
            Assert.True(contractType.IsPublic, $"{contractType.FullName} must stay publicly exported.");
            Assert.Same(contractType, apiAssembly.GetType(contractType.FullName!, throwOnError: true));
        }

        // Every public type in the contract namespaces is classified as either a wire contract or an
        // implementation-only helper. The Api.Core assembly used to carry that distinction; with one
        // assembly per domain these lists are its only carrier, so a new or deleted type fails here
        // rather than reaching consumers unreviewed.
        Assert.Empty(ContractTypes.Intersect(ImplementationOnlyTypes));

        var exported = apiAssembly.GetExportedTypes()
            .Where(type => type.Namespace is "Elsa.Activities.Design.Api.Models" or "Elsa.Activities.Design.Api.Requests" or "Elsa.Activities.Design.Api.Commands")
            .Select(type => type.FullName)
            .Order(StringComparer.Ordinal);

        Assert.Equal(
            ContractTypes.Concat(ActivityDataSelectionContractTypes).Concat(NativeBlockCandidateContractTypes).Concat(ActivityDefinitionArchiveContractTypes).Concat(ActivityDefinitionRestoreContractTypes).Concat(VersionCandidateContractTypes).Concat(ImplementationOnlyTypes).Select(type => type.FullName).Order(StringComparer.Ordinal),
            exported);
    }

    [Fact]
    public void Data_context_has_the_explicit_additive_record_surface()
    {
        AssertRecord(typeof(ActivityDataSelectionContextRequest),
            ("DraftId", typeof(string)), ("ContractVersion", typeof(string)), ("ExpectedBaseRevision", typeof(long)),
            ("DocumentRevision", typeof(string)), ("Target", typeof(Elsa.Workflows.Design.Validations.Core.Models.ActivityDataSelectionTarget)),
            ("Query", typeof(Elsa.Workflows.Design.Validations.Core.Models.ActivityDataSelectionQuery)),
            ("CurrentSnapshot", typeof(System.Text.Json.JsonElement?)), ("SnapshotHash", typeof(string)));
        AssertRecord(typeof(ActivityDataSelectionContextResponse),
            ("ContractVersion", typeof(string)), ("State", typeof(string)), ("Code", typeof(string)),
            ("ResourceKind", typeof(string)), ("ResourceId", typeof(string)), ("BaseRevision", typeof(string)),
            ("DocumentRevision", typeof(string)), ("SnapshotHash", typeof(string)), ("ContextRevision", typeof(string)),
            ("Analysis", typeof(Elsa.Workflows.Design.Validations.Core.Models.ActivityDataSelectionAnalysis)));

        static void AssertRecord(Type type, params (string Name, Type Type)[] fields)
        {
            var parameters = Assert.Single(type.GetConstructors()).GetParameters();
            Assert.Equal(fields.Select(x => (x.Name, x.Type)), parameters.Select(x => (x.Name!, x.ParameterType)));
            Assert.Equal(fields.OrderBy(x => x.Name), type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(x => (x.Name, x.PropertyType)).OrderBy(x => x.Name));
            Assert.NotNull(type.GetMethod("Deconstruct", fields.Select(x => x.Type.MakeByRefType()).ToArray()));
        }
    }

    [Fact]
    public void Contract_types_preserve_the_complete_public_member_surface()
    {
        // This hash is deliberately updated only with a reviewed public contract change. It catches
        // accidental constructor/property/method drift even when the type list still compiles.
        // It moved once when the contracts left the Api.Core assembly: a constructed generic type's
        // FullName embeds its arguments' assembly-qualified names, so the strings changed while the
        // JSON wire shape did not. It moved again when ActivityInputDescriptorView gained IsSensitive and IsCredential.
        // It moved again when ActivityAuthoringDescriptorView gained IconName, the catalog field projected
        // from the presentation-only elsa.activity-icon facet (ActivityIconName).
        // It moved when ActivityProviderManifestSchemaCapabilityView gained an optional exact source-pair
        // wire property; the existing positional constructor and deconstructor remain unchanged.
        // It moved again when ActivityInputDescriptorView gained Tier, the presentation-only disclosure
        // group (essential / optional / setting) projected from InputDefinition.Tier.
        // It moved again when ActivityInputDescriptorView gained ConnectionType, the required connection
        // type projected from [ActivityConnection] (#2729).
        // It moved again when the six legacy mediator requests and commands with no endpoint (GetDefinition,
        // GetVersion, ListDefinitions, ListDefinitionVersions, AddDefinition, AddVersion) and the three views
        // only they returned were deleted (#2785).
        // It moved for archived-definition filtering: ListReusableActivityDefinitions gains the
        // optional ArchivedOnly query field while retaining its existing positional defaults.
        // It moved again for #2886: the AddDraft transport request and its layout wrapper are public JSON
        // contracts because MinimalEndpoints otherwise binds an omitted optional array as an empty query value.
        // The wrapper serializes to the same nullable layout array, while ActivityOutputDescriptorView now
        // exposes its contract reference key explicitly as a body init property, retaining its prior positional API.
        // It moved for PaletteHints as an additive body init property. The existing 17-parameter
        // constructor and deconstructor remain covered separately; palette metadata stays on the JSON wire.
        // It moved for DesignFacets as an additive body init property, preserving the existing positional API.
        // #3750 adds node-presentation body init properties and thin wire envelopes. The existing
        // command constructors/deconstructors are retained and explicitly covered above.
        // It moved for RuntimeActivityType as an additive body init property on ActivityAuthoringDescriptorView: the declared
        // runtime type (e.g. Elsa.HttpEndpoint) a compiled node carries for a CLR activity whose catalog key is its CLR full name.
        // Spec 1231 moved it for VariableAccess, an optional trailing positional parameter on ActivityInputDescriptorView
        // (as ConnectionType before it), and AccessesUndeclaredVariables, an additive body init property on
        // ActivityAuthoringDescriptorView: an input's variable-reference direction and the free-name marker.
        // Archived-only listing adds the optional trailing Boolean parameter while retaining the S7 descriptor fields.
        // Spec 1232 adds TYPE SupportsNull to the read-only type projection; authored nullable flags leave the wire.
        // It moved for Result as an additive body init property on ActivityAuthoringDescriptorView (#6707): the type publication
        // pins for a CLR activity's whole result ($result), reusing ActivityTypeReferenceView; no new contract type.
        // #6466 removes SupportsNull from ActivityContractTypeCapabilityView: an authored member accepts null whatever its type.
        Assert.Equal("dc0344bdb2a243a478258cefe85c7fc2814a55353ea5142c383e7a2054682a2a", PublicShapeHash(ContractTypes));
    }

    [Fact]
    public void Descriptor_palette_hints_preserve_existing_constructor_deconstructor_and_json()
    {
        Type[] parameters =
        [
            typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(string),
            typeof(bool), typeof(string), typeof(IReadOnlyCollection<ActivityInputDescriptorView>),
            typeof(IReadOnlyCollection<ActivityOutputDescriptorView>), typeof(IReadOnlyCollection<ActivityPortDescriptorView>),
            typeof(System.Text.Json.JsonElement?), typeof(ActivityAuthoringTemplateView), typeof(ActivityAuthoringIntrinsicView),
            typeof(ActivityAuthoringProvenanceView), typeof(string)
        ];
        var type = typeof(ActivityAuthoringDescriptorView);
        var constructor = type.GetConstructor(parameters);
        Assert.NotNull(constructor);
        Assert.All(constructor.GetParameters().Skip(14), parameter => Assert.True(parameter.IsOptional));
        Assert.NotNull(type.GetMethod("Deconstruct", parameters.Select(parameter => parameter.MakeByRefType()).ToArray()));
        var original = (ActivityAuthoringDescriptorView)constructor.Invoke(
        [
            "version", "activity", "1.0.0", "Activity", null, null, "Clr", true, null,
            Array.Empty<ActivityInputDescriptorView>(), Array.Empty<ActivityOutputDescriptorView>(), Array.Empty<ActivityPortDescriptorView>(),
            null, new ActivityAuthoringTemplateView("activity", "version", new Dictionary<string, Elsa.Activities.Design.Core.Models.ActivityArgumentValue>(),
                new Dictionary<string, Elsa.Activities.Design.Core.Models.ActivityArgumentValue>(), null), null, null, "workflow"
        ]);
        Assert.Null(original.PaletteHints);
        var hints = System.Text.Json.JsonSerializer.SerializeToElement(new { schemaVersion = "1", resourceKinds = new[] { "Workflow" } });
        var updated = original with { PaletteHints = hints };
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var json = System.Text.Json.JsonSerializer.Serialize(updated, options);
        var restored = System.Text.Json.JsonSerializer.Deserialize<ActivityAuthoringDescriptorView>(json, options)!;
        Assert.Equal(original.ActivityVersionId, restored.ActivityVersionId);
        Assert.Equal(original.IconName, restored.IconName);
        Assert.True(System.Text.Json.JsonElement.DeepEquals(hints, restored.PaletteHints!.Value));
        Assert.Null(original.PaletteHints);
    }

    [Fact]
    public void Api_assembly_does_not_reference_retired_endpoint_frameworks()
    {
        var references = typeof(ActivitiesDesignApiFeature).Assembly.GetReferencedAssemblies();

        Assert.DoesNotContain(references, reference => reference.Name is
            "Elsa.Api.FastEndpoints" or "FastEndpoints" or "FastEndpoints.Attributes");
    }

    private static string PublicShape(Type type) => string.Join(
        "\n",
        type.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(member => member.MemberType is MemberTypes.Constructor or MemberTypes.Method or MemberTypes.Property or MemberTypes.Field or MemberTypes.Event)
            .Select(member => member switch
            {
                ConstructorInfo constructor => $"ctor:{constructor}",
                MethodInfo method => $"method:{method}",
                PropertyInfo property => $"property:{property.PropertyType.FullName}:{property.Name}:{string.Join(',', property.GetIndexParameters().Select(parameter => parameter.ParameterType.FullName))}",
                FieldInfo field => $"field:{field.FieldType.FullName}:{field.Name}",
                EventInfo @event => $"event:{@event.EventHandlerType?.FullName}:{@event.Name}",
                _ => member.ToString() ?? member.Name
            })
            .Order(StringComparer.Ordinal));

    private static string PublicShapeHash(IEnumerable<Type> types)
    {
        var shape = string.Join("\n", types.OrderBy(type => type.FullName, StringComparer.Ordinal).Select(type => $"{type.FullName}\n{PublicShape(type)}"));
        // A constructed generic type's FullName embeds assembly-qualified names. Strip Version, Culture and PublicKeyToken so a
        // line-major AssemblyVersion bump (#2150) does not churn the baseline while the public surface is unchanged.
        shape = Regex.Replace(shape, @", Version=[^,\]]+, Culture=[^,\]]+, PublicKeyToken=[^,\]]+", string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(shape))).ToLowerInvariant();
    }
}
