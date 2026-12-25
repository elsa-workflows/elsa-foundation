using System.Collections.Immutable;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Contracts;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Runtime.Core.Serialization;
using Elsa.Expressions.Core.Contracts;
using Elsa.Primitives.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>Binds admitted contracts to configured metadata, without consulting runtime alias authority.</summary>
internal sealed class ClrActivitySerializedShapeSource(
    IOptions<ClrReconciliationOptions> options,
    ClrActivityReconciliationSource reconciliationSource,
    IVariableTypeDescriptorCatalog types,
    IActivityContractCapabilityCatalog capabilities,
    ILogger<ClrActivitySerializedShapeSource> logger,
    IActivityDefinitionHasher? hasher = null,
    IActivityTypeVersionResolver? versionResolver = null) : IActivitySerializedShapeSource
{
    private readonly ClrReconciliationOptions _options = options.Value;
    private readonly IActivityTypeVersionResolver _versions = versionResolver ?? new ActivityTypeVersionResolver();
    private static readonly JsonSerializerOptions DescriptorOptions = new(Elsa.Serialization.Core.JsonBaseline.Options)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public ValueTask<ActivitySerializedShape?> DescribeResultAsync(IActivityDefinitionVersion admittedVersion,
        string projectionKey, ImmutableArray<string> memberPath, ActivitySerializedShapeLimits limits, CancellationToken cancellationToken = default)
    {
        Validate(memberPath, limits, cancellationToken);
        ArgumentNullException.ThrowIfNull(admittedVersion);
        if (!CodeActivityProviders.Contains(admittedVersion.ProviderKey) ||
            admittedVersion.SourceKind != "CLR" || admittedVersion.SourceId != _options.ResolvedSourceId)
            return ValueTask.FromResult<ActivitySerializedShape?>(null);
        var revision = ResultRevision(admittedVersion, projectionKey);
        var registered = admittedVersion.ConsumerKey == ActivityRegistry.CatalogConsumer;
        if (!registered && admittedVersion.ConsumerKey != ClrAssemblyScanner.ProviderKey || admittedVersion.ConsumerSchemaVersion != "1" ||
            admittedVersion.ProviderSchemaVersion != (registered ? RegisteredActivityCatalogModel.SchemaVersion : ClrAssemblyScanner.SchemaVersion))
            return Answer(Unavailable(revision, "activity.shape.contract-schema-unavailable"));
        try
        {
            if (hasher is null || string.IsNullOrWhiteSpace(admittedVersion.Hash) || !Directory.Exists(_options.ResolvedFolderPath))
                return Answer(Unavailable(revision, "activity.shape.source-unavailable"));
            if (!StringComparer.Ordinal.Equals(hasher.Hash(admittedVersion.Definition, admittedVersion), admittedVersion.Hash))
                return Answer(Unavailable(revision, "activity.shape.source-contract-mismatch"));
            var key = admittedVersion.Definition.ActivityTypeKey;
            if (DescribedKey(admittedVersion.DescriptorPayload, registered) != key)
                return Answer(Unavailable(revision, "activity.shape.descriptor-mismatch"));
            var current = reconciliationSource.ReadMatchingVersions(key, admittedVersion.Version, cancellationToken)
                .Take(2).ToArray();
            if (current.Length != 1)
                return Answer(Unavailable(revision, "activity.shape.source-version-unavailable"));
            var (model, installedType) = current[0];
            var registeredDescriptor = model.Descriptor as ActivityDescriptor;
            if (registered ? registeredDescriptor is null : (model.Descriptor as ClrActivityDescriptor)?.TypeAlias != key)
                return Answer(Unavailable(revision, "activity.shape.descriptor-mismatch"));
            var candidate = new ActivityDefinitionVersionModel(admittedVersion.Id, model.Version, admittedVersion.DefinitionId,
                model.ProviderKey, model.ProviderSchemaVersion, model.ConsumerKey, model.ConsumerSchemaVersion,
                admittedVersion.DescriptorPayload, "CLR", _options.ResolvedSourceId,
                admittedVersion.Definition, model.Inputs, model.Outputs, model.DesignFacets, model.ExecutionType, string.Empty);
            if (!StringComparer.Ordinal.Equals(hasher.Hash(admittedVersion.Definition, candidate), admittedVersion.Hash))
                return Answer(Unavailable(revision, "activity.shape.source-contract-mismatch"));

            var dlls = Directory.EnumerateFiles(_options.ResolvedFolderPath, "*.dll", SearchOption.TopDirectoryOnly).ToArray();
            using var context = new MetadataLoadContext(new PathAssemblyResolver(ClrMetadataResolver.BuildResolverPaths(dlls, logger)));
            var activityType = reconciliationSource.UsesInstalledRegistrations
                ? FindInstalledType(context, dlls, installedType, cancellationToken)
                : FindScannedType(context, dlls, key, model.Version, cancellationToken);
            if (activityType is null)
                return Answer(Unavailable(revision, "activity.shape.metadata-type-unavailable"));
            using var activityAsset = File.OpenRead(activityType.Assembly.Location);
            var metadataSeed = Convert.ToHexString(SHA256.HashData(activityAsset)).ToLowerInvariant();
            var results = registered ? RegisteredResultTypes(activityType) : activityType.GetInterfaces().Where(i => i.IsGenericType &&
                i.GetGenericTypeDefinition().FullName == typeof(IActivityResult<>).FullName)
                .Select(i => i.GetGenericArguments()[0]).Distinct().ToArray();
            if (results.Length == 0)
                return Answer(new ClrSerializedShapeReader(revision, limits, cancellationToken, metadataSeed)
                    .UnavailableContract(activityType, "activity.shape.no-typed-result"));
            if (results.Length != 1)
                return Answer(new ClrSerializedShapeReader(revision, limits, cancellationToken, metadataSeed)
                    .UnavailableContract(activityType, "activity.shape.result-contract-ambiguous"));
            var resultType = results[0];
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
                var path = registeredDescriptor is null
                    ? DeclaredOutputPath(resultType, output.Name)
                    : registeredDescriptor.Outputs.SingleOrDefault(x => x.Key == projectionKey)?.Path;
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
            var shape = new ClrSerializedShapeReader(ownerContractIdentity, limits, cancellationToken, hashAssets: false).Read(clrType, declaredType, memberPath);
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

    private static string? DescribedKey(JsonElement payload, bool registered) => registered
        ? payload.Deserialize<ActivityDescriptor>(DescriptorOptions)?.Type
        : payload.Deserialize<ClrActivityDescriptor>(DescriptorOptions)?.TypeAlias;

    private static Type[] RegisteredResultTypes(Type activityType)
    {
        for (var candidate = activityType; candidate is not null; candidate = candidate.BaseType)
            if (candidate.IsGenericType && candidate.GetGenericTypeDefinition().FullName is { } name &&
                (name == typeof(Activity<>).FullName || name == typeof(StatefulActivity<,,>).FullName ||
                    name == typeof(CompositeActivity<>).FullName))
                return [candidate.GetGenericArguments()[0]];
        return [];
    }

    private static string? DeclaredOutputPath(Type resultType, string name)
    {
        var property = resultType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        var attribute = property is null ? null : ReflectionOnlyAttributes.FindAttributeUpPropertyChain(property,
            "Elsa.Activities.Runtime.Core.Attributes.OutputAttribute");
        return attribute is null ? null : attribute.NamedArguments.FirstOrDefault(x => x.MemberName == "Path").TypedValue.Value as string ??
            JsonNamingPolicy.CamelCase.ConvertName(property!.Name);
    }

    private static Type? FindInstalledType(MetadataLoadContext context, IEnumerable<string> dlls, Type? installedType,
        CancellationToken cancellationToken)
    {
        if (installedType?.FullName is not { } typeName || installedType.Assembly.IsDynamic)
            return null;

        var identity = installedType.Assembly.FullName;
        string? matchedPath = null;
        foreach (var dll in dlls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssemblyName name;
            try { name = AssemblyName.GetAssemblyName(dll); }
            catch (BadImageFormatException) { continue; }
            if (!StringComparer.OrdinalIgnoreCase.Equals(name.FullName, identity))
                continue;
            if (matchedPath is not null)
                return null;
            matchedPath = dll;
        }

        if (matchedPath is null)
            return null;

        // Read a configured file through the metadata-only context. Same-name rebuilds cannot stand in for the installed module.
        var assembly = context.LoadFromAssemblyPath(matchedPath);
        var candidate = assembly.GetType(typeName, throwOnError: false, ignoreCase: false);
        return candidate?.Module.ModuleVersionId == installedType.Module.ModuleVersionId &&
            StringComparer.OrdinalIgnoreCase.Equals(candidate.Assembly.FullName, identity) ? candidate : null;
    }

    private Type? FindScannedType(MetadataLoadContext context, IEnumerable<string> dlls, string key, string version,
        CancellationToken cancellationToken)
    {
        var matches = new List<Type>();
        foreach (var dll in dlls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assembly assembly;
            try { assembly = context.LoadFromAssemblyPath(dll); }
            catch (BadImageFormatException) { continue; }
            if (assembly.GetType(key, throwOnError: false, ignoreCase: false) is { } legacyType &&
                ClrAssemblyScanner.DeclaredCatalogKey(legacyType.GetCustomAttributesData()) is null)
                matches.Add(legacyType);

            foreach (var candidate in ReadTypes(assembly))
                if (Matches(cancellationToken, candidate, key, version))
                    matches.Add(candidate);
        }
        return matches.Count == 1 ? matches[0] : null;
    }

    private bool Matches(CancellationToken cancellationToken, Type type, string key, string version)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return ClrAssemblyScanner.DeclaredCatalogKey(type.GetCustomAttributesData()) == key && _versions.Resolve(type, type.Assembly) == version;
        }
        catch (Exception error) when (error is FileNotFoundException or FileLoadException or TypeLoadException or BadImageFormatException)
        {
            return false;
        }
    }

    private static IEnumerable<Type> ReadTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error) { return error.Types.OfType<Type>(); }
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
    private static bool MetadataFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or BadImageFormatException or
        TypeLoadException or ReflectionTypeLoadException or NotSupportedException or InvalidOperationException or ArgumentException or JsonException or
        AmbiguousMatchException or FormatException or OverflowException or System.Security.SecurityException;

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
