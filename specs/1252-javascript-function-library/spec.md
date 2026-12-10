# Feature Specification: Operator-supplied JavaScript function library

**Feature Branch**: `claude/3052-js-library-9ea7fd`

**Created**: 2026-12-04

**Status**: Implemented — the engine, the run record, the converter guidance and the tests are in place

**Initiative**: part of #3052 (Elsa 3 to Elsa 4 conversion).

**Input**: Elsa 4 must let an operator bring their own JavaScript file or text whose functions are available to every
script. The eight decisions this spec applies are listed under *Decisions applied*.

## Problem

In Elsa 3 it is an ordinary extension pattern to handle the `EvaluatingJavaScript` notification and call
`engine.Execute(scriptText)`, so shared plain-JavaScript functions exist in every script's engine.

Example. An operator keeps this text in configuration:

```javascript
function validateAcmeOrder(order, results) {
  if (!order.id) results.errors.push({ path: "id", message: "missing" });
}
```

and workflow scripts call it:

```javascript
const results = { errors: [] };
validateAcmeOrder(getOrder(), results);
return results.errors.length === 0;
```

The function returns nothing. It reports by changing its argument.

Without this feature Elsa 4 has no counterpart:

- The converter refuses the call: "JavaScript calls unknown or unapproved host function 'validateAcmeOrder'"
  (`ELS3-JS-HOST-FUNCTION-MISSING`).
- A registered .NET host function cannot replace it one-to-one. Host functions receive JSON copies of their arguments
  (ADR 0045 §5 D-5), so the `push` changes a copy and the caller's `results.errors` stays empty.
- The only remaining route is to paste the function into every script that uses it.

## Decisions applied

| # | Decision | Where in this spec |
|---|---|---|
| 1 | Host-level and operator-supplied: a file or text given through host or shell configuration. Not an authored, versioned asset in Studio. | FR-001 to FR-004 |
| 2 | Library functions are ordinary custom functions: callable from every JavaScript expression and Run JavaScript step, known and approved by the same rule as any registered function, and inside they may call anything a script may call. | FR-005 to FR-009, FR-018 |
| 3 | They run in the script's own engine on the script's own objects, by reference. Stated and tested. | FR-010, FR-011 |
| 4 | A name clash with a registered function or another library function is refused at startup with a clear message. | FR-012, FR-013 |
| 5 | Runtime configuration, not pinned to a published definition; the library's hash is recorded in the run journal. | FR-014 to FR-016 |
| 6 | Parsed once and reused, not re-run before every evaluation. | FR-003, FR-017 |
| 7 | Background execution: the default is the safe one. Nobody has to declare anything to be safe. Aligned with spec 1230. | FR-019, FR-020 |
| 8 | The converter and the publish check know the library's function names; the missing-function guidance mentions this route. | FR-021 to FR-025 |

## User Scenarios & Testing *(mandatory)*

Actors: **operators** (configure the host and supply the library), **workflow authors** (call library functions from
expressions and scripts), and **migration engineers** (convert Elsa 3 workflows whose scripts call injected functions).

### User Story 1 - Shared functions from one configured library (Priority: P1)

An operator puts shared JavaScript functions in one file or one piece of text in the host's configuration. Every
JavaScript input expression and every Run JavaScript step can call them. A function that changes its argument changes
the caller's object.

**Why this priority**: this is the capability that is missing. Without it the function is pasted into every script.

**Independent Test**: configure a library holding `validateAcmeOrder` under the namespace `acme`; evaluate an input
expression and run a Run JavaScript step that each call `acme.validateAcmeOrder(order, results)`; both see the pushed
error in their own `results` object.

**Acceptance Scenarios**:

1. **Given** a library configured as a file path with namespace `acme` that declares `validateAcmeOrder`, **When** an
   input expression evaluates `acme.validateAcmeOrder({}, r)` after `const r = { errors: [] }`, **Then** `r.errors`
   holds one entry.
2. **Given** the same library given as inline text instead of a path, **When** a Run JavaScript step calls the
   function, **Then** it behaves the same.
3. **Given** an Elsa 3 script file used unchanged, in which `validateAcmeOrder` calls `acmeValueAt(order, "id")` of
   the same file by its bare name, and the operator only assigns the namespace `acme` in configuration, **When** a
   workflow script calls `acme.validateAcmeOrder(order, results)`, **Then** the inner call runs. Only calls from
   workflow scripts carry the prefix.
4. **Given** a library function that calls the registered host function `acme.lookupRate(code)`, **When** a script
   calls it, **Then** the host function runs and the result is returned.
5. **Given** a library function that returns an object it built, **When** the script changes that object, **Then** no
   copy is involved: the script holds the same object the function built.
6. **Given** no library configured, **When** the host starts, **Then** nothing changes for any script.

---

### User Story 2 - A wrong library stops the host, with the reason (Priority: P1)

An operator who supplies a library that cannot be used gets a startup failure that says what is wrong and where, not
a script that fails later in a running workflow.

**Why this priority**: the library is used by every script, so a silent problem affects every workflow.

**Independent Test**: for each refusal case, start a host with that library and read the startup error.

**Acceptance Scenarios**:

1. **Given** a library function whose full name equals a registered host function (`acme.lookup` twice), **When** the
   host starts, **Then** startup fails naming the function and both sources.
2. **Given** two libraries, or one library, that declare the same full name twice, **When** the host starts, **Then**
   startup fails naming the function.
3. **Given** a library path that does not exist or cannot be read, or a library with both a path and inline text, or
   neither, **When** the host starts, **Then** startup fails naming the library entry and the reason.
4. **Given** a library with a syntax error, **When** the host starts, **Then** startup fails with the position of
   the error, without quoting the library's text.
5. **Given** a library with a top-level statement that is not a function declaration (for example `registerAcme();`
   or `var acmeCount = 0;`), **When** the host starts, **Then** startup fails naming the kind of statement and its
   line, not its text, and saying that a library holds function declarations only.
6. **Given** a library function that names a workflow read root (`variables.Total`), **When** the host starts,
   **Then** startup fails naming the root and the line, with guidance to pass the value as an argument.
7. **Given** a library function that assigns to a name nothing declares (`total = 0;`), **When** the host starts,
   **Then** startup fails naming the name and the line: a library runs in strict mode, as every script does.

---

### User Story 3 - An Elsa 3 script that calls an injected function converts (Priority: P1)

A migration engineer converts a workflow whose scripts call a function the Elsa 3 host injected. With the function in
the configured library, the call converts. Without it, the finding says that a library is the route for a function
that came from an injected script.

**Why this priority**: this is the migration blocker the decision was made for.

**Independent Test**: convert `validateAcmeOrder(getOrder(), results)` once with a library that declares the function
and once without.

**Acceptance Scenarios**:

1. **Given** a library with namespace `acme` declaring `validateAcmeOrder`, **When** an Elsa 3 script calling
   `validateAcmeOrder(order, results)` is converted, **Then** it converts to `acme.validateAcmeOrder(order, results)`
   with no `ELS3-JS-HOST-FUNCTION-MISSING` finding.
2. **Given** no library, **When** the same script is converted, **Then** it is refused with
   `ELS3-JS-HOST-FUNCTION-MISSING`, and the guidance names both routes: register a .NET host function, or, when the
   function came from a script the Elsa 3 host injected into the engine, put that script in a JavaScript library.
3. **Given** two configured libraries, or a library and a registered host function in another namespace, that carry
   the same function name, **When** a script calling that bare name is converted, **Then** it is refused with guidance
   naming the candidates; the converter does not pick one.
4. **Given** the library configured on the migration host, **When** the migration CLI assesses a definition whose
   scripts call the library's functions by their bare names, **Then** its report holds no
   `ELS3-JS-HOST-FUNCTION-MISSING` finding for those names.

---

### User Story 4 - A changed library is visible on the run (Priority: P2)

An operator who changes the library can see, on a run, which library its steps ran with.

**Why this priority**: the library is not pinned to a published definition, so the record is the only way to tell
that behaviour changed between two runs of one definition.

**Independent Test**: run a workflow that calls a library function, change the library, restart, run it again; the
two runs show different library hashes.

**Acceptance Scenarios**:

1. **Given** a step whose script calls a library function, **When** it runs, **Then** the step's record holds the
   library hash that was in effect.
2. **Given** a step whose scripts do not use the library namespace, **When** it runs, **Then** nothing is recorded
   for it.
3. **Given** a host starting with a library, **When** startup completes, **Then** the log names each library entry,
   its hash and its function names.

---

### User Story 5 - Background placement stays safe without a declaration (Priority: P2)

A workflow author cannot end up with a library function running on a background worker by accident.

**Why this priority**: the safe default must hold without anyone having to know about it.

**Independent Test**: place a Run JavaScript step that calls a library function in the background; publication
refuses it. Place a background-safe activity whose input expression calls a library function; the expression is
evaluated on the coordinator and the worker receives only the value.

**Acceptance Scenarios**:

1. **Given** a Run JavaScript step that calls a library function, **When** it is placed in the background and
   published, **Then** publication refuses it with `VF-BG-001`, as for any Run JavaScript step (spec 1230).
2. **Given** a background-safe activity with an input expression that calls a library function, **When** it runs,
   **Then** the expression is evaluated on the coordinator and no library function runs on the worker.

---

### Edge Cases

- **A directive or a stray semicolon at the top level** (`"use strict";`, the `;` after a function's closing brace):
  allowed; neither is a statement that runs.
- **Nothing carries over between evaluations**: every evaluation binds the library's functions anew in its own
  engine, and a library has no top-level state.
- **A script declares the library's namespace root** (`const acme = ...`): the existing shadowing warning for a
  namespace root applies, and inside that script the script's own declaration wins.
- **A script tries to replace a library function** (`acme.validateAcmeOrder = ...`): refused by the engine, as for a
  registered function. The namespace object is read-only.
- **A library function passed as a value** (`items.forEach(acme.checkItem)`): works, it is an ordinary function.
  The converter leaves its handling of a bare function name used as a value unchanged.
- **A library function that throws**: the script sees an ordinary JavaScript error and may catch it.
- **A library function that loops**: its work counts against the calling evaluation's limits (time, statements,
  memory, recursion); it has no budget of its own.
- **A dynamic call** (`acme[name](x)`): runs, and counts as use of the library for the record like any other read of a
  library function: the record is made when the function is read from its namespace at run time, not by reading the
  script's text.
- **The library is written for Elsa 3** and calls Elsa 3 globals: it is not converted. It is Elsa 4 JavaScript and
  the operator ports it; an unknown name inside it fails when the function runs, as in any script.
- **A host that composes the script engine outside a shell** (the kernel preview host): the library is configured
  on that host's JavaScript options and behaves the same.
- **The migration CLI's `inventory` mode** reads committed configuration only (spec 1237 FR-008): a library
  configured only in local or secret sources is not seen there.
- **A shell without the JavaScript engine feature**: no library, nothing to configure.

## Requirements *(mandatory)*

### Functional Requirements

**Configuration (decision 1)**

- **FR-001**: The JavaScript engine feature MUST accept zero or more library entries in its host or shell settings.
  Each entry has a namespace and exactly one of: a file path, or inline text.
- **FR-002**: A relative path MUST resolve against the host application's base directory. The file is read as UTF-8
  text.
- **FR-003**: Every library MUST be read and parsed once, at startup of the shell. A changed file takes effect when
  the shell starts again. Nothing watches the file.
- **FR-004**: There MUST be no Studio surface, API or store for authoring, versioning or publishing a library.

**What a library is (decisions 2 and 6)**

- **FR-005**: A library's top level MUST hold function declarations only. Any other top-level statement MUST be
  refused at startup (FR-013), with a message that names the kind of statement and its line and never quotes the
  library's text. Directives and empty statements are not statements in this sense.
- **FR-006**: Every top-level function declaration of a library is a **library function**. Its full name is
  `<namespace>.<function name>`, following the naming rule of registered functions (ADR 0045 §5 D-5, spec 1223
  FR-027). The operator chooses the namespace and assigns it in configuration only: the library's text does not carry it, so an
  existing script file is used unchanged. There is no default namespace and no tool picks one: a migration tool or
  assistant MAY suggest a name, and the operator decides.
- **FR-007**: Library functions MUST be callable, by full name, from every JavaScript input expression and every Run
  JavaScript script, on every evaluation path the host offers.
- **FR-008**: Inside a library function, code MAY call other functions of the same library by bare name, library
  functions of any library by full name, Elsa's built-in functions, and registered host functions.
- **FR-009**: A library MUST NOT read or write workflow state itself. Naming a workflow read root or a script-only
  global (`variables`, `input`, `activities`, `workflow`, `args`, `workflowState`, `complete`, `getVariable`,
  `setVariable`), reaching the globals indirectly (`globalThis`, `eval`, `Function`), or calling a registered host
  function that is declared as reading variables is refused at startup (FR-013) with guidance to pass the value as an
  argument. A name the library declares itself (a parameter called `input`) is the library's own where JavaScript
  scopes it (a `var` in its function, a `let`, `const` or catch parameter in its block) and is not refused there.
  Calling any other registered host function is allowed. The check reads the library's text: it finds the names a
  library writes down, not a name it builds at run time.
- **FR-009a**: A library runs in strict mode, as every expression and script does. An assignment to a name nothing
  declares, directly or through a destructuring pattern, which strict mode rejects only when the statement runs, MUST
  be refused at startup with the name and the line.

**By reference, in the script's engine (decision 3)**

- **FR-010**: A library function MUST run in the engine of the evaluation that calls it. Arguments and results MUST
  be the caller's own values: no copy, no JSON conversion. A change a function makes to an argument is a change to the
  caller's object.
- **FR-011**: A library function MUST be subject to everything the calling expression or script is subject to: the
  capability profile, strict mode, the JSON-only default for values from the host, and the evaluation limits. A
  library gives a script no capability it does not already have.

**Names and startup refusals (decision 4)**

- **FR-012**: The full name of a library function MUST be unique among registered host functions and library
  functions. A namespace MUST NOT be a reserved root (spec 1223 FR-027). A library namespace MAY equal a namespace
  that registered host functions use, as long as no full name is taken twice.
- **FR-013**: Startup MUST fail, with a message naming the library entry and the cause, when: a full name is taken
  twice (naming the function and both sources); a library declares one function name twice, or a function whose
  name holds anything but letters, digits, `_` and `$` (the naming rule of every installed function); the namespace is missing,
  malformed or reserved; the entry has no source or two; the file is missing or unreadable; the text does not parse
  (with the position, and without the parser's own message, which quotes the text); the text is valid only as a whole
  script file (a first line that is a hashbang or an HTML-style comment); the top level holds a statement FR-005 does not allow; or FR-009 or
  FR-009a is broken.

**Runtime configuration and the record (decision 5)**

- **FR-014**: A library MUST NOT take part in a published definition, its executable or its hash. A step runs with
  the library the host has at the time it is evaluated.
- **FR-015**: Each library MUST have a hash of its text. When a step evaluates an expression or script that reads a
  library function from its namespace, the library's namespace and hash MUST be recorded with that step, on the
  step's execution record where its warnings and other run-time facts are kept, so a run shows which library a step
  ran with. The record is made when the function is read, so a step whose script fails afterwards still carries it. A failed
  input expression keeps no warning of any kind, so its record is dropped with them. A step
  that uses no library records nothing.
- **FR-016**: At startup the host MUST log each library entry: namespace, source (the path, or "inline" with the entry's position), hash and
  function names. The library's text MUST NOT be logged or recorded.

**Parsed once (decision 6)**

- **FR-017**: The parsed form of a library MUST be reused for every evaluation; a library MUST NOT be read or parsed
  again per evaluation. Because every evaluation has its own engine, the library's declarations are bound in each
  engine from the parsed form; FR-005 guarantees that this runs no statements of the library.

**Approved like any registered function (decision 2)**

- **FR-018**: There MUST be no separate list, switch or mode that approves library functions. Wherever the set of
  registered function names is consumed, the library functions are part of it: the reserved-name and shadowing
  diagnostics, the .NET-usage analysis (a library namespace is a known receiver), editor completions and hover in Studio's expression editor (through the existing tooling provider), and the Elsa 3
  converter (FR-021).

**Background execution (decision 7)**

- **FR-019**: This spec MUST NOT change background eligibility (ADR 0093, spec 1230). The default is safe by
  construction, without a declaration: a Run JavaScript step is not background-eligible whether or not it calls a
  library function, and the input expressions of a background step are evaluated on the coordinator, so no library
  function runs on a worker.
- **FR-020**: This spec adds no "may run in the background" declaration for a library function, because nothing would
  act on it. Any later change that lets scripts run on a worker MUST come with an explicit opt-in declaration per
  library function, with not eligible as the default.

**Elsa 3 conversion and guidance (decision 8)**

- **FR-021**: The Elsa 3 converter MUST treat a library function exactly as a registered host function with the same
  full name: a direct call of the bare name converts to the full name. A bare name that more than one configured
  library, or a library and a registered host function, carries MUST be refused with guidance naming the candidates,
  never resolved by picking one. The unmatchable-name rules apply unchanged.
- **FR-022**: `ELS3-JS-HOST-FUNCTION-MISSING` MUST NOT be reported for a call that matches a library function.
- **FR-023**: The guidance of `ELS3-JS-HOST-FUNCTION-MISSING` for an undeclared call MUST also say: when the function
  came from a script the Elsa 3 host injected into the engine, put that script in a JavaScript library of the Elsa 4
  host under a namespace the operator chooses, as function declarations only; the converter then rewrites the call. The code and its place in the migration code table
  stay as they are.
- **FR-024**: The converter MUST get the library function names from the same composed configuration as the runtime,
  so a library configured on the migration host serves the conversion and the migration CLI's report.
- **FR-025**: Publish has no check that refuses a call to an unknown function, and this spec adds none. The publish
  and design-time analyses that use registered function names include the library functions (FR-018).

**Documentation**

- **FR-026**: The JavaScript feature's extension-point catalog, which said the binding surface has no library
  injectors, MUST describe the library; the Elsa 3 mapping documentation MUST describe the route of FR-023.

### Key Entities

- **Library entry**: a namespace plus a source (path or inline text), given in the JavaScript engine feature's
  settings.
- **Library**: the parsed text of one entry, its hash, and its function names.
- **Library function**: a top-level function declaration of a library, addressed as `<namespace>.<name>`.
- **Library record**: namespace and hash, recorded with a step that used the library.

## Dependencies & agreed decisions

- **ADR 0045 §5 D-5**: installed functions follow one naming rule (namespace prefix, duplicate refused at startup),
  applied to library functions by FR-006 and FR-012. Its JSON boundary covers functions implemented in .NET; a
  library function is JavaScript in the script's engine (FR-010).
- **ADR 0083**: the capability profile is unchanged; a library function can do only what the calling script may do
  (FR-011).
- **ADR 0038**: a library is outside the executable hash (FR-014), as registered .NET host functions are; FR-015
  adds the record.
- **ADR 0089**: publish pins a script's variable reads by parsing the script, which is why a library does not read
  workflow state itself (FR-009).
- **ADR 0093 / spec 1230**: background eligibility, unchanged (FR-019).
- **Spec 1223**: the registered-function declaration, the reserved names and the shadowing diagnostics that library
  functions join (FR-018).
- **Specs 1236 and 1237**: the migration host and CLI compose the runtime's configuration (FR-024).
- **Spec 247 and the Elsa 3 mapping**: the converter's rewrite of a bare call to a registered function's full name,
  reused by FR-021.

## Out of scope

- Authoring, versioning or publishing a library in Studio (decision 1).
- Converting an Elsa 3 library text to Elsa 4 JavaScript.
- Reloading a library without restarting the shell.
- Top-level state in a library (`var`, `const`, `let`, classes); a library holds functions only.
- A publish check that refuses calls to unknown functions.
- A background declaration for library functions (FR-020).
- Changes to how registered .NET host functions pass arguments.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A function kept once in host configuration is callable from an input expression and from a Run
  JavaScript step with no change to any workflow definition other than the call itself.
- **SC-002**: A library function that pushes into its argument leaves the pushed item in the caller's object, in an
  expression and in a script.
- **SC-003**: Every refusal case of FR-013 stops startup with a message that names the library entry and the cause;
  none surfaces first as a failing step.
- **SC-004**: An Elsa 3 script that calls a function present in the configured library converts with no
  `ELS3-JS-HOST-FUNCTION-MISSING` finding; without the library, the finding's guidance names the library route.
- **SC-005**: Two runs of one published definition under two different libraries show two different hashes on the
  steps that used the library.
- **SC-006**: No test or configuration can make a library function run on a background worker.
- **SC-007**: With a library configured, evaluating a script that does not use it costs no additional read or parse
  of the library.

## Assumptions

- The JavaScript engine feature's settings (the `JavaScriptJintEngine` shell feature) are where an operator
  configures the engine; the library entries join them.
- The migration host and CLI compose the same shell configuration as the runtime host (specs 1236 and 1237), so the
  converter sees the same library.
- Scripts and input expressions are evaluated in strict mode; a library is too (FR-009a).
- An Elsa 3 host evaluated its injected script in a new engine per evaluation, so no state carried over between
  evaluations there either.
- The hash is SHA-256 over the library's text.
