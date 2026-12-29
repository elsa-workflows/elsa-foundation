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

[ActivityInput(OptionsProvider = "catalog.fields", OptionsProviderDependencies = [nameof(Entity)])]
public string? Field { get; set; }
```

## Canonical hints

- `ActivityInputUIHints.Dropdown` → `"dropdown"`
- `ActivityInputUIHints.CheckList` → `"checklist"`
- `ActivityInputUIHints.MultiLine` → `"multiline"`: text that can hold line breaks, such as a message. Studio wraps other text too, but takes no line breaks in it.

Unknown hints remain legal so Studio plugins can claim them.

## Reconciliation rules

- String shorthand expands to `{label: value, value}`.
- Enum option values serialize as enum names.
- Numeric values must be finite and losslessly representable as a browser number; mathematically integral values outside ±9,007,199,254,740,991 are invalid.
- Derived-property option declarations replace the nearest inherited set; no declaration inherits the nearest base set.
- Static shorthand, typed option attributes, and provider keys cannot be combined.
- Invalid metadata throws an `InvalidOperationException` identifying activity type and input name.
