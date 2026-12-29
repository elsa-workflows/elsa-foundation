using Elsa.Activities.Design.Api.Contracts;
using System.Text.Json;
using Elsa.Activities.Design.Api.Commands;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Api.Requests;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Services;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Xunit;

namespace Elsa.Activities.Design.Tests;

public sealed class ActivityContractAuthoringCapabilityTests
{
    [Fact]
    public void Mutable_contract_validation_accepts_null_for_every_type_and_rejects_unavailable_types_collection_kinds_and_drivers()
    {
        var validator = new ActivityContractAuthoringValidator(new Catalog([
            new(
                "String",
                "String",
                "Primitives",
                "text",
                new HashSet<CollectionKind> { CollectionKind.Single },
                SupportsDurability: true,
                new HashSet<string>(StringComparer.Ordinal) { "elsa.json" }),
            new(
                "Int32",
                "Integer",
                "Primitives",
                "number",
                new HashSet<CollectionKind> { CollectionKind.Single },
                SupportsDurability: true,
                new HashSet<string>(StringComparer.Ordinal) { "elsa.json" })
        ]));
        var subject = new ActivityDiagnosticSubject("ActivityDraft", "draft-1", "definition-1", Revision: 3);
        var contract = new ActivityContract(
            "1",
            [
                Input("unknown", "Unknown", CollectionKind.Single, "elsa.json"),
                Input("list", "String", CollectionKind.List, "elsa.json"),
                Input("driver", "String", CollectionKind.Single, "custom.driver"),
                Input("nullable", "Int32", CollectionKind.Single, "elsa.json", isNullable: true),
                Input("null-default", "Int32", CollectionKind.Single, "elsa.json", Json("null"))
            ],
            [],
            []);

        var diagnostics = validator.Validate(contract, subject);

        Assert.Equal([
            "activity.contract.collection-kind-unavailable",
            "activity.contract.storage-driver-unavailable",
            "activity.contract.type-unavailable"
        ], diagnostics.Select(x => x.Code).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Calculate Total", "elsa.user.calculate-total")]
    [InlineData("  Café: créer & payer (v2) ", "elsa.user.cafe-creer-payer-v2")]
    [InlineData("計算", "elsa.user.activity")]
    public void A_generated_activity_type_key_comes_from_the_display_name_alone_so_two_hosts_agree_on_it(string displayName, string expected)
    {
        var policy = new DefaultActivityTypeKeyPolicy();

        var key = policy.Generate(displayName);

        Assert.Equal(expected, key);
        Assert.Equal(key, policy.NormalizeAndValidateOverride(key));
        Assert.True(policy.Rules.ServerGenerated);
        Assert.True(policy.Rules.Immutable);
    }

    [Fact]
    public void A_long_display_name_generates_a_key_within_the_maximum()
    {
        var policy = new DefaultActivityTypeKeyPolicy();

        var key = policy.Generate(string.Join(' ', Enumerable.Repeat("total", 40)));

        Assert.InRange(key.Length, policy.Rules.MaximumLength - 5, policy.Rules.MaximumLength);
        Assert.Equal(key, policy.NormalizeAndValidateOverride(key));
    }

    [Fact]
    public void Activity_type_key_override_is_normalized_by_the_authoritative_policy()
    {
        var policy = new DefaultActivityTypeKeyPolicy();

        var normalized = policy.NormalizeAndValidateOverride("  ELSA.USER.Invoice-TOTAL.Activity-DEF  ");

        Assert.Equal("elsa.user.invoice-total.activity-def", normalized);
        Assert.Equal("elsa.user.invoice-total", policy.NormalizeAndValidateOverride("elsa.user.invoice-total"));
    }

    [Fact]
    public void Activity_type_key_override_rejects_values_outside_the_advertised_rules()
    {
        var policy = new DefaultActivityTypeKeyPolicy();
        var invalid = new[]
        {
            "",
            "elsa.user",
            "elsa.user.",
            "elsa.other.invoice-total.activity-def",
            "elsa.user.invoice_total.activity-def",
            $"elsa.user.{new string('a', policy.Rules.MaximumLength)}.activity-def"
        };

        foreach (var activityTypeKey in invalid)
            Assert.Throws<ArgumentException>(() => policy.NormalizeAndValidateOverride(activityTypeKey));
    }

    [Fact]
    public async Task Capability_snapshot_is_authorization_safe_deterministic_and_includes_provider_constraints()
    {
        var catalog = new Catalog([
            new(
                "String",
                "String",
                "Primitives",
                "text",
                new HashSet<CollectionKind> { CollectionKind.Single, CollectionKind.List },
                true,
                new HashSet<string>(StringComparer.Ordinal) { "elsa.json" })
        ]);
        var registry = new ActivityProviderRegistry([new Provider("allowed.provider"), new Provider("hidden.provider")]);
        var handler = new ActivityAuthoringCapabilitiesReader(registry, catalog, new DefaultActivityTypeKeyPolicy(), new Context());

        var first = await handler.GetAsync(new GetActivityAuthoringCapabilities(), default);
        var second = await handler.GetAsync(new GetActivityAuthoringCapabilities(), default);

        var provider = Assert.Single(first.Providers);
        Assert.Equal("allowed.provider", provider.ProviderKey);
        Assert.Equal("done", Assert.Single(provider.RequiredOutcomes).ReferenceKey);
        Assert.Equal(["elsa.json"], first.StorageDriverKeys);
        Assert.True(first.ActivityTypeKeyRules.AllowsPreCreationOverride);
        Assert.Contains(
            "\"allowsPreCreationOverride\":true",
            JsonSerializer.Serialize(first.ActivityTypeKeyRules, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            StringComparison.Ordinal);
        Assert.Equal(first.SnapshotFingerprint, second.SnapshotFingerprint);
    }

    [Fact]
    public void Provider_registry_rejects_authoring_metadata_that_does_not_match_supported_schemas()
    {
        var exception = Assert.Throws<ArgumentException>(() => new ActivityProviderRegistry([new InvalidMetadataProvider()]));

        Assert.Contains("must exactly match", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Capability_catalog_offers_the_drivers_that_store_the_type()
    {
        var descriptor = new TypeDescriptor(
            "String",
            typeof(string),
            "String",
            "Primitives",
            "text",
            new HashSet<CollectionKind> { CollectionKind.Single },
            true);
        var catalog = new ExpressionActivityContractCapabilityCatalog(
            new TypeCatalog([descriptor]),
            [new StorageDrivers(new() { ["elsa.json"] = ["String", "Int32"], ["Acme.NumberStore"] = ["Int32"] })]);

        var capability = Assert.Single(catalog.Types);

        Assert.Equal(["elsa.json"], capability.CompatibleStorageDriverKeys);
        var diagnostics = new ActivityContractAuthoringValidator(catalog).Validate(
            new("1", [Input("value", "String", CollectionKind.Single, "Acme.NumberStore")], [], []),
            new("ActivityDraft", "draft-1"));
        Assert.Contains(diagnostics, x => x.Code == "activity.contract.storage-driver-unavailable");
    }

    [Fact]
    public async Task Draft_validation_rejects_readable_but_non_authorable_provider_schema()
    {
        var provider = new NonAuthorableProvider();
        var validator = new ActivityDraftValidator(
            new ActivityProviderRegistry([provider]),
            new ActivityContractAuthoringValidator(new Catalog([])),
            TimeProvider.System);

        var result = await validator.ValidateAsync(new(
            "definition-1",
            "draft-1",
            2,
            new(new("1", [], [], []), new(provider.ProviderKey, "1", Json("{}")), new Dictionary<string, string>())), default);

        Assert.False(result.IsValid);
        Assert.Contains(result.Diagnostics, x => x.Code == "activity.provider.schema-not-authorable");
        Assert.Equal(0, provider.ValidationCalls);
    }

    private static ActivityInputContract Input(
        string referenceKey,
        string alias,
        CollectionKind collectionKind,
        string storageDriver,
        JsonElement? defaultValue = null,
        bool isNullable = false) => new(
        referenceKey,
        referenceKey,
        new(alias, collectionKind),
        false,
        isNullable,
        defaultValue is null ? null : new("Literal", defaultValue.Value),
        storageDriver);

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed class Catalog(IReadOnlyCollection<ActivityContractTypeCapability> types)
        : IActivityContractCapabilityCatalog
    {
        public IReadOnlyCollection<ActivityContractTypeCapability> Types => types;
    }

    private sealed class TypeCatalog(IReadOnlyCollection<TypeDescriptor> types) : IVariableTypeDescriptorCatalog
    {
        public IEnumerable<TypeDescriptor> GetDescriptors() => types;
        public IEnumerable<IGrouping<string, TypeDescriptor>> GetDescriptorsByCategory() => types.GroupBy(x => x.Category);
    }

    private sealed class StorageDrivers(Dictionary<string, string[]> aliasesByDriver) : IActivityContractStorageDriverProvider
    {
        public IEnumerable<string> GetDriverKeys(string typeAlias) =>
            aliasesByDriver.Where(driver => driver.Value.Contains(typeAlias)).Select(driver => driver.Key);
    }

    private sealed class Context : IActivityAuthoringContextAsync
    {
        public string? TenantId => "tenant-a";
        public string ActorId => "actor-a";
        public string AuthorizationProfile => "tenant-a/allowed-provider";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationProfile);
        public ValueTask<bool> CanAuthorProviderAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(StringComparer.Ordinal.Equals(providerKey, "allowed.provider"));
        public ValueTask<bool> CanReadProviderPayloadAsync(string providerKey, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
        public ValueTask<bool> CanManageActivityDefinitionsAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }

    private sealed class Provider(string key) : IActivityProvider
    {
        public string ProviderKey => key;
        public IReadOnlySet<string> SupportedManifestSchemas { get; } = new HashSet<string> { "1" };
        public ActivityProviderAuthoringCapabilities AuthoringCapabilities { get; } = new(
            key,
            [new("1", true, new HashSet<string> { "1" })],
            new([new("done", "Done", true)]));

        public ValueTask<ActivityContractProposal> ProposeContractAsync(ActivityProviderContractProposalRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ActivityContractProposal(
                [new("outcome:add:done", ActivityContractProposalOperation.Add, ActivityContractMemberKind.Outcome, "done", Outcome: new("done", "Done", true))],
                []));

        public ValueTask<IReadOnlyList<ActivityDiagnostic>> ValidateAsync(ActivityProviderManifest manifest, ActivityContract contract, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<ActivityDiagnostic>>([]);

        public ValueTask<ActivityManifestMigration> MigrateAsync(ActivityManifestMigrationRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new ActivityManifestMigration(request.Source, []));
    }

    private sealed class InvalidMetadataProvider : ProviderBase
    {
        public override ActivityProviderAuthoringCapabilities AuthoringCapabilities { get; } = new(
            "Invalid",
            [new("2", true, new HashSet<string> { "1" })],
            new([]));
    }

    private sealed class NonAuthorableProvider : IActivityProvider
    {
        public int ValidationCalls { get; private set; }
        public string ProviderKey => "historical.provider";
        public IReadOnlySet<string> SupportedManifestSchemas { get; } = new HashSet<string> { "1" };
        public ActivityProviderAuthoringCapabilities AuthoringCapabilities { get; } = new("Historical", [new("1", false, new HashSet<string>())], new([]));
        public ValueTask<ActivityContractProposal> ProposeContractAsync(ActivityProviderContractProposalRequest request, CancellationToken cancellationToken = default) => ValueTask.FromResult(new ActivityContractProposal([], []));
        public ValueTask<IReadOnlyList<ActivityDiagnostic>> ValidateAsync(ActivityProviderManifest manifest, ActivityContract contract, CancellationToken cancellationToken = default)
        {
            ValidationCalls++;
            return ValueTask.FromResult<IReadOnlyList<ActivityDiagnostic>>([]);
        }
        public ValueTask<ActivityManifestMigration> MigrateAsync(ActivityManifestMigrationRequest request, CancellationToken cancellationToken = default) => ValueTask.FromResult(new ActivityManifestMigration(null, []));
    }

    private abstract class ProviderBase : IActivityProvider
    {
        public string ProviderKey => "invalid.provider";
        public IReadOnlySet<string> SupportedManifestSchemas { get; } = new HashSet<string> { "1" };
        public abstract ActivityProviderAuthoringCapabilities AuthoringCapabilities { get; }
        public ValueTask<ActivityContractProposal> ProposeContractAsync(ActivityProviderContractProposalRequest request, CancellationToken cancellationToken = default) => ValueTask.FromResult(new ActivityContractProposal([], []));
        public ValueTask<IReadOnlyList<ActivityDiagnostic>> ValidateAsync(ActivityProviderManifest manifest, ActivityContract contract, CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<ActivityDiagnostic>>([]);
        public ValueTask<ActivityManifestMigration> MigrateAsync(ActivityManifestMigrationRequest request, CancellationToken cancellationToken = default) => ValueTask.FromResult(new ActivityManifestMigration(null, []));
    }
}
