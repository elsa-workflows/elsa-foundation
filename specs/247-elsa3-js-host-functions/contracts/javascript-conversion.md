# Contract: Elsa 3 JavaScript conversion (spec 247)

This table defines what each Elsa 3 JavaScript construct becomes in Elsa 4. The tests pin each row, and the Mapping
README's migration story is generated from this contract.

Every refusal is an Error, and a refused construct anywhere in a definition stops the whole definition from converting.

Spec 262 extends this contract: every value that leaves a bound expression ends in `?? null`, a converted script whose
last line is a `//` comment ends with a newline, and sloppy-mode-only JavaScript is refused. See
[javascript-strict-and-undefined.md](../../262-elsa3-undefined-strict/contracts/javascript-strict-and-undefined.md).

## Converts

| Elsa 3 | Elsa 4 | Notes |
|---|---|---|
| Top-level `return x` (expression) | `(function () {\n…\n})()` | The body runs as a function. The last statement must be a `return`, or an expression, which is prefixed with `return` |
| Bare top-level `return;` | `return null;` | Elsa 3 gave `null`; Elsa 4 refuses an undefined result |
| Top-level `return x` (RunJavaScript) | The body is unchanged apart from reads | Elsa 4 already runs a script as a function body |
| `get{Name}()`, where `{Name}` is a workflow input name exactly (standalone) or `Pascalize(input)` (reusable) | The same binding as `getInput("{input}")` | In a reusable conversion Elsa 3 declares inputs as variables, so only the Pascal-cased accessor exists (R-2) |
| `get{Name}()`, where `{Name}` is `Pascalize(variable)` exactly | The same binding as `getVariable("{variable}")` | Only variables whose name is all letters and digits get an accessor |
| `getCorrelationId()` | Parameter `elsa3CorrelationId` bound to `WorkflowInstance(correlationId)` | `null` when the instance has no correlation ID |
| `getWorkflowInstanceId()` | Parameter `elsa3WorkflowInstanceId` bound to `WorkflowInstance(instanceId)` | |
| `isNullOrEmpty(x)` | `__elsa3IsNullOrEmpty(x)`, a prelude local function: `v == null \|\| v === ""` | The argument is evaluated once |
| `isNullOrWhiteSpace(x)` | `__elsa3IsNullOrWhiteSpace(x)`: `v == null \|\| /^[\t-\r \u0085   -     　]*$/.test(v)` | The class is .NET's `char.IsWhiteSpace` set, which differs from JavaScript's `\s` |

Generated parameter names begin with `elsa3`, and prelude functions with `__elsa3`. Both are refused as ambiguous
(`VF-IMP-002`) if the script already declares the same name.

## Refused

These rows use the existing codes. Each row has its own message and its own guidance, which tells the Elsa 3 author
what to change so the workflow converts.

| Elsa 3 | Code | Guidance (Elsa 3 rewrite) |
|---|---|---|
| `get{Output}From{Activity}()` (an output accessor, which shadows all other accessors) | VF-IMP-005 | Capture the output into a variable and read it with `get{Variable}()` |
| `get{Name}()` with no matching input, variable or output | VF-IMP-005 | Declare the variable or input, or read it with `getVariable`/`getInput` |
| A generated accessor whose name equals a built-in (for example the variable `CorrelationId`) | VF-IMP-002 | Rename the variable or input |
| `set{Name}(…)`, `setVariable`, or mutating a read value | VF-IMP-005 | Use a Set Variable activity. Since spec 1231 (FR-032) a RunJavaScript body of a regular workflow converts `set{Name}` and `setVariable` for a variable (see the [Elsa 3 mapping README](../../../extensions/Elsa3/src/Mapping/README.md)) |
| `set{Name}(…)` where `Name` is a standalone workflow's input and no variable has the name | VF-IMP-005 | Copy the input into a declared variable and set that variable. Elsa 3 generated `set{Name}` for variables only: inputs are read-only (#5703). A registered host function with the member name `set{Name}` takes the call instead, unless the converter never matches the name (`setInput`, `setOutcome`, …) |
| `newGuid()`, `newGuidString()`, `newShortGuid()`, `getGuidString()`, `getShortGuid()` | VF-IMP-005 | For a value that is unique per run, use `getWorkflowInstanceId()`. Otherwise pass the value in as a workflow input. Elsa 4 has no random values in expressions |
| `Date` in any form, including `Date.now()` | VF-IMP-005 | Replace a `wait(ms)` loop with a Delay activity. Pass "now" and date values in as workflow inputs. Elsa 4 has no clock in expressions |
| `Math.random()`, `crypto.randomUUID()` | VF-IMP-005 | Pass the value in as a workflow input |
| `setOutcome(…)`, `setOutcomes(…)` in an input expression | VF-IMP-005 | Only a RunJavaScript script selects outcomes in Elsa 4. Move the call into a RunJavaScript, or route with a Decision or Switch activity. In a RunJavaScript script they convert since spec 1208 (S-3, FR-027): see the [Elsa 3 mapping README](../../../extensions/Elsa3/src/Mapping/README.md) |
| `toJson(x)` | VF-IMP-005 | Use `JSON.stringify(x)`; to copy, use `JSON.parse(JSON.stringify(x))`. Elsa 3's `toJson` escapes HTML characters and keeps .NET casing |
| `parseGuid(s)` | VF-IMP-005 | Keep the GUID as a string, and validate its format in the script if needed |
| `streamToBytes`, `streamToBase64` (other than on `f.openReadStream()`) | `ELS3-JS-HOST-FUNCTION-MISSING` | Elsa 4 scripts have no streams. Move the conversion into an activity. Since #5664 a registered host function with the name after its namespace prefix converts the call. Since spec 1247 `streamToBytes(f.openReadStream())` converts to `fileToBytes(f)`, and `bytesToString`, `bytesFromString`, `bytesToBase64` and `bytesFromBase64` convert as written (Elsa 4 built-ins) |
| `f.openReadStream()` used any other way, or another `IFormFile` member of a known file (`headers`, `copyTo(...)`) | VF-IMP-012 | Read the bytes as `streamToBytes(file.openReadStream())` (spec 1247 D4), and only `name`, `fileName`, `contentType` and `length` otherwise |
| `stringToBase64`, `stringFromBase64` | VF-IMP-005 | Elsa 4 expressions have no Base64 helpers. Move the conversion into an activity |
| `getConfig(…)` | VF-IMP-005 | Pass the setting in as a workflow input. Since #5664 a registered host function with this name after its namespace prefix (`acme.getConfig`) converts the call |
| `getWorkflowDefinitionId`, `getWorkflowDefinitionVersionId`, `getWorkflowDefinitionVersion`, `getWorkflowInstanceName`, `setWorkflowInstanceName`, `setCorrelationId`, `getLastResult` | VF-IMP-005 | Specific message per name. Elsa 4 expressions cannot read or set these. Since #5664 a registered host function with the name after its namespace prefix converts a call to a definition reader or `getLastResult`; the instance-name and correlation helpers are never matched |
| `DateTime`, `DateTimeOffset`, `TimeSpan`, `Guid`, `Random`, lodash `_`, `moment` | VF-IMP-005 | Unchanged from spec 236 |
| Elsa 3 `args` | VF-IMP-005 | Unchanged from spec 236 |
| `getOutputFrom` or helpers with a computed name, or an accessor used as a value | VF-IMP-006 | Unchanged from spec 236 |
| Any other call to an undeclared function | VF-IMP-005 | "unknown or unapproved host function". Since #5664 a registered host function whose name after its namespace prefix is the Elsa 3 name (`acme.lookupCustomer` for `lookupCustomer`) converts the call, and the guidance says to register one named `<prefix>.<name>`, or (spec 1252) to add the JavaScript text the Elsa 3 host ran in every engine as a JavaScript library, whose functions are matched the same way; a standard JavaScript or CLR global is never matched, and its refusal gives no such advice |
| A body with a top-level `return` whose last statement is neither a `return` nor an expression | VF-IMP-006 | End the script with `return` |
