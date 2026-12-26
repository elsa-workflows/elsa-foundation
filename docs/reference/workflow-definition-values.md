# Workflow definition values

For the terms, see [workflow definition state and type reference](../glossary/elsa.md). The definition API and exported
workflow JSON carry the same `strategyOptions` data. Native workflows omit these engineer settings by default:

```json
{
  "strategyOptions": {
    "nullHandling": { "defaultOnNull": true, "undefinedAsNull": true }
  }
}
```

Publication pins both choices into the executable and its behavioral hash. Exporting and importing the definition
preserves them; execution needs no Elsa 3 converter installed. Studio has no policy controls.

## Admission and declarations

Requiredness tests presence before defaults. A required nullable input accepts supplied JSON `null`; omitting it is
refused before scheduling. A member declaring a default must be optional (`VF-ACT-014`). Studio turns Required off
when a default is applied and offers **Make optional** to recover an older contradictory contract.

An omitted optional workflow input uses its declared default first. Otherwise it receives null, whatever its type:
an optional `Integer` or `Date/Time` input that the caller leaves out reads null, not `0` or a date. Authored
variables, inputs, outputs and activity-contract members all accept null; no type needs a declared default.
An input of a .NET activity keeps its C# nullability. An optional one without a default stays absent when its
declaration accepts null; otherwise it uses `false` or zero, and a date/time, duration or Guid input needs a declared
default or publication refuses it (`VF-ACT-003`).

| Setting | Off | On |
|---|---|---|
| `defaultOnNull` | Null into a .NET activity input declared `int` faults with `VF-ACT-004`. | The same null reads `0` and records informational `VF-NULL-001`. |
| `undefinedAsNull` | Consumed undefined or a whole-variable undefined assignment faults with `VF-UNDEF-001`. An object property is dropped with `VF-UNDEF-002`. | Consumed undefined and undefined properties become explicit null. The target's null contract still applies. |

Default-on-null applies at the inputs of .NET activities declared non-nullable, and where a .NET activity reads a
variable itself as a non-nullable value type. A variable or output keeps a null
written by Set/SetOutput, a step-variable write or an output capture, under either setting.
A CLR non-nullable String has no supported non-null type default and still refuses null with either setting.
A RunJavaScript activity is the exception to `undefinedAsNull`: a consumed result that is undefined reads null under either
setting. Publication refuses a bound result whose script has no return statement.
An unassigned variable reads null whatever its type; declare a default of `0` or `false` where a script or a .NET
activity input needs one.

Graph inputs, initializers and captures retain protection minima through storage and retries. A null needs no external
payload, but keeps its original storage minimum and profile. Substitution runs before encoding, so an incompatible
driver or encryption requirement refuses a new scalar before storage. A graph output mapping refuses a value whose
protection or lifetime its pinned public result contract cannot preserve.

Expressions and completion-value forms do not universally require `return`. A Run JavaScript function body whose
result is bound must contain a return statement; a path that produces no value still uses the undefined boundary at
runtime. An unbound result writes nothing. Sparse array positions stay in place: holes and undefined elements become
null placeholders with `VF-UNDEF-003`. Computed NaN and infinity become null with `VF-NUM-001`. Existing execution
diagnostics show the codes, severity and permitted paths; protected reads restrict paths to the root.

Model-owned BPMN targets retain their own declared-default admission and optional omission. Native workflow workers
called by a model use the exact pinned worker's policies. The bounded authored BPMN model profile refuses strategy
overrides and explicit-null defaults instead of silently ignoring them.

## Elsa 3 conversion

`Elsa3MappingOptions.ApplyElsa3NullPolicies` defaults to true. Its corresponding engineer feature option records both
policies in converted definitions; setting it false keeps native Elsa 4 rules. For example, a converted missing-property
binding yields null with the option enabled and `VF-UNDEF-001` with it disabled. The converter no longer rewrites
expressions with `?? null`. The conversion report identifies the recorded choice.

See the [converter guide](../../modules/Elsa3/src/Mapping/README.md) and
[migration readiness](elsa3-migration-readiness.md) for unsupported declarations and built-in activity differences.
