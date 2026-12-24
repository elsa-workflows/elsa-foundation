# Data Model: Null, missing and undefined

## Value state (existing, `ValueEnvelope.Presence`)

| State | Meaning in this spec |
|---|---|
| `Absent` | No value was supplied and none was materialized. After admission, never seen for a declared workflow input. |
| `ExplicitNull` | The value `null`, supplied or materialized. Valid for nullable targets. |
| `Present` | A value. |
| `Withheld` | Unchanged; out of scope. |

ADR 0091 decision 8: these two states are the null representation for declared members. Every store already writes
`Presence`; T017 verifies round-trips per provider. A variable or workflow-input change that the S-8 bridge writes
as JSON `null` is stored as `ExplicitNull`.

## `WorkflowStrategyOptions.NullHandling` (new, authored)

| Field | Type | Default | Meaning |
|---|---|---|---|
| `DefaultOnNull` | bool | `false` | `null` for a non-nullable target becomes the type default (`Boolean`, the number types and enums only, FR-001b). |
| `UndefinedAsNull` | bool | `false` | An `undefined` JavaScript result or property becomes `null`; a consumed script result that is `undefined` gives `null` instead of a fault. |

## `WorkflowExecutable.ValuePolicies` (new, pinned)

Same two fields. Written in the hash payload as `valuePolicies` only when at least one is `true`.

## Workflow inputs carry no nullability flag

An authored workflow input accepts null whatever its type (Q8), so `WorkflowDeclaredInput` has no `IsNullable` and
neither its stored form nor the hash payload's `inputContract` mentions nullability. `HasExplicitNullDefault` tells a
declared default of null from no declared default. `InputDefinition.IsNullable` stays, because .NET activity
descriptors carry it, derived from the C# type.

## Undefined policy at evaluation (no new pinned field)

The JavaScript evaluator receives the executable's pinned `ValuePolicies.UndefinedAsNull` with each evaluation and
passes it to S-8's value bridge writer. Bindings get it from the input materializer, which holds the executable;
`Run JavaScript` gets it from its `ActivityExecutionContext`, on which the runtime puts the executable's value
policies. No per-binding copy is pinned: the
workflow-level value is already in the hash, and a second copy would only have to agree with it.

## Admission (state transition)

`WorkflowStartDispatcher.ApplyInputContract`, added by #3731, before the start policy and enqueue. Steps marked
*S-2* are what this spec adds; the rest is on `main` already.

```text
request ──validate names / required presence──▶ refused when invalid or required input absent
        └─complete──▶ supplied | declared default | ExplicitNull (omitted, whatever the type, S-2)
                    ──validate null / type──▶ null accepted whatever the type; refused if the type does not fit
                    ──enqueue──▶ start command ──▶ start checkpoint (seed)
```

`IWorkflowExecutableInputValidator.Validate` completes and checks the inputs of a start. `ValidateKnownInputs` applies
the same checks to the inputs known so far: it permits a required input that is not supplied yet, and leaves an omitted
optional input out instead of completing it with null. A workflow input takes no type default, so default-on-null does
not change it.

## `Elsa3MappingOptions` (new)

| Field | Type | Default |
|---|---|---|
| `ApplyElsa3NullPolicies` | bool | `true` |
