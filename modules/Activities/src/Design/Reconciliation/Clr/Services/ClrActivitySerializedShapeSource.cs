using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Core.Services;
using Elsa.Expressions.Core.Contracts;
using Elsa.Primitives.Models;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>Describes the serialized results of installed activities and the declared selectable types.</summary>
internal sealed class ClrActivitySerializedShapeSource(
    IOptions<ClrReconciliationOptions> options,
    IActivityRegistry activities,
    IVariableTypeDescriptorCatalog types,
    IActivityContractCapabilityCatalog capabilities,
    IActivityDefinitionHasher? hasher = null) : IActivitySerializedShapeSource
{
    private static readonly JsonSerializerOptions DescriptorOptions = new(Elsa.Serialization.Core.JsonBaseline.Options)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public ValueTask<ActivitySerializedShape?> DescribeResultAsync(IActivityDefinitionVersion admittedVersion,
        string projectionKey, ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default)
    {
        Validate(memberPath, limits, cancellationToken);
        ArgumentNullException.ThrowIfNull(admittedVersion);
        if (admittedVersion.ProviderKey != ActivityRegistry.CatalogConsumer ||
            admittedVersion.SourceKind != "CLR" || admittedVersion.SourceId != options.Value.SourceId)
            return ValueTask.FromResult<ActivitySerializedShape?>(null);
        var revision = ResultRevision(admittedVersion, projectionKey);
        if (admittedVersion.ConsumerKey != ActivityRegistry.CatalogConsumer || admittedVersion.ConsumerSchemaVersion != RegisteredActivityCatalogModel.SchemaVersion ||
            admittedVersion.ProviderSchemaVersion != RegisteredActivityCatalogModel.SchemaVersion)
            return Answer(Unavailable(revision, "activity.shape.contract-schema-unavailable"));
        try
        {
            if (hasher is null || string.IsNullOrWhiteSpace(admittedVersion.Hash))
                return Answer(Unavailable(revision, "activity.shape.source-unavailable"));
            if (!StringComparer.Ordinal.Equals(hasher.Hash(admittedVersion.Definition, admittedVersion), admittedVersion.Hash))
                return Answer(Unavailable(revision, "activity.shape.source-contract-mismatch"));
            var key = admittedVersion.Definition.ActivityTypeKey;
            if (admittedVersion.DescriptorPayload.Deserialize<ActivityDescriptor>(DescriptorOptions)?.Type != key)
                return Answer(Unavailable(revision, "activity.shape.descriptor-mismatch"));
            if (activities.All.SingleOrDefault(registration => registration.Descriptor.Presentation.IsDiscoverable &&
                    registration.Descriptor.Type == key && RegisteredActivityCatalogModel.CatalogVersion(registration.Descriptor) == admittedVersion.Version) is not { } installed)
                return Answer(Unavailable(revision, "activity.shape.source-version-unavailable"));
            var model = RegisteredActivityCatalogModel.From(installed);
            var candidate = new ActivityDefinitionVersionModel(admittedVersion.Id, model.Version, admittedVersion.DefinitionId,
                model.ProviderKey, model.ProviderSchemaVersion, model.ConsumerKey, model.ConsumerSchemaVersion,
                admittedVersion.DescriptorPayload, "CLR", options.Value.SourceId,
                admittedVersion.Definition, model.Inputs, model.Outputs, model.DesignFacets, model.ExecutionType, string.Empty);
            if (!StringComparer.Ordinal.Equals(hasher.Hash(admittedVersion.Definition, candidate), admittedVersion.Hash))
                return Answer(Unavailable(revision, "activity.shape.source-contract-mismatch"));

            if (installed.ImplementationType is not { } activityType)
                return Answer(DescribeWithoutClass(installed.Descriptor));
            var metadataSeed = activityType.Module.ModuleVersionId.ToString("N");
            if (ResultType(activityType) is not { } resultType)
                return Answer(new ClrSerializedShapeReader(revision, limits, cancellationToken, metadataSeed)
                    .UnavailableContract(activityType, "activity.shape.no-typed-result"));
            var rootType = TypeReferenceFactory.FromClrType(resultType, TypeAliasConvention.CanonicalAlias);
            var prefix = ImmutableArray<string>.Empty;
            OutputDefinition? output = null;
            Type? projectionType = null;
            NullabilityInfo? projectionNullability = null;
            bool? projectionIsNullable = null;
            if (projectionKey != "$result")
            {
                var outputs = admittedVersion.Outputs.Where(x => x.ReferenceKey == projectionKey).ToArray();
                if (outputs.Length != 1)
                    return Answer(Unavailable(revision, "activity.shape.projection-not-declared"));
                output = outputs[0];
                // Preserve the existing producer projection path contract; only the new member suffix is literal.
                var path = installed.Descriptor.Outputs.SingleOrDefault(x => x.Key == projectionKey)?.Path;
                if (path is null)
                    return Answer(Unavailable(revision, "activity.shape.projection-mismatch"));
                if (path != "$")
                {
                    var whole = new ClrSerializedShapeReader(revision, new(1, 4096), cancellationToken, metadataSeed).Read(resultType, rootType, [], false);
                    prefix = whole.Members.Any(x => x.SerializedName == path) ? [path] :
                        path.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToImmutableArray();
                }
                var projectionReader = new ClrSerializedShapeReader(revision, new(0, 1), cancellationToken, metadataSeed);
                var projected = projectionReader.Read(resultType, rootType, prefix, false);
                if (projected.ReasonCode == "activity.shape.member-not-declared" || projected.Type is not null && projected.Type != output.Type)
                    return Answer(Unavailable(revision, "activity.shape.projection-mismatch"));
                if (projectionReader.SelectedType is null)
                    return Answer(projected with
                    {
                        Type = memberPath.IsEmpty ? output.Type : null,
                        Presence = output.IsRequired
                            ? memberPath.IsEmpty ? ActivitySerializedPresence.Required : ActivitySerializedPresence.Unknown
                            : ActivitySerializedPresence.Optional,
                        IsNullable = output.IsRequired && memberPath.IsEmpty ? false : null
                    });
                projectionType = projectionReader.SelectedType;
                projectionNullability = projectionReader.SelectedNullability;
                projectionIsNullable = projected.IsNullable;
                metadataSeed += ":" + projected.MetadataRevision;
            }
            // Member selection starts at the already completed projection envelope. A required producer
            // projection cannot be null on success, even if its original CLR property was nullable.
            var selected = output is null
                ? new ClrSerializedShapeReader(revision, limits, cancellationToken, metadataSeed).Read(resultType, rootType, memberPath, false)
                : new ClrSerializedShapeReader(revision, limits, cancellationToken, metadataSeed).Read(projectionType!, output.Type, memberPath,
                    output.IsRequired ? false : projectionIsNullable,
                    output.IsRequired ? ActivitySerializedPresence.Required : ActivitySerializedPresence.Optional,
                    output.SourceRepresentation, projectionNullability);
            return Answer(selected);
        }
        catch (Exception exception) when (MetadataFailure(exception))
        {
            return Answer(Unavailable(revision, "activity.shape.metadata-unavailable"));
        }

        ActivitySerializedShape DescribeWithoutClass(ActivityDescriptor activity)
        {
            var reader = new SourceActivityShapeReader(activity, revision, limits, cancellationToken);
            if (projectionKey == "$result")
                return activity.Result is { } result
                    ? reader.ReadResult(result, memberPath)
                    : Unavailable(revision, "activity.shape.no-typed-result");
            return activity.Outputs.SingleOrDefault(output => output.Key == projectionKey) is { } output
                ? reader.ReadOutput(output, memberPath)
                : Unavailable(revision, "activity.shape.projection-not-declared");
        }
    }

    public ValueTask<ActivitySerializedShape?> DescribeDeclaredTypeAsync(TypeReference declaredType, string ownerContractIdentity,
        ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default)
    {
        Validate(memberPath, limits, cancellationToken);
        ArgumentNullException.ThrowIfNull(declaredType);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerContractIdentity);
        var admitted = capabilities.Types.Where(x => x.Alias == declaredType.Alias && x.SupportedCollectionKinds.Contains(declaredType.CollectionKind)).ToArray();
        var descriptors = types.GetDescriptors().Where(x => x.Alias == declaredType.Alias && x.SupportedCollectionKinds.Contains(declaredType.CollectionKind)).ToArray();
        if (admitted.Length != 1 || descriptors.Length != 1)
            return Answer(Unknown(null, ownerContractIdentity, "activity.shape.type-not-admitted"));
        // Type admission is not serialization authority: request seeding and other writers can store
        // JSON with other member names. A declared type, or a collection or map of one, is therefore
        // described as Declared, an advisory shape for authoring help that validation treats as unknown.
        // A selected path below a collection, and every other case, keeps the unbound answer.
        var unbound = Unknown(memberPath.IsEmpty ? declaredType : null, ownerContractIdentity, "activity.shape.serialization-profile-unbound");
        var collection = declaredType.CollectionKind != CollectionKind.Single;
        if (collection && !memberPath.IsEmpty)
            return Answer(unbound);
        try
        {
            var clrType = TypeReferenceFactory.Close(descriptors[0].ClrType, declaredType.CollectionKind);
            var shape = new ClrSerializedShapeReader(ownerContractIdentity, limits, cancellationToken).Read(clrType, declaredType, memberPath);
            var described = collection ? shape.Element ?? shape.MapValue : shape;
            return Answer(Describable(shape) && described is not null && Describable(described)
                ? AsDeclared(shape) with { ReasonCode = "activity.shape.declared-type" }
                : unbound);
        }
        catch (Exception exception) when (MetadataFailure(exception))
        {
            return Answer(unbound);
        }
    }

    private static bool Describable(ActivitySerializedShape shape) =>
        shape.State is ActivitySerializedShapeState.Known or ActivitySerializedShapeState.Truncated;

    private static Type? ResultType(Type activityType)
    {
        for (var candidate = activityType; candidate is not null; candidate = candidate.BaseType)
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() is { } definition &&
                (definition == typeof(Activity<>) || definition == typeof(StatefulActivity<,,>) || definition == typeof(CompositeActivity<>)))
                return candidate.GetGenericArguments()[0];
        return null;
    }

    // Every proven node of a declared-type tree becomes Declared, so no member below the root reads as proven.
    private static ActivitySerializedShape AsDeclared(ActivitySerializedShape shape) => shape with
    {
        State = shape.State is ActivitySerializedShapeState.Known or ActivitySerializedShapeState.Truncated ? ActivitySerializedShapeState.Declared : shape.State,
        Members = [.. shape.Members.Select(member => member with { Shape = AsDeclared(member.Shape) })],
        Element = shape.Element is null ? null : AsDeclared(shape.Element),
        MapValue = shape.MapValue is null ? null : AsDeclared(shape.MapValue)
    };

    private static ActivitySerializedShape Unavailable(string revision, string reason) =>
        new(ActivitySerializedShapeState.Unavailable, ActivitySerializedValueKind.Unknown, null, revision, ActivityValueJsonProfile.Revision, string.Empty)
        { ReasonCode = reason };
    private static ActivitySerializedShape Unknown(TypeReference? type, string revision, string reason) =>
        new(ActivitySerializedShapeState.Unknown, ActivitySerializedValueKind.Unknown, type, revision, string.Empty, string.Empty)
        { ReasonCode = reason };
    private static ValueTask<ActivitySerializedShape?> Answer(ActivitySerializedShape shape) => ValueTask.FromResult<ActivitySerializedShape?>(shape);
    private static bool MetadataFailure(Exception exception) => exception is IOException or BadImageFormatException or
        TypeLoadException or ReflectionTypeLoadException or NotSupportedException or InvalidOperationException or ArgumentException or JsonException or
        AmbiguousMatchException or FormatException or OverflowException;

    private static void Validate(ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(limits);
        if (memberPath.IsDefault || memberPath.Any(x => x is null) || memberPath.Length > 128)
            throw new ArgumentException("A literal member path must contain at most 128 non-null segments.", nameof(memberPath));
        if (limits.MaximumDepth is < 0 or > 32 || limits.MaximumMembers is < 0 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(limits), "Metadata response limits must be within the supported bounds.");
    }

    private static string ResultRevision(IActivityDefinitionVersion version, string projectionKey)
    {
        var snapshot = Elsa.Serialization.Core.JsonHashInput.ProjectOpaqueClr(new { version.Id, version.Version, version.Hash, version.ProviderKey,
            version.ProviderSchemaVersion, version.ConsumerKey, version.ConsumerSchemaVersion, version.DescriptorPayload,
            version.SourceKind, version.SourceId, ProjectionKey = projectionKey }, _ => null);
        return "sha256:" + Elsa.Serialization.Core.JsonHashInput.Hash(snapshot);
    }
}
