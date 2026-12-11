using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Contracts;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Extensions;
using Elsa.Primitives.Models;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

using LegacyAttributes = Elsa.Activities.Runtime.Core.Attributes;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>
/// Reflection-only scanner that reads activity-bearing assemblies from a folder via a
/// <see cref="MetadataLoadContext"/> and produces one <see cref="ActivityVersionReconciliationModel"/>
/// per discovered <c>Runtime.Core.Contracts.IActivity</c> implementation. No type is loaded into the execution context, so
/// scanning never runs author code or pollutes the default <see cref="AssemblyLoadContext"/>.
/// </summary>
/// <remarks>
/// Resilient scan: a DLL that exposes no activities is skipped silently; a DLL that fails
/// to load or reflect is logged and skipped; the pass never aborts wholesale. Per-activity faults —
/// an invalid <c>[Version]</c> or an unresolvable assembly version — still throw (the
/// <see cref="ActivityTypeVersionResolver"/> raises a domain exception) so a misconfigured activity is
/// loud rather than silently dropped.
/// </remarks>
public sealed class ClrAssemblyScanner(
    IActivityTypeVersionResolver versionResolver,
    IActivityTypeCategoryResolver categoryResolver,
    ILogger<ClrAssemblyScanner> logger) : IClrAssemblyScanner
{
    public const string ProviderKey = "elsa.clr-activity";
    // 2: an input or output type names a nested collection element (spec 1228 FR-022), e.g. a dictionary of string
    // arrays; version 1 described such a type by its value type alone.
    public const string SchemaVersion = "2";
    private const long MaxJavaScriptSafeInteger = 9007199254740991L;
    // Matched by name: this project does not reference Elsa.Workflows.Runtime.Core, which declares the interface.
    private const string CheckpointParticipantInterfaceFullName = "Elsa.Workflows.Runtime.Core.Contracts.IRuntimeActivityCheckpointParticipant";
    private static readonly string ActivityInterfaceFullName = typeof(Runtime.Core.Contracts.IActivity).FullName!;
    private static readonly string ActivityResultInterfaceFullName = typeof(IActivityResult<>).FullName!;
    private static readonly string RequiredAttributeFullName = typeof(LegacyAttributes.RequiredAttribute).FullName!;
    private static readonly string RequiredMemberAttributeFullName = typeof(RequiredMemberAttribute).FullName!;
    private static readonly string ActivityInputAttributeFullName = typeof(LegacyAttributes.ActivityInputAttribute).FullName!;
    private static readonly string ActivityConnectionAttributeFullName = typeof(LegacyAttributes.ActivityConnectionAttribute).FullName!;
    private static readonly string OutputAttributeFullName = typeof(LegacyAttributes.OutputAttribute).FullName!;
    private static readonly string ActivityInputOptionAttributeFullName = typeof(LegacyAttributes.ActivityInputOptionAttribute).FullName!;
    private static readonly string ActivityStructureAttributeFullName = typeof(LegacyAttributes.ActivityStructureAttribute).FullName!;
    private static readonly string ActivityChildSlotAttributeFullName = typeof(LegacyAttributes.ActivityChildSlotAttribute).FullName!;
    private static readonly string ActivityOutcomeAttributeFullName = typeof(LegacyAttributes.ActivityOutcomeAttribute).FullName!;
    private static readonly string ActivityValueOutcomesAttributeFullName = typeof(LegacyAttributes.ActivityValueOutcomesAttribute).FullName!;
    private static readonly string ActivityScriptOutcomesAttributeFullName = typeof(LegacyAttributes.ActivityScriptOutcomesAttribute).FullName!;
    private static readonly string ActivityCaseOutcomesAttributeFullName = typeof(LegacyAttributes.ActivityCaseOutcomesAttribute).FullName!;
    private static readonly string ActivityAttributeFullName = typeof(LegacyAttributes.ActivityAttribute).FullName!;
    private static readonly string RefusesSecretBindingAttributeFullName = typeof(LegacyAttributes.RefusesSecretBindingAttribute).FullName!;
    private static readonly string ReplacesActivityTypeAttributeFullName = typeof(ReplacesActivityTypeAttribute).FullName!;

    /// <summary>The design facet that records the activity type names an activity declares it replaces.</summary>
    public const string ReplacedActivityTypesFacetKind = "elsa.replaced-activity-types";
    private static readonly string StringTypeFullName = typeof(string).FullName!;
    private static readonly JsonSerializerOptions SerializerOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);

    public IReadOnlyList<ActivityVersionReconciliationModel> Scan(string folderPath)
    {
        if (!Directory.Exists(folderPath))
            return [];

        var folderDlls = Directory.EnumerateFiles(folderPath, "*.dll", SearchOption.TopDirectoryOnly).ToList();
        if (folderDlls.Count == 0)
            return [];

        using var context = new MetadataLoadContext(new PathAssemblyResolver(BuildResolverPaths(folderDlls)));
        var models = new List<ActivityVersionReconciliationModel>();

        foreach (var dll in folderDlls)
        {
            Assembly assembly;
            try
            {
                assembly = context.LoadFromAssemblyPath(dll);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Skipping '{Dll}': assembly could not be loaded for reflection-only scanning.", dll);
                continue;
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                logger.LogWarning(ex, "Partial type load in '{Dll}'; scanning the types that resolved.", dll);
                types = ex.Types.Where(t => t is not null).ToArray()!;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Skipping '{Dll}': types could not be reflected.", dll);
                continue;
            }

            foreach (var type in types)
            {
                bool isActivityType;

                try
                {
                    isActivityType = IsActivityType(type);
                }
                catch (Exception ex) when (IsRecoverableReflectionException(ex))
                {
                    logger.LogWarning(ex, "Skipping type '{Type}' in '{Dll}': interfaces could not be resolved during activity scanning.", type.FullName, dll);
                    continue;
                }

                if (!isActivityType)
                    continue;

                models.Add(
                    BuildModel(type, assembly)
                );
            }
        }

        return models;
    }

    internal IReadOnlyList<ActivityVersionReconciliationModel> ReadRegistered(IEnumerable<Type> types) => types
        .Where(IsActivityType)
        .Distinct()
        .Select(type => BuildModel(type, type.Assembly))
        .ToArray();

    private ActivityVersionReconciliationModel BuildModel(Type type, Assembly assembly)
    {
        var version = versionResolver.Resolve(type, assembly);
        var category = categoryResolver.Resolve(type, assembly);
        var attributes = type.GetCustomAttributesData().ToArray();

        var inputs = new List<InputDefinition>();
        var outputs = new List<OutputDefinition>();

        var properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
        var inputNames = properties
            .Where(property => ReflectionOnlyAttributes.HasAttributeUpPropertyChain(property, ActivityInputAttributeFullName))
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var property in properties)
        {
            if (!ReflectionOnlyAttributes.HasAttributeUpPropertyChain(property, ActivityInputAttributeFullName))
                continue;

            var metadata = ReadActivityInputMetadata(property, property.PropertyType, inputNames, type.FullName!);
            var attribute = ReflectionOnlyAttributes.FindAttributeUpPropertyChain(property, ActivityInputAttributeFullName)!;
            var key = ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.Key)) ?? property.Name;
            var isCredential = ReadNamedBoolArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.IsCredential));
            var isSensitive = isCredential || ReadNamedBoolArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.IsSensitive));
            if (isCredential)
                EnsureCredentialCanBeBound(type, property, key, metadata);

            var connectionAttribute = ReflectionOnlyAttributes.FindAttributeUpPropertyChain(property, ActivityConnectionAttributeFullName);
            var connectionType = connectionAttribute is null
                ? null
                : ReadNamedStringArgument(connectionAttribute, nameof(LegacyAttributes.ActivityConnectionAttribute.ConnectionType));
            var uiHint = metadata.UiHint;
            var defaultSyntax = metadata.DefaultSyntax;
            if (connectionType is { Length: > 0 })
            {
                uiHint ??= "connection-picker";
                defaultSyntax ??= "Connection";
            }

            // Spec 1231 FR-022: a VariableReference<T> or ReadOnlyVariableReference<T> input binds a declared variable. Its
            // catalog type is T, the value type the activity reads; its direction is recorded beside it.
            var inputType = property.PropertyType;
            string? variableAccess = null;
            if (VariableReferenceTypes.TryGet(property.PropertyType, out var access, out var valueType))
            {
                inputType = valueType;
                variableAccess = access == ActivityVariableAccess.ReadWrite ? InputVariableAccess.ReadWrite : InputVariableAccess.Read;
                uiHint ??= InputVariableAccess.UiHint;
                defaultSyntax ??= InputVariableAccess.ExpressionType;
            }

            inputs.Add(new InputDefinition(
                ReferenceKey: key,
                Name: property.Name,
                Type: ToTypeReference(inputType),
                StorageDriverType: null,
                DisplayName: metadata.DisplayName ?? property.Name.Humanize(),
                Category: metadata.Category,
                IsNullable: IsNullable(property),
                Description: metadata.Description,
                Order: metadata.Order,
                UiHint: uiHint,
                UISpecifications: metadata.UiSpecifications,
                IsRequired: variableAccess is not null || HasRequired(property),
                DefaultValue: metadata.DefaultValue,
                DefaultSyntax: defaultSyntax,
                // Null rather than false when not declared, so an input that declares nothing keeps its catalog hash.
                IsSensitive: isSensitive ? true : null,
                IsCredential: isCredential ? true : null,
                // Presentation only, but part of the descriptor hash: a tier-only change on an existing version
                // is refreshed in place by reconciliation instead of raising a hash mismatch.
                Tier: metadata.Tier,
                ConnectionType: string.IsNullOrWhiteSpace(connectionType) ? null : connectionType,
                VariableAccess: variableAccess));
        }

        var resultType = FindTypedActivityResult(type);
        if (resultType is not null)
        {
            foreach (var property in resultType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var attribute = ReflectionOnlyAttributes.FindAttributeUpPropertyChain(property, OutputAttributeFullName);
                if (attribute is null)
                    continue;

                var key = ReadNamedStringArgument(attribute, nameof(LegacyAttributes.OutputAttribute.Key)) ?? property.Name;
                var sourceRepresentation = HasNamedArgument(attribute, nameof(LegacyAttributes.OutputAttribute.HasSourceRepresentation)) &&
                                           ReadNamedBoolArgument(attribute, nameof(LegacyAttributes.OutputAttribute.HasSourceRepresentation))
                    ? ReadNamedEnumArgument<ValueRepresentation>(attribute, nameof(LegacyAttributes.OutputAttribute.SourceRepresentation))
                    : null;
                outputs.Add(new OutputDefinition(
                    ReferenceKey: key,
                    Name: property.Name,
                    Type: ToTypeReference(property.PropertyType),
                    StorageDriverType: null,
                    DisplayName: ReadNamedStringArgument(attribute, nameof(LegacyAttributes.OutputAttribute.DisplayName)) ?? property.Name.Humanize(),
                    Category: null,
                    IsNullable: IsNullable(property),
                    Description: ReadNamedStringArgument(attribute, nameof(LegacyAttributes.OutputAttribute.Description)),
                    IsRequired: !HasNamedArgument(attribute, nameof(LegacyAttributes.OutputAttribute.IsRequired)) ||
                                ReadNamedBoolArgument(attribute, nameof(LegacyAttributes.OutputAttribute.IsRequired)),
                    SourceRepresentation: sourceRepresentation));
            }
        }

        var typeKey = DeclaredCatalogKey(attributes) ?? type.FullName!;
        return new ActivityVersionReconciliationModel(
            Id: null,
            Version: version,
            ActivityTypeKey: typeKey,
            // Preserve the definition name used by persisted version hashes. A CLR display name is
            // authoring presentation and can be refreshed separately through the palette facet.
            DisplayName: type.Name.Humanize(),
            Category: category,
            Description: null,
            ProviderKey: ProviderKey,
            ProviderSchemaVersion: SchemaVersion,
            ConsumerKey: WellKnownRuntimeActivityConsumers.ClrActivity,
            ConsumerSchemaVersion: RuntimeActivityDescriptor.InitialSchemaVersion,
            Descriptor: new ClrActivityDescriptor(typeKey),
            Inputs: inputs,
            Outputs: outputs,
            DesignFacets: BuildDesignFacets(type, attributes),
            // Keep CLR catalog content stable for already-reconciled activity versions. Runtime trigger
            // classification is derived from the CLR descriptor by ExecutableNodeCompiler instead; changing
            // this value in place would invalidate persisted same-version hashes during an upgrade.
            ExecutionType: ActivityExecutionType.Action);
    }

    internal static string? DeclaredCatalogKey(IEnumerable<CustomAttributeData> attributes) =>
        attributes.FirstOrDefault(attribute => attribute.AttributeType.FullName == ActivityAttributeFullName)?
            .ConstructorArguments.FirstOrDefault().Value as string;

    private static IReadOnlyCollection<ActivityDesignFacet> BuildDesignFacets(Type type, IReadOnlyCollection<CustomAttributeData> attributes)
    {
        var facets = new List<ActivityDesignFacet>();

        var structureAttribute = attributes.FirstOrDefault(attribute => attribute.AttributeType.FullName == ActivityStructureAttributeFullName);
        if (structureAttribute is not null)
        {
            var kind = ReadRequiredStringConstructorArgument(structureAttribute, 0);
            var schemaVersion = ReadRequiredStringConstructorArgument(structureAttribute, 1);
            var mode = ReadNamedStringArgument(structureAttribute, nameof(LegacyAttributes.ActivityStructureAttribute.Mode)) ?? "generic";
            var supportsScopedVariables = ReadNamedBoolArgument(structureAttribute, nameof(LegacyAttributes.ActivityStructureAttribute.SupportsScopedVariables));
            var slots = attributes
                .Where(attribute => attribute.AttributeType.FullName == ActivityChildSlotAttributeFullName)
                .Select(ToSlotDescriptor)
                .ToArray();
            var payload = new ActivityStructureDesignFacetPayload(
                mode,
                supportsScopedVariables,
                slots,
                BuildInitialPayload(mode, slots));

            facets.Add(new ActivityDesignFacet(kind, schemaVersion, JsonSerializer.SerializeToElement(payload, SerializerOptions)));
        }

        var paletteAttribute = attributes.FirstOrDefault(attribute => attribute.AttributeType.FullName == typeof(LegacyAttributes.ActivityPaletteAttribute).FullName);
        var displayName = attributes.FirstOrDefault(attribute => attribute.AttributeType.FullName == typeof(DisplayNameAttribute).FullName)?
            .ConstructorArguments.FirstOrDefault().Value as string;
        if (paletteAttribute is not null || !string.IsNullOrWhiteSpace(displayName))
        {
            var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
            if (paletteAttribute is not null)
            {
                payload["containerModes"] = ReadNamedStringArrayArgument(paletteAttribute, nameof(LegacyAttributes.ActivityPaletteAttribute.ContainerModes));
                payload["slotIds"] = ReadNamedStringArrayArgument(paletteAttribute, nameof(LegacyAttributes.ActivityPaletteAttribute.SlotIds));
                payload["ancestorActivityTypes"] = ReadNamedStringArrayArgument(paletteAttribute, nameof(LegacyAttributes.ActivityPaletteAttribute.AncestorActivityTypes));
                payload["resourceKinds"] = ReadNamedStringArrayArgument(paletteAttribute, nameof(LegacyAttributes.ActivityPaletteAttribute.ResourceKinds));
                payload["description"] = ReadNamedStringArgument(paletteAttribute, nameof(LegacyAttributes.ActivityPaletteAttribute.Description));
            }
            if (!string.IsNullOrWhiteSpace(displayName))
                payload["displayName"] = displayName.Trim();
            facets.Add(new ActivityDesignFacet("elsa.activity-palette", "1", JsonSerializer.SerializeToElement(payload, SerializerOptions)));
        }

        var outcomesFacet = BuildOutcomesFacet(type);
        if (outcomesFacet is not null)
            facets.Add(outcomesFacet);

        // Spec 1231 FR-026: the free-name marker is part of the descriptor.
        // The marker (inherited) or an engine script activity: the same fact the runtime contract pins.
        if (VariableReferenceTypes.AccessesUndeclaredVariables(type))
        {
            // A type that declares the marker itself says so, so an analyzed script body never narrows it (FR-028); the
            // member is absent otherwise, which keeps an engine script activity's facet as it was.
            var payload = new Dictionary<string, bool> { [VariableAccessDesignFacet.AccessesUndeclaredVariablesMember] = true };
            if (VariableReferenceTypes.DeclaresAccessesUndeclaredVariables(type))
                payload[VariableAccessDesignFacet.DeclaredMember] = true;
            facets.Add(new ActivityDesignFacet(
                VariableAccessDesignFacet.Kind,
                VariableAccessDesignFacet.SchemaVersion,
                Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(payload)));
        }

        if (Elsa.Activities.Runtime.Core.Attributes.AccessesWorkflowStateAttribute.IsAccessedBy(type))
            facets.Add(new ActivityDesignFacet(WorkflowStateDesignFacet.Kind, WorkflowStateDesignFacet.SchemaVersion,
                JsonSerializer.SerializeToElement(new { declared = Elsa.Activities.Runtime.Core.Attributes.AccessesWorkflowStateAttribute.IsDeclaredBy(type) }, Elsa.Serialization.Core.JsonBaseline.Options)));

        var iconFacet = BuildIconFacet(type);
        if (iconFacet is not null)
            facets.Add(iconFacet);

        var replacedTypesFacet = BuildReplacedActivityTypesFacet(attributes);
        if (replacedTypesFacet is not null)
            facets.Add(replacedTypesFacet);

        return facets;
    }

    /// <summary>
    /// Records <see cref="ReplacesActivityTypeAttribute"/> declarations from the class itself (the attribute is not
    /// inherited) as facet <see cref="ReplacedActivityTypesFacetKind"/> v1 with payload
    /// <c>{ "typeNames": [...] }</c>: trimmed, distinct and ordinally sorted. No declaration, no facet, so every
    /// activity that declares none keeps its catalog content and hash. The payload has no <c>ports</c> member, which
    /// the authoring catalog would read as ports.
    /// </summary>
    private static ActivityDesignFacet? BuildReplacedActivityTypesFacet(IReadOnlyCollection<CustomAttributeData> attributes)
    {
        var typeNames = attributes
            .Where(attribute => attribute.AttributeType.FullName == ReplacesActivityTypeAttributeFullName)
            .Select(attribute => ReadRequiredStringConstructorArgument(attribute, 0).Trim())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return typeNames.Length == 0
            ? null
            : new ActivityDesignFacet(
                ReplacedActivityTypesFacetKind,
                "1",
                JsonSerializer.SerializeToElement(new { typeNames }, SerializerOptions));
    }

    /// <summary>
    /// Reads <see cref="LegacyAttributes.ActivityAttribute.Icon"/> from <paramref name="type"/> or a base class
    /// (MetadataLoadContext does not honour <c>Inherited = true</c>) and, when the value is an
    /// accepted lucide / <c>asset:</c> / <c>ext:</c> name, emits the catalog icon facet.
    /// </summary>
    private static ActivityDesignFacet? BuildIconFacet(Type type)
    {
        for (var current = (Type?)type; current is not null; current = current.BaseType)
        {
            var attribute = current.GetCustomAttributesData()
                .FirstOrDefault(candidate => candidate.AttributeType.FullName == ActivityAttributeFullName);
            if (attribute is null)
                continue;

            var icon = ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityAttribute.Icon));
            var facet = ActivityIconName.ToFacet(icon);
            if (facet is not null)
                return facet;
        }

        return null;
    }

    /// <summary>
    /// Collects <see cref="LegacyAttributes.ActivityOutcomeAttribute"/> declarations from <paramref name="type"/> and its
    /// base chain (the attribute has <c>Inherited = true</c>, but <see cref="MetadataLoadContext"/> does
    /// not honour that automatically). Returns an <c>"elsa.outcomes"</c> facet whose payload contains a
    /// <c>"ports"</c> array consumable by the catalog API, or <see langword="null"/> when no outcomes are
    /// explicitly declared — in which case the studio applies its own "Done" default.
    /// </summary>
    private static ActivityDesignFacet? BuildOutcomesFacet(Type type)
    {
        var outcomes = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CustomAttributeData? valueOutcomes = null;
        CustomAttributeData? caseOutcomes = null;
        string? scriptInput = null;

        for (var current = (Type?)type; current is not null; current = current.BaseType)
        {
            foreach (var attribute in current.GetCustomAttributesData())
            {
                if (attribute.AttributeType.FullName == ActivityValueOutcomesAttributeFullName)
                {
                    valueOutcomes ??= attribute;
                    continue;
                }


                if (attribute.AttributeType.FullName == ActivityCaseOutcomesAttributeFullName)
                {
                    caseOutcomes ??= attribute;
                    continue;
                }

                if (attribute.AttributeType.FullName == ActivityScriptOutcomesAttributeFullName)
                {
                    scriptInput ??= attribute.ConstructorArguments is [{ Value: string scriptKey }] ? scriptKey : null;
                    continue;
                }

                if (attribute.AttributeType.FullName != ActivityOutcomeAttributeFullName)
                    continue;

                if (attribute.ConstructorArguments is [{ Value: string key }] && !string.IsNullOrWhiteSpace(key) && seen.Add(key))
                    outcomes.Add(key);
            }
        }

        var dynamicOutcomes = BuildDynamicOutcomesDescriptor(valueOutcomes) ?? BuildCaseOutcomesDescriptor(caseOutcomes);
        if (outcomes.Count == 0 && dynamicOutcomes is null && scriptInput is null)
            return null;

        var ports = outcomes.Select(name => new { name, type = "outcome" }).ToArray();
        var payload = new Dictionary<string, object> { ["ports"] = ports };
        if (dynamicOutcomes is not null)
            payload["dynamicOutcomes"] = dynamicOutcomes;
        // The input whose script selects with complete(result, outcomes); draft validation checks its literal names.
        if (!string.IsNullOrWhiteSpace(scriptInput))
            payload["scriptInput"] = scriptInput;
        return new ActivityDesignFacet("elsa.outcomes", "1", JsonSerializer.SerializeToElement(payload, SerializerOptions));
    }

    /// <summary>
    /// Projects an <see cref="LegacyAttributes.ActivityValueOutcomesAttribute"/> declaration into a portable descriptor the designer
    /// consumes to render one outcome port per authored item of the source input, plus the unmatched catch-all port —
    /// the design-time counterpart of the per-node outcomes the executable compiler pins from the same input (#926).
    /// </summary>
    private static object? BuildDynamicOutcomesDescriptor(CustomAttributeData? attribute)
    {
        if (attribute is null ||
            attribute.ConstructorArguments is not [{ Value: string sourceInput }] ||
            string.IsNullOrWhiteSpace(sourceInput))
            return null;

        // Absent means the attribute's default catch-all; an explicit null declares none (a RunJavaScript, spec 1208).
        // A default CustomAttributeNamedArgument has no member, so look the arguments up by name instead of FirstOrDefault.
        var named = attribute.NamedArguments.ToDictionary(argument => argument.MemberName, argument => argument.TypedValue.Value, StringComparer.Ordinal);
        var unmatched = named.TryGetValue(nameof(LegacyAttributes.ActivityValueOutcomesAttribute.UnmatchedOutcome), out var unmatchedValue)
            ? unmatchedValue as string
            : "Unmatched";
        var selectsOnEveryCompletion = !named.TryGetValue(nameof(LegacyAttributes.ActivityValueOutcomesAttribute.SelectsOnEveryCompletion), out var selects) || selects is true;
        var descriptor = new Dictionary<string, object>
        {
            ["kind"] = "valuePerItem",
            ["source"] = sourceInput,
            // With items configured: true drops Done (every completion selects an item or the catch-all), false keeps
            // Done next to the items (the Done rule, ADR 0045 §6).
            ["selectsOnEveryCompletion"] = selectsOnEveryCompletion
        };
        if (!string.IsNullOrWhiteSpace(unmatched))
            descriptor["unmatched"] = unmatched;
        return descriptor;
    }


    /// <summary>
    /// Projects an <see cref="LegacyAttributes.ActivityCaseOutcomesAttribute"/> declaration: one outcome per case of a child
    /// slot, named after the case's label, and the mode in which every matching label is selected (spec 1256). It has
    /// no <c>source</c>, so a reader that knows only outcomes taken from an input's values does not read the slot as one.
    /// </summary>
    private static object? BuildCaseOutcomesDescriptor(CustomAttributeData? attribute)
    {
        if (attribute is null ||
            attribute.ConstructorArguments is not [{ Value: string slot }] ||
            string.IsNullOrWhiteSpace(slot))
            return null;

        var descriptor = new Dictionary<string, object>
        {
            ["kind"] = "labelPerCase",
            ["slot"] = slot
        };
        if (ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityCaseOutcomesAttribute.ModeProperty)) is { Length: > 0 } modeProperty &&
            ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityCaseOutcomesAttribute.EveryMatchMode)) is { Length: > 0 } everyMatchMode)
        {
            descriptor["modeProperty"] = modeProperty;
            descriptor["everyMatchMode"] = everyMatchMode;
        }
        return descriptor;
    }

    private static ActivityChildSlotDesignDescriptor ToSlotDescriptor(CustomAttributeData attribute) =>
        new(
            ReadRequiredStringConstructorArgument(attribute, 0),
            ReadRequiredStringConstructorArgument(attribute, 1),
            ReadRequiredStringConstructorArgument(attribute, 2),
            ReadRequiredStringConstructorArgument(attribute, 3),
            ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityChildSlotAttribute.CollectionProperty)),
            ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityChildSlotAttribute.ChildProperty)),
            ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityChildSlotAttribute.LabelProperty)),
            ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityChildSlotAttribute.SlotNameTemplate)))
        {
            ItemIdProperty = ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityChildSlotAttribute.ItemIdProperty)),
            ConditionProperty = ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityChildSlotAttribute.ConditionProperty))
        };

    internal static IReadOnlyDictionary<string, object?> BuildInitialPayload(
        string mode,
        IReadOnlyCollection<ActivityChildSlotDesignDescriptor> slots)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var slot in slots)
        {
            var property = slot.CollectionProperty ?? slot.Property;
            if (payload.ContainsKey(property))
                continue;

            payload[property] = slot.CollectionProperty is not null || slot.Cardinality == LegacyAttributes.ActivityChildSlotCardinalities.Many
                ? Array.Empty<object>()
                : null;
        }

        if (mode == "flowchart")
        {
            payload.TryAdd("connections", Array.Empty<object>());
            payload.TryAdd("startNodeId", null);
            payload.TryAdd("nodeMetadata", new Dictionary<string, object>(StringComparer.Ordinal));
            payload.TryAdd("connectionMetadata", new Dictionary<string, object>(StringComparer.Ordinal));
        }

        return payload;
    }

    private static string ReadRequiredStringConstructorArgument(CustomAttributeData attribute, int index)
    {
        if (attribute.ConstructorArguments.Count <= index || attribute.ConstructorArguments[index].Value is not string value || string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Attribute '{attribute.AttributeType.FullName}' is missing required string constructor argument {index}.");

        return value;
    }

    private static string? ReadNamedStringArgument(CustomAttributeData attribute, string name) =>
        attribute.NamedArguments.FirstOrDefault(argument => argument.MemberName == name).TypedValue.Value as string;

    private static bool ReadNamedBoolArgument(CustomAttributeData attribute, string name)
    {
        var value = attribute.NamedArguments.FirstOrDefault(argument => argument.MemberName == name).TypedValue.Value;
        return value is bool boolValue && boolValue;
    }

    private static TEnum? ReadNamedEnumArgument<TEnum>(CustomAttributeData attribute, string name)
        where TEnum : struct, Enum
    {
        var value = attribute.NamedArguments.FirstOrDefault(argument => argument.MemberName == name).TypedValue.Value;
        return value switch
        {
            TEnum enumValue => enumValue,
            int integer when Enum.IsDefined(typeof(TEnum), integer) => (TEnum)Enum.ToObject(typeof(TEnum), integer),
            _ => null
        };
    }

    /// <summary>
    /// Refuses a credential declaration on an input that could never be bound. A credential input accepts only a secret
    /// reference, so it cannot declare a default (that would be a literal credential in the catalog), and it must sit where
    /// publication accepts a secret reference: a <see cref="string"/> input (a resolved secret is text, and the scanner
    /// declares no CLR input any-typed), not named by the type's <see cref="LegacyAttributes.RefusesSecretBindingAttribute"/>, on a type that
    /// is not a checkpoint participant. <see cref="LegacyAttributes.RefusesSecretBindingAttribute"/> is read for this check only and is never
    /// written to the catalog.
    /// </summary>
    private static void EnsureCredentialCanBeBound(Type type, PropertyInfo property, string inputKey, ActivityInputMetadata metadata)
    {
        if (metadata.DefaultValue.HasValue)
            throw InvalidCredentialDeclaration(type, property, "a credential input cannot declare a default value, which would be a literal credential in the activity catalog.");

        if (!StringComparer.Ordinal.Equals(property.PropertyType.FullName, StringTypeFullName))
            throw InvalidCredentialDeclaration(type, property, $"a credential input must be of type '{StringTypeFullName}', because a secret reference converts only to text; '{property.PropertyType.FullName}' could never be bound.");

        if (ReadSecretRefusingInputKeys(type).Contains(inputKey))
            throw InvalidCredentialDeclaration(type, property, "the activity type names the input in [RefusesSecretBinding], so publication refuses a secret reference on it and a credential input could never be bound.");

        if (type.GetInterfaces().Any(candidate => candidate.FullName == CheckpointParticipantInterfaceFullName))
            throw InvalidCredentialDeclaration(type, property, "the activity type is a checkpoint participant, which reads its inputs outside activation, so publication refuses a secret reference on every input and a credential input could never be bound.");
    }

    // [RefusesSecretBinding] is inherited, which a reflection-only load does not apply, so the type chain is walked.
    private static HashSet<string> ReadSecretRefusingInputKeys(Type type)
    {
        var inputKeys = new HashSet<string>(StringComparer.Ordinal);
        for (var current = (Type?)type; current is not null; current = current.BaseType)
        {
            var declaredKeys = current.GetCustomAttributesData()
                .Where(attribute => attribute.AttributeType.FullName == RefusesSecretBindingAttributeFullName)
                .Select(attribute => attribute.ConstructorArguments.Count > 0 ? attribute.ConstructorArguments[0].Value as string : null)
                .OfType<string>();

            inputKeys.UnionWith(declaredKeys);
        }

        return inputKeys;
    }

    private static InvalidOperationException InvalidCredentialDeclaration(Type type, PropertyInfo property, string reason) =>
        new($"Invalid credential input declaration for '{type.FullName}.{property.Name}': {reason}");

    // A type with unbound generic parameters (an open generic, or a type nested in one) can never be instantiated,
    // and the runtime registry skips it too, so cataloging it would offer an activity that always fails to activate.
    private static bool IsActivityType(Type type) =>
        type is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }
        && type.GetInterfaces().Any(i => i.FullName == ActivityInterfaceFullName)
        && IsDiscoverable(type);

    private static bool IsDiscoverable(Type type)
    {
        for (Type? current = type; current is not null; current = current.BaseType)
        {
            var attribute = current.GetCustomAttributesData().FirstOrDefault(x => x.AttributeType.FullName == ActivityAttributeFullName);
            if (attribute is not null)
                return attribute.NamedArguments.FirstOrDefault(x => x.MemberName == nameof(LegacyAttributes.ActivityAttribute.IsDiscoverable)).TypedValue.Value is not false;
        }
        return true;
    }

    private static Type? FindTypedActivityResult(Type activityType)
    {
        var contracts = activityType.GetInterfaces()
            .Where(candidate => candidate.IsGenericType && candidate.GetGenericTypeDefinition().FullName == ActivityResultInterfaceFullName)
            .Select(candidate => candidate.GetGenericArguments()[0])
            .Distinct()
            .ToArray();

        return contracts.Length switch
        {
            0 => null,
            1 => contracts[0],
            _ => throw new InvalidOperationException($"Activity type '{activityType.FullName}' declares more than one atomic result type.")
        };
    }

    private static bool IsRecoverableReflectionException(Exception exception) =>
        exception is FileNotFoundException or FileLoadException or TypeLoadException or BadImageFormatException;

    // Walk the base-property chain: requiredness declared on a base class's input property must
    // be honoured even though a reflection-only MetadataLoadContext gives no inherit-aware attribute
    // read (issue #417 item 3). Support both Elsa's [Required] marker and the metadata emitted by
    // C# `required` properties so the documented activity-authoring syntax maps to the same contract.
    private static bool HasRequired(PropertyInfo property) =>
        ReflectionOnlyAttributes.HasAttributeUpPropertyChain(property, RequiredAttributeFullName) ||
        ReflectionOnlyAttributes.HasAttributeUpPropertyChain(property, RequiredMemberAttributeFullName);

    private static bool IsNullable(PropertyInfo property)
    {
        var propertyType = property.PropertyType;
        if (propertyType.IsValueType)
        {
            return propertyType.IsGenericType &&
                   StringComparer.Ordinal.Equals(
                       propertyType.GetGenericTypeDefinition().FullName,
                       typeof(Nullable<>).FullName);
        }

        // Unknown is intentionally treated as nullable for assemblies compiled without nullable metadata.
        // Only an explicit NotNull annotation may tighten the published contract.
        return new NullabilityInfoContext().Create(property).WriteState is not NullabilityState.NotNull;
    }

    private static ActivityInputMetadata ReadActivityInputMetadata(
        PropertyInfo property,
        Type? valueType,
        IReadOnlySet<string> inputNames,
        string activityTypeName)
    {
        var attribute = ReflectionOnlyAttributes.FindAttributeUpPropertyChain(property, ActivityInputAttributeFullName);
        var order = attribute is null ? 0 : ReadNamedSingleArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.Order)) ?? 0;
        var displayName = attribute is null ? null : ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.DisplayName));
        var description = attribute is null ? null : ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.Description));
        var category = attribute is null ? null : ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.Category));
        var defaultValue = attribute is null ? null : ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.DefaultValue));
        var defaultSyntax = attribute is null ? null : ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.DefaultSyntax));
        var uiHint = attribute is null ? null : ReadNamedStringArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.UIHint));
        var uiSpecifications = ReadOptionSpecifications(property, valueType, inputNames, activityTypeName);
        var tier = attribute is not null && HasNamedArgument(attribute, nameof(LegacyAttributes.ActivityInputAttribute.Tier))
            ? ReadNamedEnumArgument<LegacyAttributes.InputTier>(attribute, nameof(LegacyAttributes.ActivityInputAttribute.Tier))
            : null;

        return new ActivityInputMetadata(
            order,
            string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim(),
            string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            string.IsNullOrWhiteSpace(category) ? null : category.Trim(),
            string.IsNullOrWhiteSpace(defaultValue) ? null : ParseDefaultValue(defaultValue, valueType, defaultSyntax),
            defaultSyntax,
            string.IsNullOrWhiteSpace(uiHint) ? null : uiHint.Trim(),
            uiSpecifications,
            ToInputTierWire(tier));
    }

    private static string? ToInputTierWire(LegacyAttributes.InputTier? tier) => tier switch
    {
        LegacyAttributes.InputTier.Essential => ActivityInputTiers.Essential,
        LegacyAttributes.InputTier.Optional => ActivityInputTiers.Optional,
        LegacyAttributes.InputTier.Setting => ActivityInputTiers.Setting,
        _ => null
    };

    private static JsonElement? ReadOptionSpecifications(
        PropertyInfo property,
        Type? valueType,
        IReadOnlySet<string> inputNames,
        string activityTypeName)
    {
        foreach (var declaration in ReflectionOnlyAttributes.EnumeratePropertyChain(property))
        {
            var attributes = declaration.GetCustomAttributesData();
            var inputAttribute = attributes.FirstOrDefault(x => x.AttributeType.FullName == ActivityInputAttributeFullName);
            var typedOptions = attributes.Where(x => x.AttributeType.FullName == ActivityInputOptionAttributeFullName).ToArray();
            var declaresOptions = inputAttribute is not null && HasNamedArgument(inputAttribute, nameof(LegacyAttributes.ActivityInputAttribute.Options));
            var declaresProvider = inputAttribute is not null && HasNamedArgument(inputAttribute, nameof(LegacyAttributes.ActivityInputAttribute.OptionsProvider));
            var declaresDependencies = inputAttribute is not null && HasNamedArgument(inputAttribute, nameof(LegacyAttributes.ActivityInputAttribute.OptionsProviderDependencies));

            if (!declaresOptions && !declaresProvider && !declaresDependencies && typedOptions.Length == 0)
                continue;

            return BuildOptionSpecifications(
                property,
                valueType,
                inputNames,
                activityTypeName,
                inputAttribute,
                typedOptions,
                declaresOptions,
                declaresProvider,
                declaresDependencies);
        }

        return null;
    }

    private static JsonElement BuildOptionSpecifications(
        PropertyInfo property,
        Type? valueType,
        IReadOnlySet<string> inputNames,
        string activityTypeName,
        CustomAttributeData? inputAttribute,
        IReadOnlyCollection<CustomAttributeData> typedOptions,
        bool declaresOptions,
        bool declaresProvider,
        bool declaresDependencies)
    {
        var provider = declaresProvider ? ReadNamedStringArgument(inputAttribute!, nameof(LegacyAttributes.ActivityInputAttribute.OptionsProvider)) : null;
        var dependencies = declaresDependencies
            ? ReadNamedStringArrayArgument(inputAttribute!, nameof(LegacyAttributes.ActivityInputAttribute.OptionsProviderDependencies))
            : [];
        var sourceCount = (declaresOptions ? 1 : 0) + (typedOptions.Count > 0 ? 1 : 0) + (declaresProvider ? 1 : 0);

        if (sourceCount > 1)
            throw InvalidInputMetadata(activityTypeName, property.Name, "Option metadata has conflicting static, typed, or provider sources.");
        if (declaresDependencies && !declaresProvider)
            throw InvalidInputMetadata(activityTypeName, property.Name, "Option provider dependencies require an options provider.");
        if (declaresProvider && string.IsNullOrWhiteSpace(provider))
            throw InvalidInputMetadata(activityTypeName, property.Name, "The options provider key cannot be blank.");

        if (declaresProvider)
        {
            var seenDependencies = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dependency in dependencies)
            {
                if (string.IsNullOrWhiteSpace(dependency))
                    throw InvalidInputMetadata(activityTypeName, property.Name, "An options provider dependency cannot be blank.");
                if (!seenDependencies.Add(dependency))
                    throw InvalidInputMetadata(activityTypeName, property.Name, $"Option provider dependency '{dependency}' is duplicated.");
                if (!inputNames.Contains(dependency))
                    throw InvalidInputMetadata(activityTypeName, property.Name, $"Option provider dependency '{dependency}' does not identify a sibling input.");
            }

            return JsonSerializer.SerializeToElement(new
            {
                optionsProvider = new { key = provider!.Trim(), dependsOn = dependencies }
            }, SerializerOptions);
        }

        var optionValueType = GetOptionValueType(valueType);
        var options = declaresOptions
            ? ReadNamedStringArrayArgument(inputAttribute!, nameof(LegacyAttributes.ActivityInputAttribute.Options))
                .Select(value => ToStringOption(value, optionValueType, activityTypeName, property.Name))
                .ToArray()
            : typedOptions
                .Select(option => ToTypedOption(option, optionValueType, activityTypeName, property.Name))
                .ToArray();

        var duplicate = options
            .GroupBy(option => GetOptionIdentity(option.Value), StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
            throw InvalidInputMetadata(activityTypeName, property.Name, $"Option value '{duplicate.Key}' is duplicated.");

        return JsonSerializer.SerializeToElement(new { options }, SerializerOptions);
    }

    private static ActivityInputOptionSpecification ToStringOption(string? value, Type? targetType, string activityTypeName, string inputName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw InvalidInputMetadata(activityTypeName, inputName, "A string option value cannot be blank.");
        if (targetType?.FullName != typeof(string).FullName)
            throw InvalidInputMetadata(activityTypeName, inputName, $"String option value '{value}' is not compatible with input type '{targetType?.FullName ?? "<unknown>"}'.");

        return new ActivityInputOptionSpecification(value, Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(value));
    }

    private static ActivityInputOptionSpecification ToTypedOption(CustomAttributeData attribute, Type? targetType, string activityTypeName, string inputName)
    {
        if (attribute.ConstructorArguments.Count < 2)
            throw InvalidInputMetadata(activityTypeName, inputName, "A typed option requires a label and value.");

        var label = attribute.ConstructorArguments[0].Value as string;
        if (string.IsNullOrWhiteSpace(label))
            throw InvalidInputMetadata(activityTypeName, inputName, "A typed option label cannot be blank.");

        var valueArgument = UnwrapAttributeArgument(attribute.ConstructorArguments[1]);
        if (valueArgument.Value is null)
            throw InvalidInputMetadata(activityTypeName, inputName, "A typed option value cannot be null.");

        return new ActivityInputOptionSpecification(label, ConvertOptionValue(valueArgument, targetType, activityTypeName, inputName));
    }

    private static CustomAttributeTypedArgument UnwrapAttributeArgument(CustomAttributeTypedArgument argument) =>
        argument.Value is CustomAttributeTypedArgument nested ? nested : argument;

    private static JsonElement ConvertOptionValue(CustomAttributeTypedArgument argument, Type? targetType, string activityTypeName, string inputName)
    {
        targetType = UnwrapNullable(targetType);
        var sourceType = argument.ArgumentType;
        var value = argument.Value!;

        if (targetType is not null && targetType.IsEnum)
        {
            if (!sourceType.IsEnum || sourceType.FullName != targetType.FullName)
                throw IncompatibleOption(activityTypeName, inputName, sourceType, targetType);

            var enumName = sourceType.GetFields(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(field => EqualsNumeric(field.GetRawConstantValue(), value))?.Name;
            if (enumName is null)
                throw InvalidInputMetadata(activityTypeName, inputName, $"Enum option value '{value}' is not defined by '{targetType.FullName}'.");

            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(enumName);
        }

        if (targetType?.FullName == typeof(string).FullName && value is string stringValue)
        {
            if (string.IsNullOrWhiteSpace(stringValue))
                throw InvalidInputMetadata(activityTypeName, inputName, "A typed string option value cannot be blank.");
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(stringValue);
        }

        if (targetType?.FullName == typeof(bool).FullName && value is bool boolValue)
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(boolValue);

        if (targetType is not null && IsNumericType(targetType) && IsNumericType(sourceType))
        {
            try
            {
                var converted = Convert.ChangeType(value, targetType.FullName switch
                {
                    "System.Byte" => typeof(byte),
                    "System.SByte" => typeof(sbyte),
                    "System.Int16" => typeof(short),
                    "System.UInt16" => typeof(ushort),
                    "System.Int32" => typeof(int),
                    "System.UInt32" => typeof(uint),
                    "System.Int64" => typeof(long),
                    "System.UInt64" => typeof(ulong),
                    "System.Single" => typeof(float),
                    "System.Double" => typeof(double),
                    _ => typeof(decimal)
                }, CultureInfo.InvariantCulture);
                ValidateNumericFidelity(converted, targetType, activityTypeName, inputName);
                return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(converted);
            }
            catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
            {
                throw IncompatibleOption(activityTypeName, inputName, sourceType, targetType);
            }
        }

        throw IncompatibleOption(activityTypeName, inputName, sourceType, targetType);
    }

    private static void ValidateNumericFidelity(object value, Type targetType, string activityTypeName, string inputName)
    {
        if (value is double doubleValue)
        {
            if (!double.IsFinite(doubleValue))
                throw InvalidInputMetadata(activityTypeName, inputName, $"Numeric option value '{doubleValue}' must be finite.");
            if (Math.Truncate(doubleValue) == doubleValue && Math.Abs(doubleValue) > MaxJavaScriptSafeInteger)
                throw InvalidInputMetadata(activityTypeName, inputName, $"Integral option value '{doubleValue:R}' exceeds the JavaScript safe integer range ±{MaxJavaScriptSafeInteger}.");
        }
        else if (value is float singleValue)
        {
            if (!float.IsFinite(singleValue))
                throw InvalidInputMetadata(activityTypeName, inputName, $"Numeric option value '{singleValue}' must be finite.");
            if (MathF.Truncate(singleValue) == singleValue && MathF.Abs(singleValue) > MaxJavaScriptSafeInteger)
                throw InvalidInputMetadata(activityTypeName, inputName, $"Integral option value '{singleValue:R}' exceeds the JavaScript safe integer range ±{MaxJavaScriptSafeInteger}.");
        }
        else
        {
            var decimalValue = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            if (decimal.Truncate(decimalValue) == decimalValue && (decimalValue < -MaxJavaScriptSafeInteger || decimalValue > MaxJavaScriptSafeInteger))
                throw InvalidInputMetadata(activityTypeName, inputName, $"Integral option value '{decimalValue}' exceeds the JavaScript safe integer range ±{MaxJavaScriptSafeInteger}.");
        }

        if (targetType.FullName != typeof(decimal).FullName)
            return;

        var authoredDecimal = (decimal)value;
        try
        {
            var asDouble = (double)authoredDecimal;
            if (!double.IsFinite(asDouble) || (decimal)asDouble != authoredDecimal)
                throw InvalidInputMetadata(activityTypeName, inputName, $"Decimal option value '{authoredDecimal}' cannot round-trip exactly through a double.");
        }
        catch (OverflowException)
        {
            throw InvalidInputMetadata(activityTypeName, inputName, $"Decimal option value '{authoredDecimal}' cannot round-trip exactly through a double.");
        }
    }

    private static string GetOptionIdentity(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => $"string:{value.GetString()}",
        JsonValueKind.True => "boolean:true",
        JsonValueKind.False => "boolean:false",
        JsonValueKind.Number when value.TryGetDecimal(out var decimalValue) => $"number:{decimalValue.ToString("G29", CultureInfo.InvariantCulture)}",
        JsonValueKind.Number when value.TryGetDouble(out var doubleValue) => $"number:{doubleValue.ToString("R", CultureInfo.InvariantCulture)}",
        _ => $"{value.ValueKind}:{value.GetRawText()}"
    };

    private static Type? GetOptionValueType(Type? valueType)
    {
        if (valueType is null)
            return null;
        if (valueType.IsArray)
            return UnwrapNullable(valueType.GetElementType());
        if (valueType.IsGenericType && valueType.GetGenericArguments() is [var element])
        {
            var definition = valueType.GetGenericTypeDefinition().FullName;
            if (definition is "System.Collections.Generic.IEnumerable`1"
                or "System.Collections.Generic.ICollection`1"
                or "System.Collections.Generic.IReadOnlyCollection`1"
                or "System.Collections.Generic.IList`1"
                or "System.Collections.Generic.IReadOnlyList`1"
                or "System.Collections.Generic.List`1"
                or "System.Collections.Generic.HashSet`1")
                return UnwrapNullable(element);
        }

        return UnwrapNullable(valueType);
    }

    private static Type? UnwrapNullable(Type? type) =>
        type is { IsGenericType: true } && type.GetGenericTypeDefinition().FullName == "System.Nullable`1"
            ? type.GetGenericArguments()[0]
            : type;

    private static bool IsNumericType(Type type) => type.FullName is
        "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16" or "System.Int32" or "System.UInt32"
        or "System.Int64" or "System.UInt64" or "System.Single" or "System.Double" or "System.Decimal";

    private static bool EqualsNumeric(object? left, object? right)
    {
        if (left is null || right is null)
            return false;

        try
        {
            return Convert.ToDecimal(left, CultureInfo.InvariantCulture) == Convert.ToDecimal(right, CultureInfo.InvariantCulture);
        }
        catch (Exception exception) when (exception is InvalidCastException or FormatException or OverflowException)
        {
            return Equals(left, right);
        }
    }

    private static InvalidOperationException IncompatibleOption(string activityTypeName, string inputName, Type sourceType, Type? targetType) =>
        InvalidInputMetadata(activityTypeName, inputName, $"Option type '{sourceType.FullName}' is not compatible with input type '{targetType?.FullName ?? "<unknown>"}'.");

    private static InvalidOperationException InvalidInputMetadata(string activityTypeName, string inputName, string message) =>
        new($"Invalid activity input option metadata for '{activityTypeName}.{inputName}': {message}");

    private static bool HasNamedArgument(CustomAttributeData attribute, string name) =>
        attribute.NamedArguments.Any(argument => argument.MemberName == name);

    private static string?[] ReadNamedStringArrayArgument(CustomAttributeData attribute, string name)
    {
        var value = attribute.NamedArguments.FirstOrDefault(argument => argument.MemberName == name).TypedValue.Value;
        return value is IReadOnlyCollection<CustomAttributeTypedArgument> arguments
            ? arguments.Select(argument => argument.Value as string).ToArray()
            : [];
    }

    private static float? ReadNamedSingleArgument(CustomAttributeData attribute, string name)
    {
        var value = attribute.NamedArguments.FirstOrDefault(argument => argument.MemberName == name).TypedValue.Value;
        return value switch
        {
            float single => single,
            double number => (float)number,
            _ => null
        };
    }

    private static JsonElement ParseDefaultValue(string value, Type? valueType, string? defaultSyntax = null)
    {
        valueType = UnwrapNullable(valueType);
        var typeName = valueType?.FullName;

        if (typeName == typeof(bool).FullName && bool.TryParse(value, out var boolValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(boolValue);
        if (typeName == typeof(byte).FullName && byte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var byteValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(byteValue);
        if (typeName == typeof(sbyte).FullName && sbyte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sbyteValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(sbyteValue);
        if (typeName == typeof(short).FullName && short.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var shortValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(shortValue);
        if (typeName == typeof(ushort).FullName && ushort.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ushortValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(ushortValue);
        if (typeName == typeof(int).FullName && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(intValue);
        if (typeName == typeof(uint).FullName && uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var uintValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(uintValue);
        if (typeName == typeof(long).FullName && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(longValue);
        if (typeName == typeof(ulong).FullName && ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ulongValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(ulongValue);
        if (typeName == typeof(float).FullName && float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(floatValue);
        if (typeName == typeof(double).FullName && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(doubleValue);
        if (typeName == typeof(decimal).FullName && decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var decimalValue))
            return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(decimalValue);
        if (IsJsonType(valueType) && TryParseJson(value, out var jsonValue))
            return jsonValue;
        // A collection input declares its default as a JSON array (`DefaultValue = "[\"GET\"]"`): read it as that array,
        // as the runtime contract does, not as a string holding the text (spec 1256 FR-004). An Object-syntax default is
        // JSON text by that syntax's convention, which the designer parses itself, so it stays text.
        if (!string.Equals(defaultSyntax, "Object", StringComparison.Ordinal) &&
            IsCollectionType(valueType) && TryParseJson(value, out var arrayValue) && arrayValue.ValueKind == JsonValueKind.Array)
            return arrayValue;

        return Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(value);
    }

    // A JSON-typed input declares its default as JSON text (`DefaultValue = "{}"`). Read it as that JSON value,
    // not as a JSON string holding the text: an unbound input compiles its default as a literal, so a string
    // here would reach the activity as a string instead of an object (issue #3195).
    private static bool IsJsonType(Type? valueType)
    {
        if (valueType is { IsGenericType: true } &&
            StringComparer.Ordinal.Equals(valueType.GetGenericTypeDefinition().FullName, typeof(Nullable<>).FullName))
            valueType = valueType.GetGenericArguments()[0];

        return valueType?.FullName is "System.Text.Json.JsonElement"
            or "System.Text.Json.Nodes.JsonNode"
            or "System.Text.Json.Nodes.JsonObject"
            or "System.Text.Json.Nodes.JsonArray";
    }

    // Reflection-only types: compare by name, as typeof(IEnumerable).IsAssignableFrom does not cross load contexts.
    private static bool IsCollectionType(Type? valueType) =>
        valueType is not null && valueType.FullName != typeof(string).FullName &&
        (valueType.IsArray || valueType.FullName == "System.Collections.IEnumerable" ||
         valueType.GetInterfaces().Any(contract => contract.FullName == "System.Collections.IEnumerable"));

    private static bool TryParseJson(string value, out JsonElement element)
    {
        try
        {
            using var document = JsonDocument.Parse(value);
            element = document.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            element = default;
            return false;
        }
    }

    private sealed record ActivityInputMetadata(
        float Order,
        string? DisplayName,
        string? Description,
        string? Category,
        JsonElement? DefaultValue,
        string? DefaultSyntax,
        string? UiHint,
        JsonElement? UiSpecifications,
        string? Tier);

    private sealed record ActivityInputOptionSpecification(string Label, JsonElement Value);

    // Reflection-only path: types come from a MetadataLoadContext, so the runtime well-known type
    // registry can't resolve them. The element alias is produced by the shared TypeAliasConvention —
    // a reserved bare alias for BCL primitives (string→"String", int→"Int32"), else the dotted FullName.
    // The framework's runtime registration pass registers activity I/O CLR types under the SAME
    // convention, so these aliases resolve back to the real CLR type at compile time.
    private static TypeReference ToTypeReference(Type? valueType) =>
        valueType is null
            ? new TypeReference(TypeAliasConvention.AnyAlias)
            : TypeReferenceFactory.FromClrType(valueType, TypeAliasConvention.CanonicalAlias);

    private Dictionary<string, string>.ValueCollection BuildResolverPaths(IEnumerable<string> folderDlls) =>
        ClrMetadataResolver.BuildResolverPaths(folderDlls, logger);
}
