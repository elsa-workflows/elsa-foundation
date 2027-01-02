using System.Reflection;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Design.Api.Contracts;
using Elsa.Activities.Design.Api.Models;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Primitives.Models;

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
    string Runs,
    BackgroundPlacement? Background,
    IReadOnlyList<InputEntry> Inputs,
    IReadOnlyList<OutputEntry> Outputs,
    string? ResultType,
    IReadOnlyList<string> Outcomes,
    IReadOnlyList<string> OutcomeNotes,
    IReadOnlyList<SlotEntry> Slots,
    IReadOnlyList<string> Findings);

internal sealed record InputEntry(
    string DisplayName,
    string Key,
    string Type,
    bool Required,
    string? Default,
    string? Description,
    IReadOnlyList<string> Options,
    bool IsCredential,
    bool IsSensitive);

internal sealed record OutputEntry(string DisplayName, string Key, string Type, string? Description);

internal sealed record SlotEntry(string DisplayName, string Cardinality, bool PerEntry);

/// <summary>
/// Reads every activity a workflow engineer can place: the installed activities, through the source that fills Studio's
/// catalog, and the engine's own steps, which are no activity classes.
/// </summary>
internal static class ActivityReader
{
    private const string PackageVersionText = "The version of its package";
    private const string BuiltInPackageText = "Built in";

    public static IReadOnlyList<ActivityEntry> ReadAll()
    {
        var registrations = EngineRules.Load();
        RequireUniqueKeys(registrations.Select(registration => registration.Descriptor.Type));
        var byKey = registrations.ToDictionary(registration => registration.Descriptor.Type, StringComparer.Ordinal);
        var source = new ClrActivityReconciliationSource(Microsoft.Extensions.Options.Options.Create(new ClrReconciliationOptions()), new ActivityRegistry(registrations));
        var entries = source.Read(CancellationToken.None).GetAwaiter().GetResult()
            .Select(model => FromClr(model, byKey[model.ActivityTypeKey]))
            .Concat(BuiltIns().Select(FromBuiltIn))
            .ToArray();

        RequireUniqueKeys(entries.Select(entry => entry.TypeKey));

        return entries
            .OrderBy(entry => entry.Category, StringComparer.Ordinal)
            .ThenBy(entry => entry.DisplayName, StringComparer.Ordinal)
            .ToArray();
    }

    private static void RequireUniqueKeys(IEnumerable<string> keys)
    {
        var duplicates = keys.GroupBy(key => key, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
        if (duplicates.Length > 0)
            throw new GeneratorException($"More than one activity declares the type key(s) {string.Join(", ", duplicates)}.");
    }

    // The provider of the engine's own steps is internal to the design API.
    private static IEnumerable<ActivityAuthoringDescriptorView> BuiltIns()
    {
        var providers = typeof(IBuiltInAuthoringDescriptorProvider).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IBuiltInAuthoringDescriptorProvider).IsAssignableFrom(type) &&
                           type.GetConstructor(Type.EmptyTypes) is not null)
            .ToArray();
        if (providers.Length == 0)
            throw new GeneratorException($"{typeof(IBuiltInAuthoringDescriptorProvider).Assembly.GetName().Name} has no provider of the engine's own steps, such as Set Variable.");
        return providers.SelectMany(type => ((IBuiltInAuthoringDescriptorProvider)Activator.CreateInstance(type)!).GetDescriptors());
    }

    private static ActivityEntry FromClr(ActivityVersionReconciliationModel model, ActivityRegistration registration)
    {
        var type = registration.ImplementationType!;
        var descriptor = registration.Descriptor;
        var facets = model.DesignFacets.ToArray();
        var defaults = EngineRules.Defaults(registration);
        var findings = new List<string>();
        if (registration.Unavailable is { } refusal)
            findings.Add($"Studio offers it, but publication refuses it: {refusal}");

        // Studio orders inputs by their declared order; equal orders keep the order the class declares them in.
        var inputs = model.Inputs.OrderBy(input => input.Order).Select(input =>
        {
            // The declared default comes first: an activity can apply it in its own code, where its class shows no value.
            var engineDefault = defaults[input.ReferenceKey];
            var studioDefault = DefaultText(input.DefaultValue, input.DefaultSyntax);
            var shown = studioDefault is "[]" or "{}" ? null : studioDefault ?? engineDefault;
            if (shown is null && descriptor.Background is { DefaultTimeoutMilliseconds: > 0 } background && background.TimeoutInput == input.ReferenceKey)
                shown = EngineRules.Duration(background.DefaultTimeoutMilliseconds);
            // Publication refuses a required input without a value, so what its class starts with is never used.
            if (input.IsRequired && studioDefault is null)
                shown = null;
            if (Differs(studioDefault, engineDefault))
                findings.Add($"Input **{input.DisplayName}** (`{input.ReferenceKey}`): Studio fills in `{studioDefault}`; its class starts with `{engineDefault}`.");
            return new InputEntry(
                input.DisplayName,
                input.ReferenceKey,
                TypeText(input.Type) + (input.ConnectionType is { } connection ? $" ({connection} connection)" : ""),
                input.IsRequired,
                shown is null ? null : $"`{shown}`",
                input.Description,
                Options(input.UISpecifications),
                input.IsCredential == true,
                input.IsSensitive == true);
        }).ToArray();

        var outcomesFacet = Facet(facets, "elsa.outcomes");
        var (ports, notes) = Outcomes(outcomesFacet, inputs, slot => SlotDisplayName(facets, slot));
        var outcomes = ports.ToList();
        if (descriptor.Background?.TimeoutOutcome is { } timeout && !outcomes.Contains(timeout, StringComparer.Ordinal))
        {
            outcomes.Add(timeout);
            findings.Add($"Outcome **{timeout}**: the engine can end on it, but Studio does not list it.");
        }

        return new ActivityEntry(
            model.DisplayName ?? model.ActivityTypeKey,
            model.ActivityTypeKey,
            model.Category ?? "Other",
            model.Version == PackageVersion(type.Assembly) ? PackageVersionText : model.Version,
            type.Assembly.GetName().Name!,
            descriptor.Presentation.Palette?.Description ?? model.Description,
            StartsWorkflow(descriptor, inputs),
            registration.Unavailable is not null,
            registration.Unavailable is null ? EngineRules.Runs(descriptor) : "Not run by the default host",
            descriptor.Background,
            inputs,
            model.Outputs.Select(output => new OutputEntry(output.DisplayName, output.ReferenceKey, TypeText(output.Type), output.Description)).ToArray(),
            ResultType(descriptor),
            outcomes,
            notes,
            Slots(facets),
            findings);
    }

    private static bool Differs(string? studio, string? engine) =>
        studio is not null && engine is not null && !string.Equals(studio, engine, StringComparison.OrdinalIgnoreCase);

    private static ActivityEntry FromBuiltIn(ActivityAuthoringDescriptorView descriptor)
    {
        var inputs = descriptor.Inputs.OrderBy(input => input.Order).Select(input => new InputEntry(
            input.DisplayName ?? input.ReferenceKey,
            input.ReferenceKey,
            TypeText(new TypeReference(input.Type, input.CollectionKind)),
            input.IsRequired,
            DefaultText(input.DefaultValue, input.DefaultSyntax) is { } builtInDefault ? $"`{builtInDefault}`" : null,
            input.Description,
            Options(input.UiSpecifications),
            input.IsCredential,
            input.IsSensitive)).ToArray();

        return new ActivityEntry(
            descriptor.DisplayName,
            descriptor.ActivityTypeKey,
            descriptor.Category ?? "Other",
            descriptor.Version,
            BuiltInPackageText,
            descriptor.Description,
            "No",
            RefusedByDefaultHost: false,
            "The host applies it within the workflow's turn",
            null,
            inputs,
            descriptor.Outputs.Select(output => new OutputEntry(output.DisplayName ?? output.Name, output.ReferenceKey ?? output.Name,
                TypeText(new TypeReference(output.Type, output.CollectionKind)), output.Description)).ToArray(),
            ResultType: null,
            descriptor.Ports.Select(port => port.DisplayName ?? port.Name).ToArray(),
            descriptor.Ports.Count == 0 ? ["None: the workflow ends here."] : [],
            [],
            []);
    }

    // Studio applies "Done" to an activity that declares no outcomes.
    private static (IReadOnlyList<string> Ports, IReadOnlyList<string> Notes) Outcomes(JsonElement? facet, IReadOnlyList<InputEntry> inputs, Func<string, string> slotName)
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
        if (payload.TryGetProperty("dynamicOutcomes", out var dynamic) && dynamic.ValueKind == JsonValueKind.Object &&
            ReadString(dynamic, "kind") == "labelPerCase")
        {
            var note = $"One outcome for each entry of **{slotName(ReadString(dynamic, "slot") ?? "")}**, with the label of the case as its name.";
            if (ReadString(dynamic, "everyMatchMode") is { } mode)
                note += $" In the mode `{mode}`, the activity ends on the label of each case that matches.";
            notes.Add(note);
        }
        else if (payload.TryGetProperty("dynamicOutcomes", out dynamic) && dynamic.ValueKind == JsonValueKind.Object)
        {
            var source = InputName(inputs, ReadString(dynamic, "source"));
            var unmatched = ReadString(dynamic, "unmatched");
            var note = $"One outcome for each value of {source}, with the value as its name.";
            if (unmatched is not null)
                note += $" **{unmatched}** for each other value.";
            if (dynamic.TryGetProperty("selectsOnEveryCompletion", out var every) && every.ValueKind == JsonValueKind.True && ports.Contains("Done"))
                note += $" When {source} has values, the activity does not use **Done**.";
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

    private static string SlotDisplayName(IEnumerable<ActivityDesignFacet> facets, string name)
    {
        foreach (var facet in facets)
        {
            if (facet.Payload.ValueKind != JsonValueKind.Object || !TryGet(facet.Payload, "slots", out var slots) || slots.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var slot in slots.EnumerateArray())
                if (ReadString(slot, "name") == name)
                    return ReadString(slot, "displayName") ?? name;
        }

        return name;
    }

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

    private static string StartsWorkflow(ActivityDescriptor descriptor, IReadOnlyList<InputEntry> inputs)
    {
        if (!descriptor.IsTrigger)
            return "No";

        return inputs.FirstOrDefault(input => input.Key == "CanStartWorkflow") is { } option
            ? $"Yes, when **{option.DisplayName}** is on"
            : "Yes";
    }

    // ActivityUnit is the result of an activity that returns no value.
    private static string? ResultType(ActivityDescriptor descriptor) =>
        descriptor.Result is { } result && result.Type != TypeReferenceFactory.FromClrType(typeof(ActivityUnit), TypeAliasConvention.CanonicalAlias).Alias
            ? TypeText(new TypeReference(result.Type, result.CollectionKind is { } kind ? Enum.Parse<CollectionKind>(kind, ignoreCase: true) : CollectionKind.Single, result.Element))
            : null;

    private static string PackageVersion(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (informational is not null)
            return informational.Split('+')[0]; // The catalog leaves out build metadata too.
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
        return syntax is null or "Literal" or "Object" or "Json" ? text : $"{text} ({syntax})";
    }

    // Each option as the value a workflow's JSON holds, with the label Studio shows when that differs.
    private static IReadOnlyList<string> Options(JsonElement? specifications)
    {
        if (specifications is not { ValueKind: JsonValueKind.Object } ui)
            return [];
        if (TryGet(ui, "optionsProvider", out _))
            return ["(the host supplies them when you edit the input)"];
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
