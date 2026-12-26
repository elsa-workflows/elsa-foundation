# Value adapters

A value crosses a boundary only through an adapter with a written contract ([ADR 0046](../adr/0046-output-binding-coercion-uses-pinned-value-representations.md) V3,
amended by [#3422](https://github.com/elsa-workflows/elsa-foundation/pull/3422)). This page is that contract for
JavaScript, activity inputs and outputs, and Liquid ([spec 1228](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/1228-value-model-conversion/spec.md)
FR-027). The core value is valid JSON with a type and a presence (V1). An adapter rule never changes in place: a
change after 4.0 comes with its own plan for executables already published (FR-028). Today there is one version of each
adapter; nothing is stamped into an executable or checked at run time.

## JavaScript — JSON profile, version `json-1`

Script activities (Run JavaScript) and JavaScript input expressions use the same adapter (D-15), through the
replaceable script value bridge (`IScriptValueBridge`; default: copy, compare, patch). No .NET object, type or member
is reachable from either (D-16).

### Into JavaScript

| Core value | JavaScript value | Loss |
|---|---|---|
| Object | Plain, changeable object; key order and casing kept | none |
| Array | Real, changeable array | none |
| String (dates included) | String | none |
| Boolean, null | Boolean, null | none |
| Number whose JavaScript JSON form has the same value (`10.50` → `10.5`, `2.0` → `2`, `1e21` → `1e+21`) | Number | none |
| Integer beyond ±(2^53 − 1) or decimal with more digits than a double holds (`9007199254740993`, `0.10000000000000000000000000001`) | Number (the nearest double) | lossy; recorded when it enters |
| A number that becomes `Infinity`, or a non-zero number that becomes `0` | Number | lossy |
| Absent | `undefined` | S-2 rules |

A number is lossy when the JavaScript number, written as JSON, differs in value from the stored one (V9). The check
is exact for any length and exponent. A number held as a string (`"9007199254740993"`) is a string and never lossy.

### Out of JavaScript

| What the script did | What the bridge reports | Then |
|---|---|---|
| Read only | Unchanged | Nothing is written |
| Changed a member | Member change | The step write keeps the other members' stored text |
| Assigned a whole value | Whole assignment | The step write replaces it |
| Changed an array | Whole array | The step write replaces the array |
| Set a member equal, as a JavaScript value, to what it read | Unchanged | Nothing (ADR 0090 C2; a string forces the write) |
| Added a member JSON cannot hold (a function, a Symbol, `undefined`) | Unchanged | Nothing: JSON drops such a member, so the stored value is what it was (an input expression is not refused for it) |
| Returned a value | Result | The result, as JSON |
| Returned a Promise | Result | The value the Promise settled with, as JSON (issue #5687, as in Elsa 3). A rejected Promise faults the evaluation as `throw reason` would; one that never settles faults with `VF-PROMISE-001`. Only the top-level result is unwrapped: a Promise inside returned data is written as `{}`, as in Elsa 3 |

An entered value written unchanged, as a result or inside another value, is written from its original JSON, so it
carries no loss. Such a lossy number gets no read warning (`VF-PREC-002`), even when the script also computed with it:
the bridge sees the values a script read and wrote, not the operations on them. Any other written number that equals, as a double, a lossy entered number carries that loss
(FR-011a). Changing `args` is local to the evaluation and never a write.

A script activity reads workflow variables through `variables` and `getVariable` over its step's variable session
(spec 1222 FR-033): each read is recorded with its version and protection, and returns the committed value plus the
step's own writes. Its changes go to the step write path of ADR 0090 (spec 1231), committed with the step; every
change meets the precision policy before any is written. Its result, and its output's inspection record, take the strongest
protection among the values it read (spec 1228 US7). A loop's item or index is frozen in the script, so changing it
throws where the script does it (spec 1231 FR-006). An input expression never writes (ADR 0083 `binding-readonly-v1`).

### Refusals and warnings

| Case | Default | Code | Diagnostic |
|---|---|---|---|
| A lossy number reaches a write | Refused by the precision policy | `VF-PREC-001` | Path, stored and written value; an integer "exceeds the largest integer a JavaScript number holds exactly (9007199254740991)", a decimal "has more digits than a JavaScript number holds"; remedy: hold the number as a string. When the step or expression read a protected value: the target and the reason only, no number and no path |
| A lossy element of an array written whole | Refused by the precision policy | `VF-PREC-001` | The array path, "written as a whole", each lossy element with both values; remedy: hold it as a string or do not change the array |
| A lossy number read but not written | One warning per evaluation, recorded on the activity execution and shown in its inspection (`Warnings`) | `VF-PREC-002` | The lossy paths and why; never a value. When the evaluation or step read a protected value, and in the log, only the roots (`variables.order`, `args`): a member below can be a key of that value |
| A lossy number passed to a host function | One warning per function and set of paths in an evaluation, recorded on the activity execution and logged; the call runs with the nearest value JavaScript holds (spec 1223 FR-028) | `VF-PREC-002` | The function and the argument path (`argument 0.order.id`); the protected form and the log name the argument only |
| An input expression assigns a variable or a member of one, visibly in its source | Refused at publish | `VF-BIND-001` | Node, input, variable, path; "input expressions only read"; use a script activity, or change a copy made with [`deepClone`](#copying-a-value-deepclone) |
| An input expression changes a read value in a way publication cannot see | Evaluation fails, nothing written | `VF-BIND-001` | Same; when a value it read is protected, the declared variable only, no path, and no name it computed |
| A script activity changes a value it read without assigning the variable (`variables.order.total = 1`) | Written (a partial update); one warning recorded on the activity execution | `VF-WRITE-001` | The variable and the changed paths; when a value it read is protected, the variable only. Assign the variable to make the write explicit, or change a copy (`deepClone(variables.order)`, see [below](#copying-a-value-deepclone)) to leave the variable unchanged |
| A script or input expression returns a Promise that never settles (`new Promise(() => {})`; an evaluation has no timers) | Evaluation fails, nothing written | `VF-PROMISE-001` | "a Promise that never settles"; remedy: resolve or reject it within the script, or return the value itself |
| A script activity reads a name no visible variable has | Reads `undefined`; one warning | `VF-READ-001` | The name; when a value it read is protected, none |

### Copying a value: `deepClone`

`deepClone(value)` returns an independent deep copy of a JSON value (issue #6215). It is a built-in
(`JavaScriptBuiltInFunctions.DeepClone`) in both Run JavaScript and input expressions. Changing the copy, nested
arrays and objects included, never changes the variable, so it raises neither `VF-WRITE-001` nor `VF-BIND-001`:

```js
const draft = deepClone(variables.order);
draft.items.push(item);       // the variable `order` is unchanged
draft.customer.name = 'Ada';  // so is its nested object
return draft;
```

A spread (`{ ...variables.order }`) is a shallow copy: nested objects and arrays are still the variable's, so changing
them changes the variable.

- **What it copies.** The copy has a JSON shape, like a host function's argument and result (spec 1223 FR-011): a
  `Date` becomes its ISO text, `undefined` becomes `null`, and a function or symbol is refused with a `TypeError`. Below
  the top level, as in `JSON.stringify`, a member that is `undefined`, a function or a symbol is left out, and such an
  array item becomes `null`. Called with no argument it returns `undefined`. Under the .NET
  interop opt-in (#4103) a .NET object crosses the same JSON boundary as any host function argument: the copy holds
  its JSON form, never the live object, or the call fails when it has none. The value is bounded by the Jint feature's
  result limits (`MaxResultBytes`, `MaxResultDepth`, `MaxResultNodes`), as every host function argument is: a larger
  value fails the call.
- **Publish.** A value passed to `deepClone` does not escape (spec 1231 FR-019), so
  `deepClone(variables.order)` alone does not put `order` among the variables the step may write. A script that
  declares its own `deepClone`, or whose source names `toJSON` (making the copy runs it, and it can change the
  value), loses this. Like the analyzer's other cases of code a script installs on a prototype (a `toString` override
  read by `'' + variables.o`), a `toJSON` installed without naming it is not seen; the run-time `VF-WRITE-001`
  still reports the change.
- **Numbers.** A lossy number stays lossy in the copy: passing it raises `VF-PREC-002` like any host function
  argument, and writing it is refused (`VF-PREC-001`). Hold such numbers as strings.
- **Name.** Built-in names are reserved and unprefixed (ADR 0045 §5 D-5): a script or expression that declares one
  gets the `ShadowedFunction` warning, and a `let`, `const`, `class` or function declaration hides the built-in (a
  host function's namespace root, such as `acme`, behaves the same). A top-level `var` of such a name fails in a statement-form input expression, since it would write the read-only
  global; it works in Run JavaScript, whose body runs inside a function. The name `deepClone` is easy for workflow
  engineers to remember, and it says that the copy is deep, unlike a spread. It was chosen over `clone`, which scripts
  commonly use for their own locals: `const clone = clone(x)` would read the local before it is set. A script's own
  `deepClone` helper still gets the warning and hides the built-in; name the copy something else
  (`const copy = deepClone(variables.order)`).

The precision policy is one replaceable host-wide component (`IJavaScriptPrecisionPolicy`, D-17). Elsa ships only
`RefusingPrecisionPolicy`, with no options and no per-workflow or per-node override. A host that wants other handling
installs its own policy.

The bridge records its cost per evaluation on the `Elsa.Expressions.JavaScript` meter:
`elsa.javascript.value_bridge.enter.duration`, `elsa.javascript.value_bridge.collect.duration` (milliseconds) and
`elsa.javascript.value_bridge.bytes` (FR-010).

### Files and bytes

A `File` value (spec 1247), for example an item of an HTTP Endpoint's `Files` output, is stored as JSON: `name` (the
form field), `fileName`, `contentType`, `length` and `content`, its bytes as standard Base64. A script sees a file
without `content` (ADR 0046: a script sees the reference, never the bytes); it reads the bytes with the built-in
`fileToBytes(file)`, so scripts keep working when files are later stored elsewhere:

```js
const text = bytesToString(fileToBytes(variables.upload));
```

`fileToBytes`, `bytesFromString` and `bytesFromBase64` return a `Uint8Array`; `bytesToString` and `bytesToBase64` take
one (or an array of integers 0–255). Byte arrays live only inside the script. A byte array returned, written to a
variable or passed to a host function fails the run with a message to convert it first with `bytesToBase64` or
`bytesToString`; workflow values are JSON.

A file the script read keeps its stored bytes when it leaves the script, written back unchanged or with another member
changed. A script cannot create a file: setting `content`, or writing an object of the stored file shape it did not
read, fails the run, and `fileToBytes` accepts only files the script read. The bridge recognizes a file by that exact
shape (`name`, `fileName`, `contentType`, `length`, `content`, and nothing else).

## Activity inputs and outputs

| Direction | Accepts | Produces | Lossless | Refused |
|---|---|---|---|---|
| Core value → .NET input | JSON whose kind matches the input type | The .NET value, through the shared serializer baseline (S-9) | Every value the type holds | A JSON kind that does not match a scalar target; text is never parsed into a boolean or a number (D-12) |
| Dynamic kind (`Any`, a script result) → a scalar input (`Boolean`, `String`, a number) | A JSON value of the matching kind, through `elsa.json@1`; an integral target only a number that fits | The same value | Always | Another kind, at run time (FR-025). An imported Elsa 3 script result is checked at import instead (`ELS3-UNTYPED-RESULT`, spec 1228 US6) |
| Dynamic kind (`Any`) → `JsonElement`, `JsonElement?`, `JsonNode` | Any valid JSON | The same JSON, no conversion step | Always | — |
| Dynamic kind → `JsonObject`, `JsonArray` | Any valid JSON at publish | The same JSON | When the shape matches | A value of another shape, at run time, with a diagnostic |
| A declared object, array or single value → a type of another JSON shape | — | — | — | At publish, for every `Auto` binding: `VF-COER-001`, `JsonShapeMismatch` (spec 1228 FR-021a). An explicit JSON text conversion into a `String` is not refused |
| .NET output → core value | The output's .NET value | JSON through the shared serializer baseline | Every value the type holds | A value with no JSON form |

Dates, unmatched keys and member casing follow S-9 (spec 1207);
this page adds no second rule. `DateOnly` and `TimeOnly` are stored as ISO 8601 text (`"2026-10-28"`, `"09:15:00"`).

## Liquid

Liquid reads JSON numbers as decimals and does not narrow them, so it needs no precision policy. It renders text: a
template's result is a string. A member that only a .NET object would have renders empty; no .NET member is
reachable.

A template can use the filters of Fluid, the Liquid library, and `base64` and `keys` as in Elsa 3. `base64` encodes a
list or an object as JSON and any other value as the template renders it, so a Boolean is `true` where Elsa 3 encoded `True`. The time filters `date`, `format_date` and `time_zone` are refused, and so is a
filter that does not exist.
