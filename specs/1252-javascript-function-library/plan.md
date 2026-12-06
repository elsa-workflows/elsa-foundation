# Implementation Plan: Operator-supplied JavaScript function library

**Spec**: [spec.md](spec.md) | **Branch**: `claude/3052-js-library-9ea7fd` | **Base**: `initiative/3052-elsa3-to-elsa4-conversion`

## Summary

The Jint engine feature reads and checks each configured library when the shell's services are configured, and
registers one `JavaScriptHostFunctionDeclaration` per library function. Every existing consumer of the registered
function names (the Elsa 3 converter, the shadowing diagnostics, the .NET-usage analysis, editor completions) then
sees a library function as it sees any registered function, with no list or mode of its own (FR-018). The engine's
function installer binds the library's functions from the parsed form into each evaluation's engine instead of the
.NET bridge it builds for a host function, so they run on the script's own objects (FR-010).

## Technical Context

- C# / .NET, Jint 4.9 (Acornima syntax tree), xunit only.
- Engine feature: `essentials/src/Expressions/JavaScript/Jint/` (`JintFeature`, `Options/FeatureOptions.cs`,
  `Services/JavaScriptHostFunctions.cs`, the two evaluators, `Services/JintScriptEvaluators.cs`).
- Function contract: `essentials/src/Expressions/JavaScript/Core/Contracts/JavaScriptHostFunctionDeclaration.cs`.
- Converter: `extensions/Elsa3/src/Mapping/Services/Elsa3ExpressionRewriter.cs` (guidance text only) and its README.
- Constitution: no new project, package or project reference; the library types are internal to the Jint project,
  the only public additions are the settings (`JintFeature.Libraries`, `FeatureOptions.Libraries`,
  `JavaScriptLibraryOptions`) and the record's code (`JavaScriptValueDiagnostics.LibraryUsed`).

## Design

### Settings (FR-001 to FR-004)

- `JavaScriptLibraryOptions { Namespace, Path, Text }` in `Jint/Options`.
- `JintFeature.Libraries` (host configuration only, `[ManifestIgnore]`: no Studio settings surface) is copied to
  `FeatureOptions.Libraries`. A host that composes the evaluator outside a shell sets `FeatureOptions.Libraries`
  itself; `JintScriptEvaluators.Create` loads them the same way.
- A relative `Path` resolves against `AppContext.BaseDirectory`.

### Loading and checking (FR-005, FR-006, FR-009, FR-009a, FR-012, FR-013)

`JavaScriptLibraries.Load(entries)` (internal, `Jint/Services`) runs once per shell start, inside
`JintFeature.ConfigureServices`, so a refused library fails shell activation. Per entry:

1. Namespace: one JavaScript identifier, not a reserved root (`JavaScriptHostFunctions.IsReservedRoot`).
2. Source: exactly one of `Path` and `Text`; the file must exist and be readable.
3. Parse as a strict script. A syntax error is reported with its line and column, without the parser's description, which quotes the text.
4. Top level: only `FunctionDeclaration`, directives and empty statements. Anything else is refused with its kind
   (for example "a variable declaration") and line.
5. One function name declared twice is refused, and so is a function name that holds anything but letters, digits,
   `_` and `$` (the naming rule of every installed function).
6. Free names (`JavaScriptLibraryScopes`, a small scope walk over the tree): a reference to a workflow root, a script-only
   global (`workflowState`, `complete`, `getVariable`, `setVariable`), `globalThis`, `eval` or `Function` that the
   library does not declare is refused with the name and line; an assignment or update whose target nothing declares
   is refused the same way. Names are scoped as strict mode scopes them.
7. Hash: SHA-256 of the text's UTF-8 bytes, lower-case hex.
8. The prepared form (below) is built here too. A text that parses as a file but not inside a function, because its
   first line is a hashbang or an HTML-style comment, is refused as valid only as a whole script file.
9. The parsed form kept for binding is `(function(){"use strict";<text>\nreturn {f:f,...};})()`, prepared once with
   `Engine.PrepareScript`; the prefix sits on the text's first line so positions stay the library's own.

Across entries: a full name taken twice is refused naming both entries. The clash with a registered host function,
and a call to a host function declared `ReadsVariables`, are checked where all declarations are known, in the
`JavaScriptHostFunctions` constructor (resolved at shell activation by `JavaScriptHostFunctionCheck`).

### Registration (FR-007, FR-018, FR-021, FR-024)

`ConfigureServices` adds the loaded `JavaScriptLibraries` as a singleton and one
`JavaScriptHostFunctionDeclaration("<namespace>.<name>", …)` per library function. Its .NET implementation is never
called: the installer recognises a library's own declaration and binds the JavaScript function. Nothing else changes
for the consumers of the declarations. The Elsa 3 converter already matches a bare call to a prefixed declaration and
already refuses a name two declarations carry, so FR-021 and FR-022 need no converter code.

### Binding per evaluation (FR-008, FR-010, FR-011, FR-017)

`JavaScriptHostFunctions.Install` evaluates each library's prepared form in the new engine, which only creates the
function objects, and defines each function on its namespace object beside the host functions of that namespace. A
library function is defined as a read-only accessor: the getter returns the function and notes that the library was
used. Both evaluators call `Install` before `EvaluationLimits.Start`, so binding is not counted.

### The record (FR-014 to FR-016)

The first time an evaluation reads a function of a library, one `ExecutionWarning` of severity Information is
reported on the request's warning sink, code `VF-LIB-001`, details `namespace` and `hash`. That is the channel that
records run-time facts on the activity execution. It is reported at the read, so a step whose script then fails carries it too; the runtime drops every warning of a
failed input expression, this record included.
The shell initializer that checks the functions logs namespace, source, hash and function names at shell activation.

### Background (FR-019, FR-020)

No code. Tests show the two facts the default rests on.

### Converter guidance and docs (FR-023, FR-026)

- `Elsa3ExpressionRewriter`: the undeclared-call guidance gains the library route.
- `extensions/Elsa3/src/Mapping/README.md` and `EXTENSION_POINTS.md`; the JavaScript feature's `EXTENSION_POINTS.md`;
  `PublicAPI.Unshipped.txt` of the Jint project.

## Tests

- Jint unit tests: loading refusals (each FR-013 case), binding, by-reference, bare intra-library calls, host
  function call from a library, read-only namespace, hash record, no record without use, limits apply.
- Run-level test (`essentials/tests/Activities/Runtime/Tests`): a workflow whose Run JavaScript step and whose input
  expression call a library function that pushes into its argument; the step's execution carries `VF-LIB-001`.
- Background: a background-placed Run JavaScript step calling a library function is refused at publication.
- Converter: a bare call converts with a library declared; two libraries with one name are refused; the guidance
  names the library route; a migration fixture run with a library configured reports no missing-function finding.

## Risks

- A host function namespace shared with a library: handled by building one namespace object from both.
- The converter is shared with other conversion work: the changes here are a guidance string, a README section and tests.
