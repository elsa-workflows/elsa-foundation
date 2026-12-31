# Activities Change Variables As A Unit Of Work Committed With The Step

Status: accepted (2026-11-16), as amended below (*Amendment*). Sipke Schoorstra, the decision holder, chose this
design in a brainstorming session on 2026-10-24, started from the review of spec 266. It overturns parts of an accepted ADR (0045 §4,
§5 and §6) and changes what spec 266 analyses, so it needed agreement with Joey Barten and Frans van Ek. The three
architects agreed the amended text; Joey Barten recorded the agreement as coordinator. Decision 3 was amended on
2026-11-17 (computed and opaque writes in scripts, from spec 1231 Q5), approved by Joey Barten as coordinator. C3's
precision sentence was clarified on 2026-11-20 to match ADR 0046 V9, decision unchanged: a loss is accepted only by the
host's precision policy, not per workflow.

Part of epic #3052. Implementing it needs an active program whose scope covers runtime value flow
([program-goal registry](../program-goals/README.md#registry)). It amends
[ADR 0045](0045-workflow-value-flow-uses-role-owned-bindings-and-immutable-invocation-records.md) §4, §5 and §6 and
[ADR 0089](0089-scripts-read-variables-by-name-and-publish-pins-them-as-declared-parameters.md) (reads and writes in
RunJavaScript), and partly reverses ADR 0045's supersession of ADR 0030's JavaScript write-back. Builds on
[ADR 0048](0048-container-output-captures-resolve-through-producer-visible-variable-frames.md) (scoped frames and
captures), [ADR 0028](0028-loop-body-runs-in-a-per-iteration-variable-scope.md) (read-only iteration entries) and
[ADR 0083](0083-javascript-binding-grammar-is-pinned-at-publish.md) (statement bodies).

## Context

Today a workflow variable is written by an output capture (ADR 0045 §4, issue #1004), by the Set, Merge and Reduce
intrinsics, and, outside workflow logic, by an operator alteration (`ModifyVariable`). ADR 0045 made that deliberate:
"Activity completion and expression evaluation do not silently write variables", "explicit `Set` nodes remain the
only normal variable-write mechanism", and stateful scripts "return typed results" that "can feed an explicit
`Set`". On `main` this holds:

- Ordinary activity code (`ActivityExecutionContext`) has no variable API. Only structural activities that carry the
  `IRuntimeScopedVariableReader` marker can read committed variables by name, and nothing can write them.
- RunJavaScript receives only `args` and cannot read or write workflow variables.
- The JavaScript engine (`IsolatedJintEngine`) is a closed JSON value world with no .NET interop.

The model made every write visible in the graph, which keeps replay, value-flow validation and spec 266's ordering
analysis exact. It also costs authors:

- A script or activity that updates several variables must return an object and add a capture or a `Set` per
  variable.
- Reading an object and changing one property, which is ordinary in C#, is impossible: there is nothing to change.
- Elsa 3's JavaScript `setVariable` and generated `set<Name>()` are refused by the converter (spec 247), and Elsa 3's
  C# `context.SetVariable` has no Elsa 4 equivalent.
- Module authors cannot hand a script a live .NET object, such as a service or a client, to call methods on.

Elsa's principle is to provide guardrails and diagnostics, not to restrict what the engineer builds (review of
spec 266, 2026-10-23). The question is how activities can change variables without losing what made the write model
safe: atomic commits, replay, and a graph that shows who writes what.

## Terms

- **Step**: one invocation attempt of one activity, from its invoke (or resume) to its next transition: complete,
  suspend, fault or cancel.
- **Variable session**: what a step holds for each variable it touches: the value it read (its *base*; a variable the
  step assigns without reading has none) and, unless the read was read-only, a *tracked* instance.
- **Committed value**: a value applied to the workflow instance's working state by a checkpoint commit, so later
  steps see it. When it becomes durable follows the persistence mode (ADR 0032).
- **May-write set**: the variables publish determines a step can change.

## Decision

### 1. Activities may change variables; input-binding expressions stay pure

RunJavaScript and C# activities may read and change workflow variables while they execute. Input-binding
expressions (the JavaScript or Liquid that computes an activity input) stay pure, exactly as ADR 0045 §5 says.

*Why.* A step's effects can commit together with the step, as captures already do. An input-binding expression can
be evaluated more than once: on replay, on each `While` pass (#977), in preflight or inspection. A write from an
expression would run a variable number of times. That is the hazard ADR 0045 §5 exists to prevent, and it does not
apply to a step.

### 2. A step is a unit of work over the variables it touches

The promise to authors, the same for scripts and C#: **change what you read, or assign what you did not read; the
change is saved when the step commits, and nothing is saved if the step faults or is cancelled.**

- A read returns the variable's committed value at the moment of the read, during the step's invoke or resume. It
  is never the step's pinned input snapshot, which can be older. This is the rule `IRuntimeScopedVariableReader`
  already follows.
- A read returns a tracked instance. Reading the same variable twice in one step returns the same instance, so
  aliasing behaves as it does in C#.
- Assigning a new value and mutating the tracked instance (`order.total = 1`, including through aliases and helper
  functions) are both changes.
- Later reads in the same step see the step's own changes (read-your-writes).
- A *read-only read* skips tracking, like EF Core's `AsNoTracking()`, for large values the step does not change.
- Loop items and indexes (ADR 0028) and withheld secret values are never tracked. In a script a loop item is frozen,
  so mutating it throws. In C# a read of a loop item returns an untracked copy whose changes are discarded, and `Set`
  on it throws. A withheld value is refused with `VF-ACT-010`, as `IRuntimeScopedVariableReader` refuses it.
- In C#, changes to the result of a read-only read are discarded, as with `AsNoTracking()`.

*Why.* This is what a .NET developer already expects from EF Core's `DbContext` and `SaveChanges`, so there is no new
rule to learn, and it gives "change now, apply at the right time" without partial writes. It is feasible because a
durable variable is serializable by definition (that is how it is stored), so "did it change?" is a comparison of
serialized forms, which is how EF Core's snapshot change tracking works. Reading committed values at invoke, not the
pinned input snapshot, keeps a step from building on a base another branch has already replaced.

### 3. RunJavaScript reads and writes variables by name, resolved at publish

This gives RunJavaScript a variable surface it does not have today. `variables.x`, `variables['x']` (a string
literal) and `getVariable('x')` read; assigning to them, `setVariable('x', v)` and mutating a read value write.
Compound forms (`variables.n += 1`, `variables.n++`) are a read and a write. The runtime does not provide generated
`set<Name>()`; the converter rewrites it to `variables.Name = v`, as ADR 0089 decision 6 does for `get<Name>()`.

At publish, the same parser and nearest-scope rule as ADR 0089 resolves every touched name to its declaring scope and
pins that target (scope and key). The value itself comes from the session at run time (decision 2), not from a
pinned parameter snapshot. Publish refuses:

- an undeclared literal name (decision 5);
- a transient variable, except in host-interop mode (decision 8);
- an assignment to, or a direct nested assignment into, a read-only target (a loop item or index).

The may-write set is every variable the script assigns, mutates, or lets escape into a local, a function argument or
a closure, because each of those can mutate it. Read-only targets are frozen, so their escapes are not writes.

**Computed and opaque writes (amended 2026-11-17).** A write whose target publish cannot name is allowed, not
refused: a computed name (`variables[k] = v`, `setVariable(k, v)`) and a write through `variables` or `setVariable`
used as a value (aliased, passed to a function, spread). It is treated as decision 4 treats a free-name C# activity:
- Publish marks the node as possibly writing **every visible variable**: its may-write set is all variables visible at
  that point, so the concurrent-write rule and inspection count it, and publication and Studio show the mark.
- At run time the name resolves to the nearest visible scope, as ADR 0089's fallback does for computed reads. The
  write is found by the same change-finding mechanism as every other script write (amendment C2) and commits with
  the step (decision 6) under ADR 0092.
- An undeclared name faults the step before its commit (decision 5); a transient variable faults the step, as a
  computed read of one does (ADR 0089); a read-only target is frozen, so the write throws.

A node with only literal writes keeps its exact may-write set; the conservative set applies only to a node that has a
computed or opaque write.

*Why.* Resolving at publish keeps one resolver for reads and writes, keeps "which nodes touch this variable?" exact
where the names are literal, and gives spec 266 a sound write set. Computed and opaque writes are not refused because
the may-write set only feeds diagnostics, and a conservative set keeps them sound: refusing would block a script that
runs correctly, which goes against the platform principle (guardrails and diagnostics, not restrictions), and would
refuse even the plain writes of a script that aliases `variables` only to read it. C# free names already get this
answer (decision 4). Counting escapes as possible writes is conservative: it can add concurrent-write
diagnostics for a script that only passes a variable to a helper (a refusal under ADR 0045 §4 today, a warning if
spec 266 lands), but it never misses a write.

### 4. C# activities use bound variable references by default and free names by opt-in

**Not in 4.0** (2026-12-25, decided by the project coordinator). C# activities have no variable access: they take values
as inputs and return results that a capture writes to a variable. There are no `VariableReference<T>` or
`ReadOnlyVariableReference<T>` inputs and no `[AccessesUndeclaredVariables]` marker; only activities with a script input
read and write by name. Elsa 3 conversion needs neither: `SetVariable` converts to the built-in Set step, and a
custom activity with a `Variable<T>` property is ported to a captured output. The text below is the deferred design.

- **Bound references (default).** An activity declares an input of type `VariableReference<T>` (read and write) or
  `ReadOnlyVariableReference<T>` (read only), which the workflow author binds in Studio as they bind a capture target.
  `context.Variables.Get<T>(target)` returns a tracked copy, or an untracked one for a read-only reference;
  `Set(target, value)` assigns, and throws on a read-only reference; `GetReadOnly<T>(target)` is the read-only read.
  The may-write set is every writable bound reference. Publish refuses a reference that is unbound, bound to an
  undeclared variable, or writable and bound to a read-only target.
- **Free names (opt-in).** `Get<T>("name")`, `GetReadOnly<T>("name")` and `Set("name", value)` work only on an
  activity type marked `[AccessesUndeclaredVariables]`, as by-name reads today work only for activities marked
  `IRuntimeScopedVariableReader`. The marker is part of the activity descriptor, so publish, Studio and inspection
  show it. Names resolve at run time to the nearest visible scope. On an unmarked activity a free-name call throws,
  which faults the step. The concurrent-write rule (`ValueFlow/ConcurrentWrite`: a refusal under ADR 0045 §4 today,
  spec 266's warning if it lands) must treat a marked activity as touching every visible variable, so today a marked
  activity cannot share a concurrent branch with a write of a visible variable.
- **Transient variables.** A transient variable is never tracked or saved: `Get` returns the live instance and `Set`
  replaces it in memory only. Neither is committed. A step that accesses one runs under ADR 0045's transient execution
  policy, as in decision 8, so publish refuses a transient reference on a background-placed or suspending activity,
  and a free-name transient access in such a step faults.

*Why.* Bound references keep the workflow author in control of what an activity reads and writes, and keep both sets
static, like captures; declaring the direction is what tells publish which references can be written. Free-name
reads hide the read set just as free-name writes hide the write set, and spec 266 and policy taint need both, so
reads and writes follow one rule. Free names serve Elsa 3 habits and generic module activities; the marker makes
the loss of static knowledge visible instead of hidden. *Rejected:* free names only (static analysis would be blind
to every C# access); bound references only (unlike Elsa 3, and too strict for generic module activities).

### 5. Undeclared variables are refused

A script that names an undeclared variable literally fails publication. A computed or opaque script write to an
undeclared name (decision 3) and a free-name C# access to an undeclared name fault the step before its commit. Nothing
is created implicitly.

*Why.* An Elsa 4 variable has a declared type, storage driver and policy. Elsa 3's `setVariable` created variables
on first write; an auto-created Elsa 4 variable would have none of these.

### 6. Changes apply in the step's checkpoint commit

When a step completes or suspends, each tracked variable is serialized with its storage driver and compared with the
serialized form of its base. Each changed variable becomes a whole-value write intent. An assigned variable always
becomes one, compared with its base when it has one so that a no-op assignment writes nothing. Intents apply in the same
checkpoint commit as the step's transition, outputs and captures, with the scoped frame resolution and assignment
validation that ADR 0048 asks `Set` and captures to share.

- **Fault and cancel.** A failed type check, an undeclared free name or a serialization error faults the step before
  its commit. A faulted or cancelled step saves nothing.
- **Retries.** A new attempt is a new step with a new session, so it reads committed values again.
- **Replay.** ADR 0045 §3 says "a committed invocation is not re-executed merely because downstream scheduling was
  interrupted". A coalesced burst that is re-driven after a crash re-runs only steps whose commit never became
  durable, and their intents were lost with that commit, so intents never apply twice.
- **Suspension.** Changes up to the suspension commit with it. The resumed step is a new step with a new session.
  Pending intents are not carried across a suspension.
- **Intents and captures on one variable.** Within one commit, intents apply first and captures last, so the capture
  wins. Publish warns when a step's may-write set and one of its own captures name the same variable.

*Why.* Applying intents with the step's own commit means there is no moment where the step has completed but its
changes are missing, or the reverse. A capture is an explicit edge the workflow author drew, so it states the
author's final intent for that variable and takes precedence over what the activity code decided. *Rejected:*
turning each intent into a `Set` scheduled after the step (a separate commit, so another branch can commit in between
and a write can fail after the step succeeded); a post-commit effect journal (eventually consistent, so the next
activity can read stale values).

### 7. Steps that commit outside their read's work item check read-then-write conflicts

An inline step reads and commits within one drain work item (its invoke or resume), and the drain applies one work
item at a time, so nothing else commits between its reads and its commit. A step that reads and commits in different
places, such as one placed on a background worker (`ActivityExecutionPlacement.Background`), can see other branches
commit in between. For such a step, a variable it read (tracked or read-only) and then changed is checked at commit:
if the variable's committed serialized value no longer equals the step's base, that is a conflict. The default is to
fault the step with a message naming the variable. An activity type may declare a different default
(`[VariableConflictPolicy(LastWins)]`), and the workflow author may override it per node. A background step's intents
and the bases of the variables it read travel in its persisted worker result, and the invoke work item that commits
that result applies them and runs the check.

A blind write (assigned without being read) is never a conflict. Every step write, read-then-write or blind, also
falls under the concurrent-write rule for all writes: ADR 0045 §4 refuses potentially concurrent writes at validation
today, so the check mainly guards writes validation cannot see, such as operator alterations. If spec 266 (#3286)
replaces that refusal with a warning and last-commit-wins, the check becomes the main guard for background
read-then-write.

*Why.* A stale read-modify-write (`count++` on two background branches) loses data silently, which is worse than an
undefined order. Comparing the variable's own value, not the frame revision, avoids false conflicts: the revision
counts every write to every variable in the frame, so a write to an unrelated workflow variable would fault the
step. Faulting is EF Core's default (`DbUpdateConcurrencyException`). Some activities, such as aggregators, tolerate
last-wins, so the choice is per activity. *Rejected:* re-running the step automatically, which is unsafe for
activities with external side effects; the frame revision as the token (frame-wide false conflicts).

### 8. Live .NET objects reach scripts only through opt-in host interop

By default RunJavaScript keeps today's closed JSON world. A host may switch on host-interop mode, which is off by
default. In that mode a RunJavaScript activity can read transient variables as live .NET objects and call their
methods. Such an activity carries a distinct host-interop mark in its descriptor, which publish and Studio show, and
runs under ADR 0045's transient execution policy: it "cannot suspend, migrate, or depend on durable retry". ADR 0089
decision 5's publish refusal of transient reads covers only input-binding expressions, and decision 3's refusal does
not apply to the script body of such an activity; its input-binding expressions stay pinned and still refuse
transient reads. This is the exception that decision 3's transient refusal names. Transient variables are never
tracked or saved: a live object is changed in place and nothing is committed.

*Why.* The closed world exists for good reasons: sandbox limits (timeout, memory, statements) do not bound a .NET
call; live objects do not survive suspension; and method calls have side effects the engine must know about.
Forbidding the case outright would restrict a legitimate need. Opt-in interop, with the activity marked for what it
is, tells the truth about the consequences instead. A dedicated mark is needed because `External`, the default
side-effect profile of every unmarked activity, does not distinguish it. *Rejected:* closed world only (restricts a
legitimate need); curated host functions only (useful later for portable functions, but they cannot call methods on
the author's own objects).

### 9. What does not change

Output captures, the Set, Merge and Reduce intrinsics, operator alterations, pure input bindings, and outputs as
typed results.

## Amendment: explicit writes instead of comparing serialized forms

This amendment keeps the ADR's goal and changes how a step's changes are found.

**Why.** Decision 2 rests on one premise (its *Why*): a durable variable is serializable, so "did it change?" is a
comparison of serialized forms. That premise mixes up two things. The stored form is JSON, but the form an activity
works with does not turn back into that same JSON. Probes on `main` (System.Text.Json with the options
`main` uses, and Jint 4.9.1 with `IsolatedJintEngine.CreateValue` copied line for line) give:

| Form a step holds | Read, then serialized again |
|---|---|
| Stored `JsonElement`, never rewritten | Identical: the only form that keeps its text |
| `JsonNode` | Same meaning; different text (escaping, whitespace) |
| C# class (typed `Get<T>`) | Loses data: unknown members dropped, defaults added, camelCase members not read, a `DateTime` with an offset turned into server time |
| Script value (Jint) | Loses data: every number becomes a double (`9007199254740993` becomes `9007199254740992`, `1.0` becomes `1`), integer-like keys move first, duplicate keys collapse |
| Value stored through EF | Re-escaped (`é` becomes `é`), so the stored text depends on which backend wrote it |

The rounded number is one case of a general rule: deserializing and serializing again does not give back the original
JSON. [ADR 0046](0046-output-binding-coercion-uses-pinned-value-representations.md) V6 lets an adapter lose detail on
purpose, and ADR 0091 decision 3 keeps stored data in
the notation it arrived in. Under decisions 2 and 6, two failures follow:
- **Nothing changed, but it is written.** Every read is tracked (decision 2), and the commit serializes the tracked
  instance (decision 6). A step that only read a value therefore writes it, and in a background step decision 7 can
  turn that into a false conflict. This cannot happen today, because nothing tracks reads: a test on `main` with
  `9007199254740993`, `12345678901234567890` and `1234567890.123456789012345` left the stored text and the frame
  revision unchanged.
- **One field changed, the others are corrupted.** The write is rebuilt from the adapter's object and replaces the
  whole value. In the probe, `o.name = 'b'` in a script also rounded `id` and turned `amount: 1.0` into `1`; in C#,
  `Name = "b"` dropped the unknown member `extra`.

A better comparison cures only the first failure. EF Core can rely on snapshots because it owns typed columns, compares
property by property with value comparers, and writes only what changed. Here the stored form is raw JSON that Elsa does
not own, and the write replaces the whole value.

**What `main` already does.** Writes are explicit: Set, Merge and Reduce, and output captures, each a whole-value write
with a frame revision. Reads are never tracked, so a spurious write cannot happen. Decisions 2 and 6 add implicit
change detection on top. It is needed for one feature only: changing a read object without assigning it
(`order.total = 1`, decision 2). Three other proposals already rule that out or make it unnecessary:
- the ADR 0089 amendment reads through a read-only accessor;
- ADR 0046 V9 keeps a script's changes on its own copy;
- decision 3 of this ADR already works out the may-write set at publish.

**The amendment.** The goal stays: a step is a unit of work, its changes commit with the step, and a fault or cancel
saves nothing (decisions 1, 6 and 9, and D-3). Conflict policy per node stays (decision 7). What changes:

- **C1. A read creates no write.** A read returns a value: in a script plain JavaScript values (ADR 0046 V9), in C# a
  copy. A variable a script only read writes nothing. Actual reads are
  still recorded in ADR 0092's read set, for protection and conflict checking; only tracking every read goes. Reading a variable again in the same step returns the step's current
  value, so read-your-writes stays. This replaces "A read returns a tracked instance", and every read becomes what
  decision 2 calls a read-only read.
- **C2. A write is explicit.** A step changes a variable by assigning it: `variables.x = v`, `setVariable('x', v)`,
  `context.Variables.Set(target, value)`. In a script, changing a member of a read value (`variables.order.total = 1`,
  `getVariable('o').x = 1`) is also an explicit write, and a whole assignment (`variables.order = …`) is told apart
  from a change to a member. Elsa 3's nested mutation therefore still converts inside RunJavaScript. In C#, changing a
  copy without `Set` is not a write.
  - **Behaviour, not mechanism.** This amendment requires the behaviour of C1–C4, not a particular way of finding a
    script's changes. The expected approach is copy, compare, patch (ADR 0046 V9): after the script, each variable it
    read is compared with a fresh conversion of its original JSON, JavaScript with JavaScript, and each changed path
    becomes part of the variable's intent. That is not the comparison this amendment rejects: both sides went through
    the same conversion, so a read never looks like a change. The implementing spec chooses the mechanism and
    validates it against these behaviours.
  - **Visibility,** which comes with write-through in scripts. Publication and inspection show which
    variables a script step writes; decision 3 already works out the may-write set. A warning is recorded when a script
    changes a read value without assigning it (`variables.order.total = 1` with no `variables.order = …`), so such a
    write is never unnoticed. A script that only wants a local copy copies explicitly (`{...variables.order}`), and the
    documentation says so.
- **C3. The write keeps what the step did not touch.** An intent is assembled as the base value plus the step's
  changes and applied as one whole-value intent, as decision 6 says. This is a change within one step, not the
  cross-branch field patch rejected under *Alternatives considered*. What is kept is data, not notation (ADR 0091
  decision 3): a variable the step did not change keeps its exact stored text. Once a value is changed and written
  back, its formatting (whitespace, property order, escape spellings) may change, in its untouched members too, while
  its data semantics are kept: property names and their casing, string contents, value types, array order, and a
  missing member versus `null`. A known loss of numeric precision is not formatting: a value that lost precision and
  reaches a write is refused unless the host's precision policy allows the loss; no workflow accepts it on its own
  (ADR 0046 V9).
  - **The array exception.** A changed array is written as a whole, so its untouched elements are rewritten from the
    script's values as well. When that would lose precision, the write is refused with ADR 0046's whole-array
    diagnostic, which names the array path, the elements that lost precision with their stored and written values,
    and the remedy of passing integers beyond 2^53 as strings.
  - **Replace or partial update** (reconciliation row 11b). Assigning a whole value (`variables.x = v`,
    `setVariable('x', v)`, C# `Set(target, value)`) replaces it: the step said what the value is. Changing a member
    in a script (`variables.order.total = 1`, C2) is a partial update: base plus that change. A whole-value
    write never loses members silently: when C# writes back a value read as a type that dropped members of the stored
    value (ADR 0046 V6's declared loss), a warning names the dropped members. A C# step that needs a partial update
    reads the value as JSON (`JsonNode`) instead of a narrower type.
  - **Dynamic values in C#.** `Get<T>` on a dynamic (`Any`) variable reads it as `JsonNode` by default, so it can be
    changed and written back without losing members (ADR 0046: `Any` is plain JSON). Reading it as a narrower C#
    class is an explicit choice whose loss is ADR 0046 V6's declared loss, with the write-back warning above.
    Conversion into user types uses scoped serializer options, not host-wide ones.
- **C4. A no-op assignment writes nothing.** Equality is equality of meaning in ADR 0091's canonical form, not of
  text, so notation, escaping and key order do not make a value different. **Conflict checking comes first**
  (reconciliation row 11c): a read-then-write is checked against its base version (C5) before C4 drops a no-op, so a
  write that only looks like a no-op because another branch already wrote the same value is still a lost update
  (ADR 0092 decision 2).
  - **Two equalities, on purpose.** C2 and C4 judge equality differently. An explicit whole assignment
    (`variables.x = v`, `setVariable('x', v)`, C# `Set`) is the author stating what the value is, so it is judged by
    C4's meaning in ADR 0091's canonical form: assigning `…992` over a stored `…993` is a write. A member change in a
    script is inferred from what the script did with what it read, so it is judged JavaScript against JavaScript: a
    value that looks equal to the one read (`…992` over a stored `…993`) is unchanged, and writing it as a string
    forces the write. Without this difference the same intent would be dropped in one form and written in the other.
- **C5. Read-then-write conflicts follow ADR 0092.** Decision 7 no longer compares serialized values and no longer
  faults by default. A step write is a write under ADR 0092 like any other:
  - its base is the variable version the step read, recorded in ADR 0092's read set;
  - a write on a stale base is a lost update: by default it applies (last write wins) with a lost-update warning;
  - `[VariableConflictPolicy]` becomes ADR 0092's per-node mode, with `Fault` as the opt-in for strict
    read-modify-write, declared by an activity type or set per node by an engineer through the design API (ADR 0092
    decision 6);
  - the digest, which lets 0 → 1 → 0 count as unchanged, compares meaning in ADR 0091's canonical form and is used
    only under `Fault`;
  - the rule is the same for inline and background steps.

**A-3: writes are a general capability** (analysis A-3).
- **Pure input expressions are the recommended path,** and input-binding expressions never write (decision 1).
- **Transactional writes from script and C# activity bodies are a general capability,** for native and imported
  workflows alike. They are not an Elsa 3 compatibility mode.
- **What a step may change** is engine-owned state: variables, workflow outputs, correlation ID, instance name and
  outcome selection. The changes commit atomically with the successful evaluation; a fault or cancellation discards
  them. External effects are outside this rollback (D-2).
- **Each evaluation is its own transaction:** an invoke, a resume, or a structural child notification. A later fault
  does not discard earlier committed evaluations or child work.
- **Order within one commit:** step writes first, output captures last, so a capture wins on overlap. Diagnostics and
  inspection show the overlap.
- **Correlation:** changing a workflow's correlation never silently rebinds existing bookmarks. Existing waits keep the
  correlation they captured; later waits use their own.

This answers A-3's question: writing from scripts is a general capability, not compatibility only. D-3 then reads
"an output capture wins over a step write".

**What it changes in this ADR.**
- Decision 2: C1 and C2 replace "A read returns a tracked instance" and the mutation rule. The comparison of serialized
  forms in its *Why* goes.
- Decision 4: `Get<T>` returns a copy and `Set` is the write; `GetReadOnly<T>` is no longer a separate read. A
  dynamic value is read as `JsonNode` by default (C3).
- Decision 6: intents come from explicit writes (C2), assembled by C3; C4 replaces "compared with its base". The
  comparison of serialized forms goes entirely.
- Decision 7: C5. Its default (fault) and its value comparison go; ADR 0092's version check and default apply.
- Decision 8: host-interop mode is the separately named, host-selected profile for script activities of the ADR 0046
  amendment (V10); input-binding expressions never get it.
- *Alternatives considered*: "Values: variables are immutable values, changed only by assigning" was rejected because
  C# authors expect to mutate what they read. This amendment adopts it for C# and keeps member mutation in scripts
  (C2).
- *Consequences*, cost: no serialization of read variables at commit; only written variables are serialized.
- Open question 1 (a script read-only read) is gone: every read is read-only.

**What it touches elsewhere.**
- **ADR 0046 amendment, V9:** scripts get plain JavaScript values; their changes leave the script only as explicit
  writes (C2), found by the mechanism the implementing spec chooses, copy, compare, patch being the expected one. Its
  precision rules and whole-array diagnostic apply to C3.
- **ADR 0089 amendment, A3:** the recorded reads are what C5 checks against.
- **ADR 0091:** decision 3 rules out comparing stored text; its canonical form gives the equality of C4 and
  the digest of C5.
- **ADR 0092:** replaces decision 7's comparison and default (C5); a step that only read a variable produces no write.
- **Decision D-3** says "an output capture wins over a tracked write". Under this amendment that becomes
  a "step write"; the transaction model does not need tracking.

## Consequences

- **ADR 0045.**
  - §5 keeps input-binding purity. Its "Stateful scripts … return typed results" stays true; a script may now also
    change variables. Its supersession of ADR 0030's "JavaScript variable write-back" is partly reversed for
    RunJavaScript only, now as a declared write form committed with the step rather than ambient write-back.
  - §4's "activity completion … do[es] not silently write variables" and §6's "explicit `Set` nodes remain the only
    normal variable-write mechanism" are superseded: a step's changes are a third write form beside captures and
    `Set`. They are declared, not silent: the may-write set is published, and a marked free-name activity is shown as
    touching every variable.
  - §6's "does not publish successful values or outcomes through mutable execution-context `Set` methods" still holds
    for outputs and outcomes. `context.Variables.Set` is the one sanctioned exception for variables: it records an
    intent, and the transition still returns its typed result. `context.Variables` is not a service locator.
  - §4's concurrent-write rule applies to step writes as to every other write (decision 7).
  - §3's retries and resumptions "retain … the same input snapshot" and §4's "Reads occur when the consumer
    invocation materializes its inputs" still hold for inputs. A step's variable reads are a separate channel, read
    at invoke from committed values, so a retry can see different variable values than its first attempt.
- **ADR 0089.** Its "scripts do not write variables" and its open question on writes would be superseded. Its read
  model, decisions 4 and 5 included, covers input-binding expressions; RunJavaScript gets the session reads of
  decision 2 instead of pinned parameter snapshots, and decision 3's own transient refusal, with the host-interop
  exception of decision 8.
- **Spec 095.** Its expression-and-import contract says stateful scripts "use a separate graph-visible `Set` intrinsic
  when a variable must change". That stays true for input bindings and becomes optional for activities.
- **Concurrent-write rule and spec 266 (#3286).** `ValueFlow/ConcurrentWrite` (a refusal today, spec 266's warning if
  it lands) must add step writers through the may-write set and treat a marked free-name activity, and a script with a
  computed or opaque write (decision 3), as touching every visible variable. Its rationale becomes precise: static
  analysis sees every write except those of marked free-name activities and of such scripts, which it counts
  conservatively. Decision 7 uses per-variable versions (C5), not the frame revision, so spec
  266's ADR 0048 §4 amendment does not conflict with it.
- **Converter (spec 247 follow-up).** Inside RunJavaScript, Elsa 3 `setVariable`, generated `set<Name>()` and
  mutation of a read value (`getVariable('o').x = 1`) become convertible. In expressions they stay refused. A
  computed `setVariable` name converts to `variables[k] = v`, a computed write (decision 3): a declared name is
  written, and an undeclared name faults the step.
- **Inspection.** Each commit records which variables a step changed, which is the data #3290 (variable write
  history and the winning write) needs.
- **Cost.** One serialization per tracked variable per commit, and one more comparison per conflict-checked variable.
  Read-only reads avoid the first. The implementation spec measures it against a large payload.

## Alternatives considered

**Keep the current model (captures and `Set` only).** Exact and simple, but it keeps the costs listed in Context.
Rejected as the only path; it stays the right choice for most activities.

**Values: variables are immutable values, changed only by assigning.** Cheaper than tracking, and scripts would get
a clear error on mutation. Rejected because C# authors expect to mutate what they read, and a rule they must learn
is a source of confusion.

**Refuse computed and opaque writes in scripts (decision 3 as first written).** Keeps every may-write set exact.
Rejected on 2026-11-17: the set only feeds diagnostics, a conservative set keeps them sound, and the refusal blocked
scripts that run correctly, including the plain writes of a script that aliases `variables` only to read it.

**Live store, as in Elsa 3.** Variables are shared live objects, written immediately. Impossible with durable,
distributed execution: the next step may run on another node from the serialized value.

**Field-level JSON patches instead of whole-value intents.** Would let two branches change different fields of one
variable. Rejected for now: array patches by index land in the wrong place after another branch changed the array.

## Required evidence for the implementing spec

- A faulted or cancelled step saves nothing; a retry reads committed values again; a re-driven burst never applies
  an intent twice.
- A step reads committed values at invoke, not its pinned input snapshot.
- Read-your-writes in scripts and C#, including nested mutation through an alias.
- An unchanged value writes nothing; a changed nested field writes the whole value; a read-only read never writes.
- Publish refuses undeclared literal targets, literal writes to read-only targets, and unbound references, and the
  may-write set feeds the concurrent-write rule. A computed or opaque script write publishes with the node marked as
  possibly writing every visible variable, resolves at run time, and faults the step on an undeclared or transient
  name.
- A background read-then-write conflict faults by default; a write to an unrelated variable in the same frame is not
  a conflict; the type default and the node override work; blind writes follow the concurrent-write rule.
- A background step's intents and read bases are persisted with its worker result and applied, with the check, by
  the invoke work item that commits it.
- Intents apply before captures; the capture wins; publish warns when a may-write set and a capture overlap.
- A free-name call on an unmarked activity faults; the marker appears in the descriptor; a free-name access to an
  undeclared variable faults the step.
- A script mutating a loop item throws; C# `Set` on a loop item or a read-only reference throws; publish refuses a
  writable reference bound to a read-only target; a withheld value is refused with `VF-ACT-010`.
- A C# read of a transient variable returns the live instance, and nothing about it is committed; publish refuses a
  transient reference on a background-placed or suspending activity.
- Host interop is off by default; when on, the activity carries the host-interop mark, cannot suspend, and is not
  retried durably. ADR 0045's transient execution policy has no implementation yet, so the spec builds it.
- Elsa 3 `setVariable`, `set<Name>()` and nested mutation convert inside RunJavaScript and stay refused in
  expressions.
- Serialization cost is measured against a large payload.
- Under the amendment (reconciliation row 11d): the chosen mechanism finds nested changes, including through an
  alias; a variable the step did not change keeps its exact stored text; a changed value keeps the data semantics of
  its untouched members; a lost digit that reaches a write is refused unless the host's precision policy
  allows it, and a changed array that would lose precision is refused with the whole-array diagnostic; an explicit
  whole assignment of `…992` over `…993` writes, while an equal-looking member change does not; publication lists each
  script step's written variables; a change without assignment is warned about; a narrower C# type written back warns
  about the members it drops; a conflicted write that would be a no-op is still reported as a lost update.

## Open questions

1. **Script read-only read.** The JavaScript form of `GetReadOnly` (for example `readVariable('x')`).
2. **Studio.** Whether nodes show their may-write set, and how a marked free-name activity is flagged.
3. **Interop scope.** Whether host-interop mode is switched per host or per workflow, and whether it needs per-type
   allow-lists.
4. **Assigning a transient variable.** Whether a host-interop script may assign a new live object to a transient
   variable (in memory only), or only use the one it was given.
5. **Liquid.** Liquid templates stay read-only; whether Liquid needs any write form is out of scope.
6. **Structural activities.** A structural activity's evaluations (invoke, child completion or fault, resume) can
   defer and complete in a later work item, after its children commit, so "a step reads and commits in one work
   item" does not hold for it. Recommended answer: each structural evaluation is its own step and commits its intents
   with that evaluation's checkpoint, whatever its continuation. The alternative is to keep `context.Variables` from
   structural activities, which already read through `IRuntimeScopedVariableReader`.
7. **Background reads.** A background worker builds its context from the admission request, which carries the input
   snapshot only, and a worker on another node sees only durable state, which under the default `Balanced`
   persistence mode can lag the working state. Recommended answer: the worker reads the last durable value; decision
   7's check covers read-then-write, and a background read-only read may be stale, which the ADR states. The
   alternatives are to snapshot the bases at admission or to require a flush before admission.
