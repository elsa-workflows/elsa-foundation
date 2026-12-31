# Activity Input Authoring Contract

Every public property of an activity class with a public setter is an input. Attributes are optional: they add what this page describes, and [ADR 0101](../adr/0101-unobtrusive-activities-on-the-kernel.md#1-one-class-per-activity) has the rules without them.

## Attribute surface

`ActivityInputAttribute` adds optional `UIHint`, `Options`, `OptionsProvider`, and `OptionsProviderDependencies` properties. `ActivityInputOptionAttribute` is repeatable on an activity input property and accepts `label` plus an attribute-compatible scalar `value`.

Examples:

```csharp
[ActivityInput(UIHint = ActivityInputUIHints.CheckList, Options = ["GET", "POST"])]
public ICollection<string>? Methods { get; set; }

[ActivityInput(UIHint = ActivityInputUIHints.Dropdown)]
[ActivityInputOption("Low", 1)]
[ActivityInputOption("High", 10)]
public int? Priority { get; set; }

[ActivityInput(UIHint = ActivityInputUIHints.ComboBox, Options = ["application/json", "text/plain"])]
public string? ContentType { get; set; }

[ActivityInput(OptionsProvider = "catalog.fields", OptionsProviderDependencies = [nameof(Entity)])]
public string? Field { get; set; }
```

An input of an enum type offers the enum's members when it declares no options. That does not apply to a list of enum values, to a `[Flags]` enum or to an input with its own JSON converter.

## Options at design time

`OptionsProvider` names an `IActivityInputOptionsProvider` (package `Elsa.Workflows.Design.Core`). Studio asks it each time the author opens the activity, and again when an input in `OptionsProviderDependencies` changes.

```csharp
internal sealed class FieldOptionsProvider(ICatalog catalog) : IActivityInputOptionsProvider
{
    public string Key => "catalog.fields";

    public async ValueTask<IReadOnlyList<ActivityInputOption>> GetOptionsAsync(ActivityInputOptionsContext context, CancellationToken cancellationToken = default)
    {
        var fields = await catalog.ListFieldsAsync(cancellationToken);
        return [.. fields.Select(field => new ActivityInputOption(field.DisplayName, field.Name))];
    }
}

services.TryAddEnumerable(ServiceDescriptor.Scoped<IActivityInputOptionsProvider, FieldOptionsProvider>());
```

`context` holds the workflow and the activity as the author sees them now, so a provider can narrow its options to the value of another input.

## Canonical hints

- `ActivityInputUIHints.Dropdown` → `"dropdown"`: takes only the offered values. Studio uses it for a single value with options and no hint.
- `ActivityInputUIHints.ComboBox` → `"combobox"`: offers the values and also takes any other text or number. Only for a text, a number or each item of a list of them, and not for a sensitive input.
- `ActivityInputUIHints.CheckList` → `"checklist"`: takes several of the offered values. Studio uses it for a list with options and no hint.
- `ActivityInputUIHints.MultiLine` → `"multiline"`: a field of several lines for text that can hold line breaks, such as a message or a body. It grows with its text. Studio wraps other text too, but takes no line breaks in it. On a `JsonElement` input what the author types is text, also when it looks like JSON, so use the hint only where text is the usual value. Without a hint Studio takes JSON in such an input and points out text that is not valid JSON.

Unknown hints remain legal so Studio plugins can claim them.

## Reconciliation rules

- String shorthand expands to `{label: value, value}`.
- Declared enum options serialize as enum names. The members that an enum input offers by itself are written by the enum's own converter, if it has one.
- Numeric values must be finite and losslessly representable as a browser number; mathematically integral values outside ±9,007,199,254,740,991 are invalid.
- Derived-property option declarations replace the nearest inherited set; no declaration inherits the nearest base set.
- Static shorthand, typed option attributes, and provider keys cannot be combined.
- Invalid metadata throws an `InvalidOperationException` identifying activity type and input name.
