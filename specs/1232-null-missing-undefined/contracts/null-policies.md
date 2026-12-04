# Contract: null policies and diagnostics

## Workflow definition JSON (authored)

```json
{
  "strategyOptions": {
    "nullHandling": { "defaultOnNull": true, "undefinedAsNull": true }
  },
  "inputs": [
    { "name": "discount", "type": { "alias": "String" }, "isRequired": false }
  ]
}
```

Omitted `nullHandling` means both `false`. The block round-trips through export and import unchanged. A workflow
input accepts `null` whatever its type (omitted, it reads `null`); S-2 pins it in the
executable's input contract. Engineers set `nullHandling` through the converter option or this JSON / the definition
API; Studio has no control for it.

## Diagnostics

Codes follow the existing `VF-<AREA>-NNN` pattern (`VF-ACT-*`, `VF-READ-*`, S-8's `VF-PREC-*`) and the admission
reason codes of `WorkflowExecutableInputValidationReasonCodes` (`runtime.input.*`).

| Code | Severity | When | Names | Exists |
|---|---|---|---|---|
| `VF-ACT-003` | error | Omitted required activity input at publication; an optional, non-nullable .NET activity input whose type has no type default and that declares no default | node and input, workflow input, or variable | yes |
| `VF-ACT-014` | error | A member declared both required and with a default: "a default is set but Required is on; set Required off" (Q9) | node or activity definition, member | new |
| `VF-ACT-004` | error | `null` for a non-nullable target without `DefaultOnNull`, or whose type has no type default. A non-nullable target is a .NET activity input declared non-nullable, or a .NET activity's own read of a variable as a non-nullable value type | node, input or target | yes |
| `runtime.input.missing-required` | error | Admission: omitted required workflow input (#3731) | input | yes |
| `runtime.input.null-not-allowed` | error | Admission: explicit `null` for an input that the executable's input contract pins as non-nullable, refused like #3731's codes (category `Input`, `400`). An authored workflow input is never pinned so (FR-001a) | input | new |
| `VF-NULL-001` | info | `DefaultOnNull` substituted a type default for a non-nullable .NET activity input, or for a .NET activity's read of a `null` variable as a non-nullable value type, recorded on the invocation. A variable or output keeps the `null` (FR-014) | node, input, variable or output, default | new |
| `VF-UNDEF-001` | error | Publication, under either policy: a `Run JavaScript` body with a bound result and no `return`. Run time, without `UndefinedAsNull`: an input binding whose result is `undefined` (with the ADR 0083 guidance), a consumed `Run JavaScript` result that is `undefined`, or `undefined` assigned to a whole variable (FR-030) | activity, bound target or variable | new |
| `VF-UNDEF-002` | warning | An `undefined` object property was dropped (no `UndefinedAsNull`) | node, input or variable, JSON path | new |
| `VF-UNDEF-003` | warning | An `undefined` array element or sparse hole became a `null` placeholder (either policy) | node, input or variable, JSON path | new |
| `VF-NUM-001` | warning | `NaN` or `±Infinity` the script computed became `null` (either policy) | node, input or variable, JSON path | new |
| `VF-READ-001` | warning | A computed variable name matched nothing; read marked absent (built by S-4) | node, variable name | yes |
| `ELS3-ACTIVITY-NULL-UNCONVERTIBLE` | error | Converter: a null literal for a non-nullable activity input that Elsa 4 cannot publish. A null `SetVariable` / `SetOutput` value always converts (FR-004) | activity, member | yes |

Run-time warnings go through S-8's `IExecutionWarningSink` (`ExecutionWarning(Code, Message, Severity, Details)`), so
Studio shows them with the instance's other diagnostics. Under `UndefinedAsNull` an `undefined` property kept as `null`
gives no warning: the policy is the recorded, visible choice.

## Elsa 3 converter configuration

```json
{ "Elsa3Mapping": { "ApplyElsa3NullPolicies": true } }
```

When `true`, every converted workflow gets `nullHandling: { defaultOnNull: true, undefinedAsNull: true }`, and the
conversion report lists the policies.
