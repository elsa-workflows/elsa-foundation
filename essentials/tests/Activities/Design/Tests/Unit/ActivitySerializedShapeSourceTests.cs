using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Design.Api;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Design.Reconciliation.Clr.Contracts;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.Design.Tests.ClrFixture;
using Elsa.Activities.Design.Tests.ClrIconFixture;
using Elsa.Activities.Primitives;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Serialization;
using Elsa.Expressions.Core.Contracts;
using Elsa.Expressions.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Primitives.Versioning;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ReadLineActivity = Elsa.Activities.Primitives.Activities.ReadLine;
using WriteLineActivity = Elsa.Activities.Primitives.Activities.WriteLine;

namespace Elsa.Activities.Design.Tests.Unit;

public sealed class ActivitySerializedShapeSourceTests
{
    [Fact]
    public async Task Scoped_type_conversion_is_opaque_instead_of_advertising_default_member_names()
    {
        var wire = JsonConversionContract.SerializeToElement(new ScopedTypePayload());
        Assert.True(wire.TryGetProperty("external-name", out _));
        Assert.False(wire.TryGetProperty("displayName", out _));
        using var host = ResultHost(typeof(ScopedTypeResultActivity));
        var version = host.Version<ScopedTypeResultActivity>();
        foreach (var path in new[] { Array.Empty<string>(), new[] { "displayName" }, new[] { "external-name" } })
        {
            var shape = (await host.Source.DescribeResultAsync(version, "$result", [.. path], new()))!;
            Assert.Equal(ActivitySerializedShapeState.Unknown, shape.State);
            Assert.Equal("activity.shape.conversion-contract-opaque", shape.ReasonCode);
            Assert.Empty(shape.Members);
        }
    }

    [Fact]
    public async Task Scoped_member_conversion_is_opaque_for_whole_and_selected_metadata()
    {
        var wire = JsonConversionContract.SerializeToElement(new ScopedMemberPayload());
        Assert.True(wire.GetProperty("value").TryGetProperty("selected-name", out _));
        using var host = ResultHost(typeof(ScopedMemberResultActivity));
        var version = host.Version<ScopedMemberResultActivity>();
        var root = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Known, root.State);
        Assert.Equal("activity.shape.conversion-contract-opaque", Member(root, "value").ReasonCode);
        foreach (var path in new[] { new[] { "value" }, new[] { "value", "displayName" }, new[] { "value", "selected-name" } })
        {
            var shape = (await host.Source.DescribeResultAsync(version, "$result", [.. path], new()))!;
            Assert.Equal(ActivitySerializedShapeState.Unknown, shape.State);
            Assert.Equal("activity.shape.conversion-contract-opaque", shape.ReasonCode);
            Assert.Empty(shape.Members);
        }
    }

    [JsonConversion(MemberMappings = ["external-name=DisplayName"])]
    public sealed class ScopedTypePayload { public string DisplayName { get; set; } = "typed"; }
    public sealed class PlainScopedPayload { public string DisplayName { get; set; } = "member"; }
    public sealed class ScopedMemberPayload
    {
        [JsonConversion(MemberMappings = ["selected-name=DisplayName"])]
        public PlainScopedPayload Value { get; set; } = new();
    }
    public sealed class ScopedTypeResultActivity : MetadataResultActivity<ScopedTypePayload>;
    public sealed class ScopedMemberResultActivity : MetadataResultActivity<ScopedMemberPayload>;

    [Fact]
    public async Task A_member_kept_out_of_the_shape_is_serialized_and_not_offered()
    {
        var wire = JsonSerializer.SerializeToElement(new ShapeIgnoredPayload(), ActivityValueJsonProfile.CreateOptions());
        Assert.Equal("on the wire", wire.GetProperty("carried").GetString());
        Assert.Equal("on the wire", wire.GetProperty("inherited").GetString());
        using var host = ResultHost(typeof(ShapeIgnoredResultActivity));
        var version = host.Version<ShapeIgnoredResultActivity>();

        var root = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        var carried = (await host.Source.DescribeResultAsync(version, "$result", ["carried"], new()))!;
        var inherited = (await host.Source.DescribeResultAsync(version, "$result", ["inherited"], new()))!;

        Assert.Equal(ActivitySerializedShapeState.Known, root.State);
        Assert.Equal(["offered"], root.Members.Select(member => member.SerializedName));
        Assert.Equal("activity.shape.member-not-declared", carried.ReasonCode);     // a read of it is refused at publication
        Assert.Equal("activity.shape.member-not-declared", inherited.ReasonCode);   // an override keeps its base's marker
    }

    [Fact]
    public async Task The_HTTP_endpoints_request_offers_its_form_and_not_its_files()
    {
        // #6954: the endpoint gives uploaded files as its Files result and leaves them off its Request.
        using var host = new Host();
        host.CopyMetadataAssembly(typeof(Elsa.Activities.Http.Activities.HttpEndpoint).Assembly);
        var version = host.Version<Elsa.Activities.Http.Activities.HttpEndpoint>();

        // As an author picks: below the endpoint's Request output.
        var request = (await host.Source.DescribeResultAsync(version, "Request", [], new()))!;
        var files = (await host.Source.DescribeResultAsync(version, "Request", ["files"], new()))!;
        var result = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;

        Assert.True(request.State == ActivitySerializedShapeState.Known, request.ReasonCode);
        Assert.Contains(request.Members, member => member.SerializedName == "form");
        Assert.DoesNotContain(request.Members, member => member.SerializedName == "files");
        Assert.Equal("activity.shape.member-not-declared", files.ReasonCode);
        Assert.Contains(result.Members, member => member.SerializedName == "files");     // the endpoint's own Files result
    }

    public abstract class ShapeIgnoredBasePayload
    {
        [JsonShapeIgnore]
        public virtual string Inherited { get; set; } = "on the wire";
    }
    public sealed class ShapeIgnoredPayload : ShapeIgnoredBasePayload
    {
        public string Offered { get; set; } = "offered";
        [JsonShapeIgnore]
        public string Carried { get; set; } = "on the wire";
        public override string Inherited { get; set; } = "on the wire";
    }
    public sealed class ShapeIgnoredResultActivity : MetadataResultActivity<ShapeIgnoredPayload>;

    [Fact]
    public async Task Scoped_member_conversion_inherits_across_an_ancestor_without_a_declaration()
    {
        var wire = JsonConversionContract.SerializeToElement(new ScopedDerivedPayload());
        Assert.True(wire.GetProperty("value").TryGetProperty("inherited-name", out _));
        using var host = ResultHost(typeof(ScopedDerivedResultActivity));
        var version = host.Version<ScopedDerivedResultActivity>();
        var root = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        Assert.Equal("activity.shape.conversion-contract-opaque", Member(root, "value").ReasonCode);
        var selected = (await host.Source.DescribeResultAsync(version, "$result", ["value", "displayName"], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Unknown, selected.State);
        Assert.Equal("activity.shape.conversion-contract-opaque", selected.ReasonCode);
    }

    public class ScopedBasePayload
    {
        [JsonConversion(MemberMappings = ["inherited-name=DisplayName"])]
        public virtual PlainScopedPayload Value { get; set; } = new();
    }
    public class ScopedMiddlePayload : ScopedBasePayload;
    public sealed class ScopedDerivedPayload : ScopedMiddlePayload
    {
        public override PlainScopedPayload Value { get; set; } = new();
    }
    public sealed class ScopedDerivedResultActivity : MetadataResultActivity<ScopedDerivedPayload>;

    [Fact]
    public async Task Nullable_enum_converter_is_opaque_for_whole_and_property_metadata_without_constructing_the_converter()
    {
        ObjectEnumConverter.ResetConstructionCount();
        using var whole = ResultHost(typeof(NullableConvertedEnumResultActivity));
        var root = (await whole.Source.DescribeResultAsync(whole.Version<NullableConvertedEnumResultActivity>(), "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Unknown, root.State);
        Assert.Equal(ActivitySerializedValueKind.Unknown, root.Kind);
        Assert.Equal("activity.shape.converter-opaque", root.ReasonCode);
        Assert.Empty(root.Members);

        using var properties = ResultHost(typeof(NullableEnumPropertiesResultActivity));
        var version = properties.Version<NullableEnumPropertiesResultActivity>();
        var payload = (await properties.Source.DescribeResultAsync(version, "$result", [], new()))!;
        var property = Member(payload, "converted");
        Assert.Equal(ActivitySerializedShapeState.Unknown, property.State);
        Assert.Equal(ActivitySerializedValueKind.Unknown, property.Kind);
        Assert.Equal("activity.shape.converter-opaque", property.ReasonCode);
        Assert.True(property.IsNullable);
        var selected = (await properties.Source.DescribeResultAsync(version, "$result", ["converted"], new()))!;
        Assert.Equal("activity.shape.converter-opaque", selected.ReasonCode);
        Assert.Equal(ActivitySerializedShapeState.Unknown, selected.State);
        var nested = (await properties.Source.DescribeResultAsync(version, "$result", ["converted", "state"], new()))!;
        Assert.Equal("activity.shape.converter-opaque", nested.ReasonCode);
        Assert.Null(nested.Type);
        Assert.Equal(0, ObjectEnumConverter.ConstructionCount);
    }

    [Fact]
    public async Task Plain_nullable_enum_remains_a_known_scalar_for_whole_and_property_metadata()
    {
        using var whole = ResultHost(typeof(NullablePlainEnumResultActivity));
        var root = (await whole.Source.DescribeResultAsync(whole.Version<NullablePlainEnumResultActivity>(), "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Known, root.State);
        Assert.Equal(ActivitySerializedValueKind.Scalar, root.Kind);
        using var properties = ResultHost(typeof(NullableEnumPropertiesResultActivity));
        var selected = (await properties.Source.DescribeResultAsync(properties.Version<NullableEnumPropertiesResultActivity>(), "$result", ["plain"], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Known, selected.State);
        Assert.Equal(ActivitySerializedValueKind.Scalar, selected.Kind);
        Assert.True(selected.IsNullable);
    }

    [Fact]
    public void Actual_activity_profile_uses_the_underlying_enum_converter_for_nullable_whole_and_property_values()
    {
        ObjectEnumConverter.ResetConstructionCount();
        var options = ActivityValueJsonProfile.CreateOptions();
        var whole = JsonSerializer.SerializeToElement<ConvertedEnum?>(ConvertedEnum.Ready, options);
        Assert.Equal(JsonValueKind.Object, whole.ValueKind);
        Assert.Equal("ready", whole.GetProperty("state").GetString());
        var payload = JsonSerializer.SerializeToElement(new NullableEnumProperties { Converted = ConvertedEnum.Ready, Plain = PlainEnum.Ready }, options);
        Assert.Equal(JsonValueKind.Object, payload.GetProperty("converted").ValueKind);
        Assert.Equal("ready", payload.GetProperty("converted").GetProperty("state").GetString());
        Assert.Equal(7, payload.GetProperty("plain").GetInt32());
        Assert.Equal(7, JsonSerializer.SerializeToElement<PlainEnum?>(PlainEnum.Ready, options).GetInt32());
        Assert.Equal(JsonValueKind.Null, JsonSerializer.SerializeToElement<ConvertedEnum?>(null, options).ValueKind);
        Assert.True(ObjectEnumConverter.ConstructionCount > 0);
    }

    [Fact]
    public async Task Typed_whole_result_without_output_rows_has_literal_serialized_members_and_unchanged_catalog_hash()
    {
        using var host = new Host();
        var version = host.Version<SerializedCustomerFixtureActivity>();
        var originalHash = version.Hash;
        Assert.Empty(version.Outputs);

        var shape = await host.Source.DescribeResultAsync(version, "$result", [], new());
        Assert.NotNull(shape);
        Assert.Equal(ActivitySerializedShapeState.Known, shape.State);
        Assert.Equal(ActivitySerializedValueKind.Object, shape.Kind);
        Assert.Equal(ValueRepresentation.TypedValue, shape.Representation);
        Assert.False(shape.IsNullable);
        Assert.Contains(shape.Members, x => x.SerializedName == "customer.id");
        Assert.Contains(shape.Members, x => x.SerializedName == "");
        Assert.DoesNotContain(shape.Members, x => x.SerializedName is "hidden" or "publicField");
        Assert.False(Member(shape, "nonNullableRead").IsNullable); // AllowNull changes WriteState only.
        Assert.True(Member(shape, "nullableRead").IsNullable); // MaybeNull changes ReadState only.
        Assert.Equal(ActivitySerializedPresence.Optional, Member(shape, "defaultCount").Presence);
        Assert.Null(shape.IsSensitive);
        Assert.Null(shape.IsCredential);
        Assert.Equal(ActivityValueJsonProfile.Revision, shape.ProfileRevision);
        Assert.StartsWith("sha256:", shape.SourceContractRevision);
        Assert.StartsWith("sha256:", shape.MetadataRevision);
        Assert.Equal(originalHash, new DefaultActivityDefinitionHasher().Hash(version.Definition, version));
        var serialized = JsonSerializer.SerializeToElement(new SerializedCustomer(), ActivityValueJsonProfile.CreateOptions());
        Assert.All(serialized.EnumerateObject(), property => Assert.Contains(shape.Members, member => member.SerializedName == property.Name));
        Assert.False(serialized.TryGetProperty("hidden", out _));
        Assert.False(serialized.TryGetProperty("defaultCount", out _));

        var id = await host.Source.DescribeResultAsync(version, "$result", ["customer.id"], new());
        Assert.Equal(new TypeReference("Guid"), id!.Type);
        Assert.Equal(ActivitySerializedShapeState.Known, id.State);
        var empty = await host.Source.DescribeResultAsync(version, "$result", [""], new());
        Assert.Equal(new TypeReference("String"), empty!.Type);
        var split = await host.Source.DescribeResultAsync(version, "$result", ["customer", "id"], new());
        Assert.Equal("activity.shape.member-not-declared", split!.ReasonCode);
    }

    [Fact]
    public async Task Member_query_keeps_optional_nullable_prefixes_and_collection_map_contracts()
    {
        using var host = new Host();
        var version = host.Version<SerializedCustomerFixtureActivity>();
        var root = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        var addresses = Member(root, "addresses");
        Assert.Equal(CollectionKind.List, addresses.Type!.CollectionKind);
        Assert.Equal(ActivitySerializedValueKind.Collection, addresses.Kind);
        Assert.Equal(ValueRepresentation.StructuredValue, addresses.Representation);
        Assert.NotNull(addresses.Element);
        Assert.Equal(CollectionKind.HashSet, Member(root, "tags").Type!.CollectionKind);
        Assert.Equal(ActivitySerializedValueKind.Map, Member(root, "addressByKey").Kind);

        var optional = (await host.Source.DescribeResultAsync(version, "$result", ["optionalAddress", "city"], new()))!;
        Assert.Equal(ActivitySerializedPresence.Optional, optional.Presence);
        Assert.False(optional.IsNullable); // Null is omitted at this prefix, not emitted as a null member.
        var nullable = (await host.Source.DescribeResultAsync(version, "$result", ["nullableAddress", "city"], new()))!;
        Assert.True(nullable.IsNullable);
        var keyed = (await host.Source.DescribeResultAsync(version, "$result", ["addressByKey", "Paris.London", "city"], new()))!;
        Assert.Equal(ActivitySerializedPresence.Optional, keyed.Presence);
        Assert.True(keyed.IsNullable);
        var indexed = (await host.Source.DescribeResultAsync(version, "$result", ["addresses", "0", "city"], new()))!;
        Assert.Equal("activity.shape.member-parent-not-object", indexed.ReasonCode);
    }

    [Fact]
    public async Task Override_JSON_attributes_follow_the_actual_declaration_instead_of_inheriting_base_policy()
    {
        using var host = ResultHost(typeof(OverrideResultActivity));
        var version = host.Version<OverrideResultActivity>();
        var shape = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        var json = JsonSerializer.SerializeToElement(new SerializedOverridePayload {
            Name = "Ada", Optional = null, Removed = "not emitted", Hidden = "not emitted"
        }, ActivityValueJsonProfile.CreateOptions());
        Assert.Equal(ActivitySerializedShapeState.Known, shape.State);
        Assert.True(json.TryGetProperty("name", out _));
        Assert.True(json.TryGetProperty("optional", out var nullable));
        Assert.Equal(JsonValueKind.Null, nullable.ValueKind);
        Assert.False(json.TryGetProperty("removed", out _));
        Assert.False(json.TryGetProperty("hidden", out _));
        Assert.Equal(ActivitySerializedPresence.Required, Member(shape, "optional").Presence);
        Assert.True(Member(shape, "optional").IsNullable);
        var selected = (await host.Source.DescribeResultAsync(version, "$result", ["name"], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Known, selected.State);
        Assert.Equal(new TypeReference("String"), selected.Type);
        foreach (var ignored in new[] { "removed", "hidden" })
            Assert.Equal("activity.shape.member-not-declared", (await host.Source.DescribeResultAsync(version, "$result", [ignored], new()))!.ReasonCode);
    }

    [Theory]
    [InlineData(typeof(RenamedOverrideResultActivity))]
    [InlineData(typeof(RenamedShadowResultActivity))]
    [InlineData(typeof(IgnoredShadowResultActivity))]
    public async Task Unsupported_override_or_shadow_serialized_name_collisions_stay_unknown(Type activityType)
    {
        using var host = ResultHost(activityType);
        var shape = (await host.Source.DescribeResultAsync(host.Version(activityType), "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Unknown, shape.State);
        Assert.Equal("activity.shape.override-contract-unsupported", shape.ReasonCode);
        Assert.Empty(shape.Members);
    }

    [Fact]
    public async Task A_declared_activity_key_resolves_its_exact_result_metadata()
    {
        using var host = ResultHost(typeof(DeclaredKeyResultActivity));
        var version = host.Version<DeclaredKeyResultActivity>();
        Assert.Equal("Fixture.DeclaredKey", version.Definition.ActivityTypeKey);

        var shape = await host.Source.DescribeResultAsync(version, "$result", [], new());

        Assert.Equal(ActivitySerializedShapeState.Known, shape!.State);
        Assert.Equal(new TypeReference("TimeSpan"), shape.Type);
    }

    [Fact]
    public async Task A_declared_activity_key_does_not_select_an_older_CLR_class_with_that_full_name()
    {
        using var host = ResultHost(typeof(global::Fixture.VersionedResultV2), "2.0.0");
        var version = host.Version<global::Fixture.VersionedResultV2>();
        Assert.Equal(typeof(global::Fixture.VersionedResult).FullName, version.Definition.ActivityTypeKey);

        var shape = await host.Source.DescribeResultAsync(version, "$result", [], new());

        Assert.Equal(ActivitySerializedShapeState.Known, shape!.State);
        Assert.Equal(new TypeReference("Int32"), shape.Type);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_class_backed_result_uses_only_the_installed_CLR_carrier(bool includeInstalledAssembly)
    {
        const string key = "Elsa.ReadLine";
        using var host = new Host(configure: InstallPrimitives);
        var version = await host.InstalledVersionAsync(key);
        host.CopyMetadataAssembly(typeof(ReadLineLookalike).Assembly);
        if (includeInstalledAssembly)
            host.CopyMetadataAssembly(typeof(ReadLineActivity).Assembly);

        var shape = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;

        if (includeInstalledAssembly)
        {
            Assert.True(shape.State == ActivitySerializedShapeState.Known, shape.ReasonCode);
            Assert.Equal(["line"], shape.Members.Select(member => member.SerializedName));
        }
        else
        {
            Assert.Equal(ActivitySerializedShapeState.Unavailable, shape.State);
            Assert.Equal("activity.shape.metadata-type-unavailable", shape.ReasonCode);
        }
        Assert.Equal(0, host.RuntimeRegistryResolutionCount);
    }

    [Theory]
    [InlineData(typeof(ReadLineActivity), "Elsa.ReadLine")]
    [InlineData(typeof(WriteLineActivity), "Elsa.WriteLine")]
    public async Task Installed_primitives_keep_their_folder_catalog_hash_and_serialized_shape(Type activity, string key)
    {
        using var installed = new Host(configure: InstallPrimitives);
        using var folder = new Host();
        installed.CopyMetadataAssembly(activity.Assembly);
        folder.CopyMetadataAssembly(activity.Assembly);
        var installedVersion = await installed.InstalledVersionAsync(key);
        var folderVersion = folder.Version(activity);
        Assert.Equal(folderVersion.Hash, installedVersion.Hash);

        var expected = (await folder.Source.DescribeResultAsync(folderVersion, "$result", [], new()))!;
        var actual = (await installed.Source.DescribeResultAsync(installedVersion, "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Known, expected.State);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
    }

    [Fact]
    public async Task An_installed_newer_version_cannot_substitute_for_the_admitted_metadata_pin()
    {
        using var host = new Host(configure: InstallPrimitives);
        host.CopyMetadataAssembly(typeof(ReadLineActivity).Assembly);
        var installed = await host.InstalledVersionAsync("Elsa.ReadLine");
        Assert.True(SemVer.TryParse(installed.Version, out var release));
        var older = $"{release.Major}.0.0-0";
        Assert.True(SemVer.TryParse(older, out var pin) && release > pin);
        var version = installed with { Version = older };
        version = version with { Hash = new DefaultActivityDefinitionHasher().Hash(version.Definition, version) };

        var shape = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;

        Assert.Equal(ActivitySerializedShapeState.Unavailable, shape.State);
        Assert.Equal("activity.shape.source-version-unavailable", shape.ReasonCode);
    }

    [Fact]
    public async Task Folder_only_discovery_still_refuses_duplicate_producers()
    {
        using var host = new Host();
        host.CopyMetadataAssembly(typeof(ReadLineActivity).Assembly);
        var version = host.Version<ReadLineActivity>();
        host.CopyMetadataAssembly(typeof(ReadLineLookalike).Assembly);

        var shape = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;

        Assert.Equal(ActivitySerializedShapeState.Unavailable, shape.State);
        Assert.Equal("activity.shape.source-version-unavailable", shape.ReasonCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_installed_CLR_binding_refuses_a_rebuilt_or_duplicate_asset(bool duplicate)
    {
        using var host = new Host(configure: InstallPrimitives);
        var version = await host.InstalledVersionAsync("Elsa.ReadLine");
        var type = typeof(ReadLineActivity);
        var asset = host.CopyMetadataAssembly(type.Assembly);
        if (duplicate)
            host.CopyMetadataAssembly(type.Assembly, "duplicate.dll");
        else
        {
            // Change the module identifier on a disposable copy while keeping the assembly name, type, and version.
            var bytes = File.ReadAllBytes(asset);
            var id = type.Module.ModuleVersionId.ToByteArray();
            var offset = bytes.AsSpan().IndexOf(id);
            Assert.True(offset >= 0);
            Assert.Equal(offset, bytes.AsSpan().LastIndexOf(id));
            bytes[offset] ^= 0x80;
            File.WriteAllBytes(asset, bytes);
            Assert.Equal(type.Assembly.FullName, System.Reflection.AssemblyName.GetAssemblyName(asset).FullName);
        }

        var shape = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;

        Assert.Equal(ActivitySerializedShapeState.Unavailable, shape.State);
        Assert.Equal("activity.shape.metadata-type-unavailable", shape.ReasonCode);
    }

    private static void InstallPrimitives(IServiceCollection services)
    {
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
        services.AddSingleton<RuntimeActivityRegistration>(_ =>
            throw new InvalidOperationException("The CLR metadata source cannot resolve legacy declarations."));
    }

    [Runtime.Core.Attributes.Activity("Elsa.ReadLine")]
    public sealed class ReadLineLookalike : MetadataResultActivity<int>
    {
        public ReadLineLookalike() => throw new InvalidOperationException("Metadata discovery cannot activate an activity.");
    }

    [Fact]
    public async Task Named_projection_is_bound_to_the_exact_source_version_and_output_identity()
    {
        using var host = new Host();
        var version = host.Version<UnannotatedFixtureActivity>();
        var output = Assert.Single(version.Outputs);
        var shape = await host.Source.DescribeResultAsync(version, output.ReferenceKey, [], new());
        Assert.Equal(new TypeReference("String"), shape!.Type);
        Assert.Equal(ActivitySerializedShapeState.Known, shape.State);
        Assert.Equal(ActivitySerializedPresence.Required, shape.Presence);

        var missing = await host.Source.DescribeResultAsync(version, "not-an-output", [], new());
        Assert.Equal("activity.shape.projection-not-declared", missing!.ReasonCode);
        var stale = version with { Hash = "not-the-current-projection" };
        Assert.Equal("activity.shape.source-contract-mismatch", (await host.Source.DescribeResultAsync(stale, "$result", [], new()))!.ReasonCode);
        Assert.Null(await host.Source.DescribeResultAsync(version with { SourceId = "another-source" }, "$result", [], new()));
        Assert.Equal(ActivitySerializedShapeState.Unavailable,
            (await host.Source.DescribeResultAsync(version with { ConsumerSchemaVersion = "unsupported" }, "$result", [], new()))!.State);
    }

    [Fact]
    public async Task Declared_type_describes_members_under_the_activity_value_profile()
    {
        using var host = new Host([Descriptor("shop.address", typeof(SerializedAddress))]);
        var shape = (await host.Source.DescribeDeclaredTypeAsync(new("shop.address"), "owner", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, shape.State);
        Assert.Equal("activity.shape.declared-type", shape.ReasonCode);
        Assert.Equal(ActivitySerializedValueKind.Object, shape.Kind);
        Assert.Equal(new TypeReference("shop.address"), shape.Type);
        Assert.Equal(["city", "zipCode"], shape.Members.Select(x => x.SerializedName).Order());
        Assert.All(shape.Members, member => Assert.Equal(ActivitySerializedShapeState.Declared, member.Shape.State));
        Assert.Equal(ActivityValueJsonProfile.Revision, shape.ProfileRevision);
        Assert.Equal("owner", shape.SourceContractRevision);
        var city = (await host.Source.DescribeDeclaredTypeAsync(new("shop.address"), "owner", ["city"], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, city.State);
        Assert.Equal(ActivitySerializedValueKind.Scalar, city.Kind);
        var unknown = await host.Source.DescribeDeclaredTypeAsync(new(typeof(MetadataOnlyPayload).FullName!), "owner", [], new());
        Assert.Equal("activity.shape.type-not-admitted", unknown!.ReasonCode);
        Assert.Equal(0, host.RuntimeRegistryResolutionCount);
    }

    [Theory]
    [InlineData(CollectionKind.List)]
    [InlineData(CollectionKind.Array)]
    [InlineData(CollectionKind.HashSet)]
    public async Task Declared_collection_describes_its_item_members(CollectionKind kind)
    {
        using var host = new Host([Descriptor("shop.address", typeof(SerializedAddress))]);
        var declared = new TypeReference("shop.address", kind);
        var shape = (await host.Source.DescribeDeclaredTypeAsync(declared, "owner", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, shape.State);
        Assert.Equal("activity.shape.declared-type", shape.ReasonCode);
        Assert.Equal(ActivitySerializedValueKind.Collection, shape.Kind);
        Assert.Equal(declared, shape.Type);
        Assert.Empty(shape.Members);
        var item = Assert.IsType<ActivitySerializedShape>(shape.Element);
        Assert.Equal(ActivitySerializedShapeState.Declared, item.State);
        Assert.Equal(ActivitySerializedValueKind.Object, item.Kind);
        Assert.Equal(["city", "zipCode"], item.Members.Select(x => x.SerializedName).Order());
        Assert.All(item.Members, member => Assert.Equal(ActivitySerializedShapeState.Declared, member.Shape.State));
    }

    [Fact]
    public async Task Declared_dictionary_describes_its_value_members_and_selected_paths_stay_unbound()
    {
        using var host = new Host([Descriptor("shop.address", typeof(SerializedAddress)),
            Descriptor("shop.converted", typeof(ConverterPayload))]);
        var dictionary = new TypeReference("shop.address", CollectionKind.Dictionary);
        var map = (await host.Source.DescribeDeclaredTypeAsync(dictionary, "workflow:draft:revision:input", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, map.State);
        Assert.Equal(ActivitySerializedValueKind.Map, map.Kind);
        Assert.Equal(dictionary, map.Type);
        Assert.Equal("workflow:draft:revision:input", map.SourceContractRevision);
        var value = Assert.IsType<ActivitySerializedShape>(map.MapValue);
        Assert.Equal(ActivitySerializedShapeState.Declared, value.State);
        Assert.Equal(["city", "zipCode"], value.Members.Select(x => x.SerializedName).Order());
        // Pickers ask for selected paths; those keep the unbound answer for every collection kind.
        foreach (var kind in new[] { CollectionKind.List, CollectionKind.Dictionary })
        {
            var selected = (await host.Source.DescribeDeclaredTypeAsync(new("shop.address", kind), "owner", ["city"], new()))!;
            Assert.Equal("activity.shape.serialization-profile-unbound", selected.ReasonCode);
            Assert.Null(selected.Type);
        }
        // An item type with no describable members keeps the unbound answer for the whole collection.
        var opaque = (await host.Source.DescribeDeclaredTypeAsync(new("shop.converted", CollectionKind.List), "owner", [], new()))!;
        Assert.Equal("activity.shape.serialization-profile-unbound", opaque.ReasonCode);
        Assert.Null(opaque.Element);
    }

    [Fact]
    public async Task Declared_type_keeps_the_unbound_answer_when_no_members_can_be_described()
    {
        using var host = new Host([Descriptor("shop.address", typeof(SerializedAddress)),
            Descriptor("shop.converted", typeof(ConverterPayload))]);
        var missing = (await host.Source.DescribeDeclaredTypeAsync(new("shop.address"), "owner", ["missing"], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Unknown, missing.State);
        Assert.Equal("activity.shape.serialization-profile-unbound", missing.ReasonCode);
        Assert.Null(missing.Type);
        var dictionary = new TypeReference("shop.address", CollectionKind.Dictionary);
        var selected = (await host.Source.DescribeDeclaredTypeAsync(dictionary, "owner", ["any.key", "city"], new()))!;
        Assert.Null(selected.Type);
        Assert.Equal(ActivitySerializedPresence.Unknown, selected.Presence);
        var opaque = (await host.Source.DescribeDeclaredTypeAsync(new("shop.converted"), "owner", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Unknown, opaque.State);
        Assert.Equal("activity.shape.serialization-profile-unbound", opaque.ReasonCode);
        Assert.Empty(opaque.Members);
    }

    [Fact]
    public async Task Declared_type_members_are_read_without_reading_assembly_files()
    {
        // A dynamic assembly has no file, so any file read or hash would fail and fall back to the unbound answer.
        var module = System.Reflection.Emit.AssemblyBuilder.DefineDynamicAssembly(new("declared-shape-dynamic"),
            System.Reflection.Emit.AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("declared-shape-dynamic");
        var builder = module.DefineType("DynamicPayload", System.Reflection.TypeAttributes.Public | System.Reflection.TypeAttributes.Sealed);
        builder.DefineDefaultConstructor(System.Reflection.MethodAttributes.Public);
        var field = builder.DefineField("_label", typeof(string), System.Reflection.FieldAttributes.Private);
        var property = builder.DefineProperty("Label", System.Reflection.PropertyAttributes.None, typeof(string), null);
        var getter = builder.DefineMethod("get_Label", System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.SpecialName |
            System.Reflection.MethodAttributes.HideBySig, typeof(string), Type.EmptyTypes);
        var il = getter.GetILGenerator();
        il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
        il.Emit(System.Reflection.Emit.OpCodes.Ldfld, field);
        il.Emit(System.Reflection.Emit.OpCodes.Ret);
        property.SetGetMethod(getter);
        using var host = new Host([Descriptor("shop.dynamic", builder.CreateType())]);
        var shape = (await host.Source.DescribeDeclaredTypeAsync(new("shop.dynamic"), "owner", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, shape.State);
        Assert.Equal(["label"], shape.Members.Select(x => x.SerializedName));
        Assert.NotEmpty(shape.MetadataRevision);
    }

    [Fact]
    public async Task Declared_recursive_and_scalar_types_stay_bounded_and_member_free()
    {
        using var host = new Host([Descriptor("shop.recursive", typeof(SerializedRecursive)), Descriptor("String", typeof(string))]);
        var recursive = (await host.Source.DescribeDeclaredTypeAsync(new("shop.recursive"), "owner", [], new(3, 5)))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, recursive.State);
        Assert.InRange(CountMembers(recursive), 0, 5);
        Assert.InRange(Depth(recursive), 0, 3);
        var scalar = (await host.Source.DescribeDeclaredTypeAsync(new("String"), "owner", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, scalar.State);
        Assert.Equal(ActivitySerializedValueKind.Scalar, scalar.Kind);
        Assert.Empty(scalar.Members);
    }

    [Fact]
    public async Task Discovery_never_constructs_a_dto_attribute_getter_or_converter_and_reports_opaque_contracts()
    {
        using var host = ResultHost(typeof(MetadataOnlyResultActivity));
        var safe = (await host.Source.DescribeResultAsync(host.Version<MetadataOnlyResultActivity>(), "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Known, safe.State);
        Assert.Contains(safe.Members, x => x.SerializedName == "throwsOnRead");
        foreach (var (activityType, reason) in new[]
                 {
                     (typeof(ConverterResultActivity), "activity.shape.converter-opaque"), (typeof(ExtensionResultActivity), "activity.shape.extension-data-opaque"),
                     (typeof(IncludeResultActivity), "activity.shape.include-unsupported"), (typeof(PolymorphicResultActivity), "activity.shape.polymorphic-opaque"),
                     (typeof(JsonResultActivity), "activity.shape.dynamic-json")
                 })
        {
            using var opaque = ResultHost(activityType);
            var shape = (await opaque.Source.DescribeResultAsync(opaque.Version(activityType), "$result", [], new()))!;
            Assert.Equal(ActivitySerializedShapeState.Unknown, shape.State);
            Assert.Equal(reason, shape.ReasonCode);
            Assert.Empty(shape.Members);
        }
        using var propertyHost = ResultHost(typeof(PropertyConverterResultActivity));
        var property = await propertyHost.Source.DescribeResultAsync(propertyHost.Version<PropertyConverterResultActivity>(), "$result", ["value", "anything"], new());
        Assert.Equal("activity.shape.converter-opaque", property!.ReasonCode);
        Assert.True(property.IsNullable);

        using var convertedEnum = ResultHost(typeof(ConvertedNullableEnumResultActivity));
        var converted = (await convertedEnum.Source.DescribeResultAsync(convertedEnum.Version<ConvertedNullableEnumResultActivity>(), "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Unknown, converted.State);
        Assert.Equal("activity.shape.converter-opaque", converted.ReasonCode);
        using var holderHost = ResultHost(typeof(NullableEnumHolderActivity));
        var holder = (await holderHost.Source.DescribeResultAsync(holderHost.Version<NullableEnumHolderActivity>(), "$result", [], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Known, holder.State);
        Assert.Equal(ActivitySerializedValueKind.Scalar, Member(holder, "plain").Kind);
        Assert.True(Member(holder, "plain").IsNullable);
        Assert.Equal("activity.shape.converter-opaque", Member(holder, "converted").ReasonCode);
    }

    [Fact]
    public async Task Member_budget_is_global_and_recursive_depth_is_bounded()
    {
        using var host = ResultHost(typeof(RecursiveResultActivity));
        var version = host.Version<RecursiveResultActivity>();
        var bounded = (await host.Source.DescribeResultAsync(version, "$result", [], new(3, 5)))!;
        Assert.Equal(ActivitySerializedShapeState.Truncated, bounded.State);
        Assert.InRange(CountMembers(bounded), 0, 5);
        Assert.InRange(Depth(bounded), 0, 3);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await host.Source.DescribeResultAsync(version, "$result", [], new(), cancellation.Token));
    }

    [Fact]
    public async Task Default_headless_projection_has_API_byte_parity_and_host_replacement_wins()
    {
        var descriptors = new[] { Descriptor("shop.address", typeof(SerializedAddress)) };
        using var host = new Host(descriptors);
        var api = new ExpressionActivityContractCapabilityCatalog(new Types(descriptors), [new Drivers()]);
        Assert.Equal(JsonSerializer.Serialize(api.Types), JsonSerializer.Serialize(host.Capabilities.Types));
        using var blocked = new Host(descriptors, new Capabilities([]));
        Assert.Same(blocked.Replacement, blocked.Capabilities);
        var denied = await blocked.Source.DescribeDeclaredTypeAsync(new("shop.address"), "owner", [], new());
        Assert.Equal("activity.shape.type-not-admitted", denied!.ReasonCode);
    }

    [Fact]
    public async Task Ambiguous_or_case_changed_catalog_aliases_cannot_authorize_a_CLR_shape()
    {
        var descriptor = Descriptor("shop.address", typeof(SerializedAddress));
        using var ambiguous = new Host([descriptor, descriptor]);
        var duplicate = await ambiguous.Source.DescribeDeclaredTypeAsync(new("shop.address"), "owner", [], new());
        Assert.Equal(ActivitySerializedShapeState.Unknown, duplicate!.State);
        using var exact = new Host([descriptor]);
        var wrongCase = await exact.Source.DescribeDeclaredTypeAsync(new("SHOP.ADDRESS"), "owner", [], new());
        Assert.Equal("activity.shape.type-not-admitted", wrongCase!.ReasonCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task API_and_endpoint_free_hosts_share_the_same_type_facts_in_either_registration_order(bool apiFirst)
    {
        var descriptors = new[] { Descriptor("shop.address", typeof(SerializedAddress)) };
        using var headless = new Host(descriptors);
        using var combined = new Host(descriptors, apiBeforeMetadataFeature: apiFirst);
        Assert.Equal(JsonSerializer.Serialize(headless.Capabilities.Types), JsonSerializer.Serialize(combined.Capabilities.Types));
        var left = await headless.Source.DescribeDeclaredTypeAsync(new("shop.address"), "same-owner", [], new());
        var right = await combined.Source.DescribeDeclaredTypeAsync(new("shop.address"), "same-owner", [], new());
        Assert.Equal(JsonSerializer.Serialize(left), JsonSerializer.Serialize(right));
        var leftResult = await headless.Source.DescribeResultAsync(headless.Version<SerializedCustomerFixtureActivity>(), "$result", [], new());
        var rightResult = await combined.Source.DescribeResultAsync(combined.Version<SerializedCustomerFixtureActivity>(), "$result", [], new());
        Assert.Equal(ActivitySerializedShapeState.Known, leftResult!.State);
        Assert.Equal(JsonSerializer.Serialize(leftResult), JsonSerializer.Serialize(rightResult));
    }

    [Fact]
    public async Task Changing_CLR_binding_behind_selectable_alias_changes_the_declared_members()
    {
        using var first = new Host([Descriptor("shop.payload", typeof(SerializedAddress))]);
        using var second = new Host([Descriptor("shop.payload", typeof(SerializedCustomer))]);
        Assert.Equal(JsonSerializer.Serialize(first.Capabilities.Types), JsonSerializer.Serialize(second.Capabilities.Types));
        var left = (await first.Source.DescribeDeclaredTypeAsync(new("shop.payload"), "same-owner", [], new()))!;
        var right = (await second.Source.DescribeDeclaredTypeAsync(new("shop.payload"), "same-owner", [], new()))!;
        Assert.Equal(left.SourceContractRevision, right.SourceContractRevision);
        Assert.Equal(ActivitySerializedShapeState.Declared, left.State);
        Assert.Equal(ActivitySerializedShapeState.Declared, right.State);
        Assert.Equal(["city", "zipCode"], left.Members.Select(x => x.SerializedName).Order());
        Assert.NotEqual(left.Members.Select(x => x.SerializedName).Order(), right.Members.Select(x => x.SerializedName).Order());
    }

    [Fact]
    public async Task Declared_member_names_follow_the_activity_value_profile_and_not_other_writers()
    {
        using var host = new Host([Descriptor("shop.address", typeof(SerializedAddress))]);
        var value = new SerializedAddress { City = "Paris" };
        var defaultJson = JsonSerializer.SerializeToElement(value);
        var activityJson = JsonSerializer.SerializeToElement(value, ActivityValueJsonProfile.CreateOptions());
        using var caller = JsonDocument.Parse("{\"CITY\":\"Paris\"}");
        Assert.True(defaultJson.TryGetProperty("City", out _));
        Assert.True(activityJson.TryGetProperty("city", out _));
        Assert.True(caller.RootElement.Clone().TryGetProperty("CITY", out _));
        var declared = (await host.Source.DescribeDeclaredTypeAsync(new("shop.address"), "owner", ["city"], new()))!;
        Assert.Equal(ActivitySerializedShapeState.Declared, declared.State);
        Assert.Equal("activity.shape.declared-type", declared.ReasonCode);
        foreach (var path in new[] { "City", "CITY" })
        {
            var selection = (await host.Source.DescribeDeclaredTypeAsync(new("shop.address"), "owner", [path], new()))!;
            Assert.Equal(ActivitySerializedShapeState.Unknown, selection.State);
            Assert.Equal("activity.shape.serialization-profile-unbound", selection.ReasonCode);
            Assert.Null(selection.Type);
            Assert.Empty(selection.Members);
        }
    }

    [Fact]
    public async Task Definitive_absence_of_typed_result_is_distinct_from_missing_metadata_authority()
    {
        using var host = ResultHost(typeof(UntypedActivity));
        var version = host.Version<UntypedActivity>();
        var absent = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        Assert.Equal("activity.shape.no-typed-result", absent.ReasonCode);
        Assert.StartsWith("sha256:", absent.MetadataRevision);
        var unavailable = (await host.Source.DescribeResultAsync(version with { Hash = "stale" }, "$result", [], new()))!;
        Assert.Equal("activity.shape.source-contract-mismatch", unavailable.ReasonCode);
    }

    [Fact]
    public async Task Profile_binary_JSON_scalar_keeps_array_type_reference_and_binary_representation()
    {
        using var host = ResultHost(typeof(BinaryResultActivity));
        var shape = (await host.Source.DescribeResultAsync(host.Version<BinaryResultActivity>(), "$result", [], new()))!;
        Assert.Equal(ActivitySerializedValueKind.Scalar, shape.Kind);
        Assert.Equal(CollectionKind.Array, shape.Type!.CollectionKind);
        Assert.Equal(ValueRepresentation.BinaryContent, shape.Representation);
        Assert.Null(shape.Element);
        Assert.Equal(JsonValueKind.String, JsonSerializer.SerializeToElement(new byte[] { 1, 2 }, ActivityValueJsonProfile.CreateOptions()).ValueKind);
    }

    [Fact]
    public async Task Inherited_member_metadata_asset_enters_the_revision_even_with_unchanged_assembly_identity()
    {
        var descriptor = new ClrActivityDescriptor(typeof(InheritedResultActivity).FullName!);
        var current = new ActivityVersionReconciliationModel(null, "1.0.0", descriptor.TypeAlias, "Inherited result", "Tests", null,
            "elsa.clr-activity", ClrAssemblyScanner.SchemaVersion, "elsa.clr-activity", "1", descriptor, [], [], []);
        using var host = new Host(scanner: new FixedScanner(current));
        host.CopyMetadataAssembly(typeof(InheritedResultActivity).Assembly);
        var baseAsset = host.CopyMetadataAssembly(typeof(SerializedShapeBasePayload).Assembly);
        var version = host.Version<InheritedResultActivity>();
        var before = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        Assert.Contains(before.Members, x => x.SerializedName == "inherited.id");
        // A private copied PE overlay preserves assembly identity and metadata, but changes this
        // consulted asset's content. It cannot alter the running test assembly or another test's files.
        using (var overlay = new FileStream(baseAsset, FileMode.Append, FileAccess.Write))
            overlay.WriteByte(0);
        var after = (await host.Source.DescribeResultAsync(version, "$result", [], new()))!;
        Assert.Equal(before.SourceContractRevision, after.SourceContractRevision);
        Assert.Equal(before.Members.Select(x => x.SerializedName), after.Members.Select(x => x.SerializedName));
        Assert.NotEqual(before.MetadataRevision, after.MetadataRevision);
    }

    public sealed class InheritedResult : SerializedShapeBasePayload;
    public sealed class InheritedResultActivity : Runtime.Core.Models.Activity<InheritedResult>
    {
        protected override ValueTask<Runtime.Core.Models.ActivityTransition<InheritedResult>> ExecuteAsync(Runtime.Core.Models.ActivityExecutionContext context) =>
            throw new InvalidOperationException("Metadata discovery cannot execute an activity.");
    }

    public abstract class MetadataResultActivity<T> : Runtime.Core.Models.Activity<T>
    {
        protected override ValueTask<Runtime.Core.Models.ActivityTransition<T>> ExecuteAsync(Runtime.Core.Models.ActivityExecutionContext context) =>
            throw new InvalidOperationException("Metadata discovery cannot execute an activity.");
    }
    [Runtime.Core.Attributes.Activity("Fixture.DeclaredKey")]
    [Runtime.Core.Attributes.Version("1.0.0")]
    public sealed class DeclaredKeyResultActivity : MetadataResultActivity<TimeSpan>;

    public sealed class MetadataOnlyResultActivity : MetadataResultActivity<MetadataOnlyPayload>;
    public sealed class ConverterResultActivity : MetadataResultActivity<ConverterPayload>;
    public sealed class ConvertedNullableEnumResultActivity : MetadataResultActivity<ConvertedEnum?>;
    public sealed class NullableEnumHolderActivity : MetadataResultActivity<NullableEnumHolder>;
    public sealed class PropertyConverterResultActivity : MetadataResultActivity<PropertyConverterPayload>;
    public sealed class ExtensionResultActivity : MetadataResultActivity<ExtensionDataPayload>;
    public sealed class IncludeResultActivity : MetadataResultActivity<IncludedFieldPayload>;
    public sealed class PolymorphicResultActivity : MetadataResultActivity<PolymorphicPayload>;
    public sealed class JsonResultActivity : MetadataResultActivity<JsonElement>;
    public sealed class RecursiveResultActivity : MetadataResultActivity<SerializedRecursive>;
    public sealed class BinaryResultActivity : MetadataResultActivity<byte[]>;
    public sealed class OverrideResultActivity : MetadataResultActivity<SerializedOverridePayload>;
    public sealed class RenamedOverrideResultActivity : MetadataResultActivity<SerializedRenamedOverride>;
    public sealed class RenamedShadowResultActivity : MetadataResultActivity<SerializedRenamedShadow>;
    public sealed class IgnoredShadowResultActivity : MetadataResultActivity<SerializedIgnoredShadow>;
    public sealed class NullableConvertedEnumResultActivity : MetadataResultActivity<ConvertedEnum?>;
    public sealed class NullablePlainEnumResultActivity : MetadataResultActivity<PlainEnum?>;
    public sealed class NullableEnumPropertiesResultActivity : MetadataResultActivity<NullableEnumProperties>;
    [JsonConverter(typeof(ObjectEnumConverter))]
    public enum ConvertedEnum { Ready = 7 }
    public enum PlainEnum { Ready = 7 }
    public sealed class NullableEnumProperties
    {
        public ConvertedEnum? Converted { get; set; }
        public PlainEnum? Plain { get; set; }
    }
    public sealed class ObjectEnumConverter : JsonConverter<ConvertedEnum>
    {
        private static int _constructionCount;
        public ObjectEnumConverter() => Interlocked.Increment(ref _constructionCount);
        public static int ConstructionCount => Volatile.Read(ref _constructionCount);
        public static void ResetConstructionCount() => Interlocked.Exchange(ref _constructionCount, 0);
        public override ConvertedEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ConvertedEnum value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("state", "ready");
            writer.WriteEndObject();
        }
    }
    public sealed class UntypedActivity : Runtime.Core.Contracts.IActivity
    {
        public ValueTask<Runtime.Core.Models.ActivityTransition> ExecuteAsync(Runtime.Core.Models.ActivityExecutionContext context) =>
            throw new InvalidOperationException("Metadata discovery cannot execute an activity.");
    }

    private static Host ResultHost(Type activityType, string version = "1.0.0")
    {
        var descriptor = new ClrActivityDescriptor(Runtime.Core.Attributes.ActivityTypeMetadata.GetDeclaredActivityType(activityType) ?? activityType.FullName!);
        var model = new ActivityVersionReconciliationModel(null, version, descriptor.TypeAlias, "Metadata result", "Tests", null,
            "elsa.clr-activity", ClrAssemblyScanner.SchemaVersion, "elsa.clr-activity", "1", descriptor, [], [], []);
        var host = new Host(scanner: new FixedScanner(model));
        host.CopyMetadataAssembly(activityType.Assembly);
        return host;
    }

    private static ActivitySerializedShape Member(ActivitySerializedShape shape, string name) => Assert.Single(shape.Members, x => x.SerializedName == name).Shape;
    private static int CountMembers(ActivitySerializedShape shape) => shape.Members.Length + shape.Members.Sum(x => CountMembers(x.Shape)) +
        (shape.Element is null ? 0 : CountMembers(shape.Element)) + (shape.MapValue is null ? 0 : CountMembers(shape.MapValue));
    private static int Depth(ActivitySerializedShape shape) => new[] { 0 }.Concat(shape.Members.Select(x => 1 + Depth(x.Shape)))
        .Concat(shape.Element is null ? [] : new[] { 1 + Depth(shape.Element) })
        .Concat(shape.MapValue is null ? [] : new[] { 1 + Depth(shape.MapValue) }).Max();
    private static TypeDescriptor Descriptor(string alias, Type type) => new(alias, type, "Payload & Co", "Tests", "json",
        Enum.GetValues<CollectionKind>().ToHashSet(), true, true, new HashSet<string> { "elsa.json", "not-installed" });

    private sealed class Types(params TypeDescriptor[] descriptors) : IVariableTypeDescriptorCatalog
    {
        public IEnumerable<TypeDescriptor> GetDescriptors() => descriptors;
        public IEnumerable<IGrouping<string, TypeDescriptor>> GetDescriptorsByCategory() => descriptors.GroupBy(x => x.Category);
    }
    private sealed class Drivers : IActivityContractStorageDriverProvider
    {
        public IReadOnlyCollection<string> DriverKeys => ["elsa.json"];
    }
    private sealed class FixedScanner(ActivityVersionReconciliationModel model) : IClrAssemblyScanner
    {
        public IReadOnlyList<ActivityVersionReconciliationModel> Scan(string folderPath) => [model];
    }
    private sealed class Capabilities(IReadOnlyCollection<ActivityContractTypeCapability> entries) : IActivityContractCapabilityCatalog
    {
        public IReadOnlyCollection<ActivityContractTypeCapability> Types => entries;
    }

    private sealed class Host : IDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly IServiceScope _scope;
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "serialized-shape-" + Guid.NewGuid().ToString("N"));
        public IActivitySerializedShapeSource Source { get; }
        public IActivityContractCapabilityCatalog Capabilities => _scope.ServiceProvider.GetRequiredService<IActivityContractCapabilityCatalog>();
        public IActivityContractCapabilityCatalog? Replacement { get; }
        public int RuntimeRegistryResolutionCount { get; private set; }

        public Host(TypeDescriptor[]? descriptors = null, IActivityContractCapabilityCatalog? replacement = null,
            IClrAssemblyScanner? scanner = null, bool? apiBeforeMetadataFeature = null, Action<IServiceCollection>? configure = null)
        {
            Directory.CreateDirectory(_folder);
            var assembly = typeof(SerializedCustomerFixtureActivity).Assembly.Location;
            File.Copy(assembly, Path.Combine(_folder, Path.GetFileName(assembly)));
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IVariableTypeDescriptorCatalog>(new Types(descriptors ?? []));
            services.AddSingleton<IActivityContractStorageDriverProvider, Drivers>();
            services.AddSingleton<IActivityDefinitionHasher, DefaultActivityDefinitionHasher>();
            services.AddSingleton<IWellKnownTypeRegistry>(_ =>
            {
                RuntimeRegistryResolutionCount++;
                throw new InvalidOperationException("Shape discovery cannot resolve a runtime registry.");
            });
            Replacement = replacement;
            if (replacement is not null)
                services.AddSingleton(replacement);
            if (apiBeforeMetadataFeature == true)
                new ActivitiesDesignApiFeature().ConfigureServices(services);
            new ClrActivityReconciliationFeature { Options = { FolderPath = _folder, SourceId = "shape-tests" } }.ConfigureServices(services);
            if (apiBeforeMetadataFeature == false)
                new ActivitiesDesignApiFeature().ConfigureServices(services);
            if (scanner is not null)
                services.AddSingleton(scanner);
            configure?.Invoke(services);
            _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            _scope = _provider.CreateScope();
            Source = Assert.Single(_scope.ServiceProvider.GetServices<IActivitySerializedShapeSource>());
            Assert.Same(Capabilities, _scope.ServiceProvider.GetRequiredService<IActivityContractCapabilityCatalog>());
        }

        public ActivityDefinitionVersionModel Version<T>() => Version(typeof(T));

        public ActivityDefinitionVersionModel Version(Type activityType)
        {
            var key = Runtime.Core.Attributes.ActivityTypeMetadata.GetDeclaredActivityType(activityType) ?? activityType.FullName;
            var model = _scope.ServiceProvider.GetRequiredService<IClrAssemblyScanner>().Scan(_folder).Single(x => x.ActivityTypeKey == key);
            return Version(model);
        }

        public async Task<ActivityDefinitionVersionModel> InstalledVersionAsync(string key)
        {
            var source = _scope.ServiceProvider.GetRequiredService<ClrActivityReconciliationSource>();
            return Version(Assert.Single(await source.Read(default), row => row.ActivityTypeKey == key));
        }

        private static ActivityDefinitionVersionModel Version(ActivityVersionReconciliationModel model)
        {
            var definition = new ActivityDefinitionModel("definition", model.ActivityTypeKey, model.Category ?? string.Empty, model.DisplayName, model.Description);
            var version = new ActivityDefinitionVersionModel("version", model.Version, definition.Id, model.ProviderKey, model.ProviderSchemaVersion,
                model.ConsumerKey, model.ConsumerSchemaVersion, JsonSerializer.SerializeToElement(model.Descriptor, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                "CLR", "shape-tests", definition, model.Inputs, model.Outputs, model.DesignFacets, model.ExecutionType, string.Empty);
            return version with { Hash = new DefaultActivityDefinitionHasher().Hash(definition, version) };
        }

        public string CopyMetadataAssembly(System.Reflection.Assembly assembly, string? fileName = null)
        {
            var destination = Path.Combine(_folder, fileName ?? Path.GetFileName(assembly.Location));
            File.Copy(assembly.Location, destination, overwrite: true);
            return destination;
        }

        public void Dispose()
        {
            _scope.Dispose();
            _provider.Dispose();
            Directory.Delete(_folder, recursive: true);
        }
    }
}
