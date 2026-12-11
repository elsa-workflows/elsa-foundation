using System.Reflection;
using System.Text.Json;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Api.Services;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Primitives.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elsa.Docs.Reference;

/// <summary>One activity as the reference documents it.</summary>
internal sealed record ActivityEntry(
    string DisplayName,
    string TypeKey,
    string Category,
    string Version,
    string Package,
    string? Description,
    string StartsWorkflow,
    bool RefusedByDefaultHost,
    IReadOnlyList<InputEntry> Inputs,
    IReadOnlyList<OutputEntry> Outputs,
    string? ResultType,
    IReadOnlyList<string> Outcomes,
    IReadOnlyList<string> OutcomeNotes,
    IReadOnlyList<SlotEntry> Slots);

internal sealed record InputEntry(
    string DisplayName,
    string Key,
    string Type,
    bool Required,
    string? Default,
    string? Description,
    IReadOnlyList<string> Options,
    bool IsCredential,
    bool IsSensitive,
    bool RefusedByDefaultHost);

internal sealed record OutputEntry(string DisplayName, string Key, string Type, string? Description);

internal sealed record SlotEntry(string DisplayName, string Cardinality, bool PerEntry);

/// <summary>
/// Reads every activity a workflow engineer can place: the CLR activities, through the same reflection-only scanner
/// that fills Studio's activity catalog, and the built-in engine steps (Set Variable and the others), through the
/// provider that offers them to Studio. The kernel host's own tables say what the default host refuses.
/// </summary>
internal static class ActivityReader
{
    private const string PackageVersionText = "The version of its package";
    private const string BuiltInPackageText = "Built in";

    /// <summary>
    /// CLR activity classes the scanner finds that a workflow engineer does not place, with why. Studio on the default host
    /// lists only registered activities, so these do not appear there.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> NotPlaceable = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Elsa.Activities.Graph.Runtime.Activities.GraphActivity"] =
            "The engine's runner for reusable activities. You place the reusable activity, which has no fixed page: its inputs, outputs and outcomes are the ones its author declares.",
    };

    public static IReadOnlyList<ActivityEntry> ReadAll()
    {
        var kernel = KernelRules.Load();
        var types = ClrActivityTypes.Load();
        var entries = new List<ActivityEntry>();

        var scanner = new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(),
            NullLogger<ClrAssemblyScanner>.Instance);
        var models = scanner.Scan(AppContext.BaseDirectory);
        foreach (var model in models)
        {
            if (!types.TryGetValue(model.ActivityTypeKey, out var type))
                throw new GeneratorException($"The scanner found activity '{model.ActivityTypeKey}', but no loaded type declares that key.");
            if (!type.Assembly.GetName().Name!.StartsWith("Elsa.", StringComparison.Ordinal) || NotPlaceable.ContainsKey(model.ActivityTypeKey))
                continue;
            entries.Add(FromClr(model, type, kernel));
        }

        foreach (var descriptor in new IntrinsicAuthoringDescriptorProvider().GetDescriptors())
            entries.Add(FromBuiltIn(descriptor, kernel));

        var duplicates = entries.GroupBy(entry => entry.TypeKey, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
        if (duplicates.Length > 0)
            throw new GeneratorException($"More than one activity declares the type key(s) {string.Join(", ", duplicates)}.");

        return entries
            .OrderBy(entry => entry.Category, StringComparer.Ordinal)
            .ThenBy(entry => entry.DisplayName, StringComparer.Ordinal)
            .ToArray();
    }

    private static ActivityEntry FromClr(ActivityVersionReconciliationModel model, Type type, KernelRules kernel)
    {
        var facets = model.DesignFacets.ToArray();
        var palette = Facet(facets, "elsa.activity-palette");
        var displayName = ReadString(palette, "displayName") ?? model.DisplayName ?? model.ActivityTypeKey;
        var description = ReadString(palette, "description") ?? model.Description;
        // Studio orders inputs by their declared order; equal orders keep the order the class declares them in.
        var inputs = model.Inputs.OrderBy(input => input.Order).ToArray();
        var status = kernel.Assess(model.ActivityTypeKey, type, inputs.Select(input => input.ReferenceKey));

        var inputEntries = inputs.Select(input => new InputEntry(
            input.DisplayName,
            input.ReferenceKey,
            TypeText(input.Type) + (input.ConnectionType is { } connection ? $" ({connection} connection)" : ""),
            input.IsRequired,
            DefaultText(input.DefaultValue, input.DefaultSyntax),
            input.Description,
            Options(input.UISpecifications),
            input.IsCredential == true,
            input.IsSensitive == true,
            status.RefusedInputs.Contains(input.ReferenceKey))).ToArray();

        var outcomes = Facet(facets, "elsa.outcomes");
        var (ports, notes) = Outcomes(outcomes, inputEntries);

        return new ActivityEntry(
            displayName,
            model.ActivityTypeKey,
            model.Category ?? "Other",
            model.Version == PackageVersion(type.Assembly) ? PackageVersionText : model.Version,
            type.Assembly.GetName().Name!,
            description,
            StartsWorkflow(type, inputEntries),
            status.Refused,
            inputEntries,
            model.Outputs.Select(output => new OutputEntry(output.DisplayName, output.ReferenceKey, TypeText(output.Type), output.Description)).ToArray(),
            ResultType(type),
            ports,
            notes,
            Slots(facets));
    }

    private static ActivityEntry FromBuiltIn(ActivityAuthoringDescriptorView descriptor, KernelRules kernel)
    {
        var inputs = descriptor.Inputs.OrderBy(input => input.Order).Select(input => new InputEntry(
            input.DisplayName ?? input.ReferenceKey,
            input.ReferenceKey,
            TypeText(new TypeReference(input.Type, input.CollectionKind)),
            input.IsRequired,
            DefaultText(input.DefaultValue, input.DefaultSyntax),
            input.Description,
            Options(input.UiSpecifications),
            input.IsCredential,
            input.IsSensitive,
            RefusedByDefaultHost: false)).ToArray();

        return new ActivityEntry(
            descriptor.DisplayName,
            descriptor.ActivityTypeKey,
            descriptor.Category ?? "Other",
            descriptor.Version,
            BuiltInPackageText,
            descriptor.Description,
            "No",
            !kernel.RunsBuiltIn(descriptor.ActivityTypeKey),
            inputs,
            descriptor.Outputs.Select(output => new OutputEntry(output.DisplayName ?? output.Name, output.ReferenceKey ?? output.Name,
                TypeText(new TypeReference(output.Type, output.CollectionKind)), output.Description)).ToArray(),
            ResultType: null,
            descriptor.Ports.Select(port => port.DisplayName ?? port.Name).ToArray(),
            descriptor.Ports.Count == 0 ? ["None: the workflow ends here."] : [],
            []);
    }

    // Studio applies "Done" to an activity that declares no outcomes.
    private static (IReadOnlyList<string> Ports, IReadOnlyList<string> Notes) Outcomes(JsonElement? facet, IReadOnlyList<InputEntry> inputs)
    {
        if (facet is not { ValueKind: JsonValueKind.Object } payload)
            return (["Done"], []);

        var ports = new List<string>();
        if (payload.TryGetProperty("ports", out var declared) && declared.ValueKind == JsonValueKind.Array)
        {
            foreach (var port in declared.EnumerateArray())
            {
                if (ReadString(port, "name") is { Length: > 0 } name)
                    ports.Add(ReadString(port, "displayName") ?? name);
            }
        }

        var notes = new List<string>();
        if (payload.TryGetProperty("dynamicOutcomes", out var dynamic) && dynamic.ValueKind == JsonValueKind.Object)
        {
            var source = InputName(inputs, ReadString(dynamic, "source"));
            var unmatched = ReadString(dynamic, "unmatched");
            var note = $"One outcome per value of {source}, named after the value.";
            if (unmatched is not null)
                note += $" **{unmatched}** for any other value.";
            if (dynamic.TryGetProperty("selectsOnEveryCompletion", out var every) && every.ValueKind == JsonValueKind.True && ports.Contains("Done"))
                note += $" When {source} has values, **Done** is not used.";
            notes.Add(note);
        }

        if (ReadString(payload, "scriptInput") is { } script)
            notes.Add($"The script in {InputName(inputs, script)} can choose an outcome by name.");

        return (ports, notes);
    }

    private static string InputName(IReadOnlyList<InputEntry> inputs, string? key) =>
        inputs.FirstOrDefault(input => string.Equals(input.Key, key, StringComparison.Ordinal)) is { } input
            ? $"**{input.DisplayName}**"
            : $"`{key}`";

    private static IReadOnlyList<SlotEntry> Slots(IEnumerable<ActivityDesignFacet> facets)
    {
        foreach (var facet in facets)
        {
            if (facet.Payload.ValueKind != JsonValueKind.Object || !TryGet(facet.Payload, "slots", out var slots) || slots.ValueKind != JsonValueKind.Array)
                continue;

            return slots.EnumerateArray()
                .Select(slot => new SlotEntry(ReadString(slot, "displayName") ?? ReadString(slot, "name") ?? "", ReadString(slot, "cardinality") ?? "",
                    PerEntry: ReadString(slot, "collectionProperty") is { Length: > 0 }))
                .ToArray();
        }

        return [];
    }

    private static string StartsWorkflow(Type type, IReadOnlyList<InputEntry> inputs)
    {
        if (!type.GetCustomAttributesData().Any(attribute => attribute.AttributeType.FullName == "Elsa.Activities.Runtime.Core.Attributes.TriggerActivityAttribute"))
            return "No";

        return inputs.FirstOrDefault(input => input.Key == Kernel.Native.NativeStartTriggers.Input) is { } option
            ? $"Yes, when **{option.DisplayName}** is on"
            : "Yes";
    }

    // The type publication pins for the whole result ($result): TResult of Activity<TResult>.
    private static string? ResultType(Type type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (!current.IsGenericType || current.GetGenericTypeDefinition().FullName != "Elsa.Activities.Runtime.Core.Models.Activity`1")
                continue;
            var result = current.GetGenericArguments()[0];
            // ActivityUnit is the result of an activity that returns no value.
            if (result.FullName == "Elsa.Activities.Runtime.Core.Models.ActivityUnit")
                return null;
            var reference = TypeReferenceFactory.FromClrType(result, TypeAliasConvention.CanonicalAlias);
            return TypeText(new TypeReference(reference.Alias, reference.CollectionKind));
        }

        return null;
    }

    private static string PackageVersion(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null)
            return informational;
        var version = assembly.GetName().Version!;
        return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }

    internal static string TypeText(TypeReference type)
    {
        var element = type.Element is { } nested ? TypeText(nested) : type.Alias;
        return type.CollectionKind switch
        {
            CollectionKind.Single => element,
            CollectionKind.Array => $"Array of {element}",
            CollectionKind.List => $"List of {element}",
            CollectionKind.HashSet => $"Set of {element}",
            CollectionKind.Dictionary => $"Dictionary of {element}",
            _ => element,
        };
    }

    private static string? DefaultText(JsonElement? value, string? syntax)
    {
        if (value is not { } element || element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;

        var text = element.ValueKind == JsonValueKind.String ? element.GetString()! : element.GetRawText();
        return syntax is null or "Literal" ? text : $"{text} ({syntax})";
    }

    // Each option as the value a workflow's JSON holds, with the label Studio shows when that differs.
    private static IReadOnlyList<string> Options(JsonElement? specifications)
    {
        if (specifications is not { ValueKind: JsonValueKind.Object } ui)
            return [];
        if (TryGet(ui, "optionsProvider", out _))
            return ["(supplied by the host when you edit the input)"];
        if (!TryGet(ui, "options", out var options) || options.ValueKind != JsonValueKind.Array)
            return [];

        return options.EnumerateArray().Select(Option).OfType<string>().ToArray();

        static string? Option(JsonElement option)
        {
            if (option.ValueKind == JsonValueKind.String)
                return $"`{option.GetString()}`";
            var label = ReadString(option, "label");
            if (!TryGet(option, "value", out var value))
                return label is null ? null : $"`{label}`";
            var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
            return label is null || label == text ? $"`{text}`" : $"`{text}` ({label})";
        }
    }

    private static JsonElement? Facet(IEnumerable<ActivityDesignFacet> facets, string kind) =>
        facets.FirstOrDefault(facet => facet.Kind == kind)?.Payload;

    private static string? ReadString(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && TryGet(value, name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    // The facets are written by more than one serializer; read members whatever their case.
    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

/// <summary>The loaded CLR activity types, by the type key the scanner gives them.</summary>
internal static class ClrActivityTypes
{
    private const string ActivityAttribute = "Elsa.Activities.Runtime.Core.Attributes.ActivityAttribute";

    public static IReadOnlyDictionary<string, Type> Load()
    {
        var byKey = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "Elsa.*.dll"))
        {
            Assembly assembly;
            try { assembly = Assembly.LoadFrom(file); }
            catch (BadImageFormatException) { continue; }

            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException error) { types = error.Types.OfType<Type>().ToArray(); }

            foreach (var type in types)
            {
                if (type is not { IsClass: true, IsAbstract: false } || type.ContainsGenericParameters)
                    continue;
                var declaration = type.GetCustomAttributesData().FirstOrDefault(attribute => attribute.AttributeType.FullName == ActivityAttribute);
                var isActivity = declaration is not null ||
                    type.GetInterfaces().Any(contract => contract.FullName == "Elsa.Activities.Runtime.Core.Contracts.IActivity");
                if (!isActivity)
                    continue;
                var key = declaration?.ConstructorArguments is [{ Value: string declared }] ? declared : type.FullName!;
                byKey.TryAdd(key, type);
            }
        }

        return byKey;
    }
}
