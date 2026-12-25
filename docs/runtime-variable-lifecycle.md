# How variable reads and writes are judged

**Who this is for:** contributors working on the workflow engine, and authors who place activities in parallel.

A step that overwrites a change it did not see is reported, or, if the node asks for it, refused. The decision is
[ADR 0092](adr/0092-variable-reads-and-writes-share-one-versioned-lifecycle.md). The engine implements the commit
rule and the warning. It keeps no write history; a run that
[records values](adr/0100-a-run-records-the-values-of-its-steps-when-asked.md) keeps each change of a workflow variable.

## Words

| Word | Meaning |
|---|---|
| Version | A per-variable counter. Every write that changes the value adds one. A variable no step has written is at version 0. |
| Read set | The variables a step read, each with the version it saw. It is kept while the step waits. |
| Base | The version a write was built on: the read-set entry for that variable. A step that never read the variable writes *blind*. |
| Lost update | A write whose base is no longer the current version. |

## The commit rule

It applies to output captures, Set Variable and script writes.

| Case | What happens |
|---|---|
| Blind write | Applies. |
| Base is the current version | Applies. |
| Stale base, default mode | Applies (the last write wins) with the warning `variable.lost-update`, which names the variable, both versions and both writers. |
| Stale base, `Fault` mode, the value is what the step read | Applies. |
| Stale base, `Fault` mode, the value differs | The step faults with `variable.lost-update` and none of its writes apply. |

A write of a value equal to the current one keeps the version. The writer's own base moves to the version it wrote,
so a step never conflicts with itself. The warning shows on the activity execution.

A step that runs inline reads its inputs, runs and commits in one turn, so no other branch gets between its read
and its write: two parallel `count + 1` steps total `2`. A step that waits or runs in the background can meet a
stale base.

## Strict read-modify-write

Opt in where a lost update must never apply, such as a counter or a balance, with the node's `LostUpdateMode`
setting (`Fault`), set through the design API. The workflow designer does not offer it. Publishing pins the mode,
so a change takes effect on the next published version.

A retry of a faulted step keeps the inputs and the read set it was built on. A step that faulted on a lost update
therefore faults the same way again.

## How to avoid lost updates

- Sequence the branches that update the same variable, or let each branch write its own variable and combine them
  afterwards.
- Keep independent data in separate variables. Two branches that change different fields of one object both write
  the whole object, so the second is a lost update.

Draft validation warns about writes whose order the definition does not fix:
[variable write order](reference/variable-write-order.md).

## Script writes

A script is the only activity that changes variables while it runs
([ADR 0090](adr/0090-activities-change-variables-as-a-unit-of-work-committed-with-the-step.md)). A C# activity takes
values as inputs and hands its result to a capture.

- A read returns a copy: the committed value, or what this step already wrote.
- Writes are applied when the step completes, under the commit rule, before its captures, so a capture of the same
  variable wins. A step that faults or is cancelled saves nothing.
- A script sees the variables where it runs, nearest scope first. In a reusable activity's body it sees only the
  body's own, and it cannot write the workflow's outputs, correlation id or instance name.
- A loop's item and index are read-only.
- A script cannot run in the background (`VF-BG-001 (C9)`).

A `RunJavaScript` body reads and writes variables through `variables` and `getVariable`/`setVariable` (ADR 0090 decision 3).

| Form | What it is |
|---|---|
| `variables.total = v`, `variables['total'] = v`, `setVariable('total', v)` | A whole assignment of `total`. |
| `variables.total += v`, `variables.count++` | A read and a whole assignment. |
| `variables.order.status = 'Paid'`, `getVariable('order').lines.push(l)` | A member change of `order`: written as the stored value with that change, so the members the script did not touch keep their stored text (ADR 0090 C3). A change made without assigning the variable is still written, with the warning `VF-WRITE-001` (C2). |
| `variables[k] = v`, `setVariable(k, v)`, or `variables`, `getVariable`, `setVariable` used as a value (`const v = variables; v.total = 1`) | A computed or opaque write: the name resolves when the script runs, nearest scope first. |
| Dynamic code (`eval`, `Function`, indirect constructors), engine-global access (`globalThis`, `this`), or opaque computed/reflective access | Opaque body access: analysis conservatively keeps the runtime lookup and counts every visible variable as possibly written, including through aliases. |
| `setTotal(v)` | Not provided: there are no generated setters. |

To change a copy only, copy the value explicitly: `const draft = deepClone(variables.order)` is a deep copy that
shares nothing with the variable ([value adapters](reference/value-adapters.md#copying-a-value-deepclone)).
`{ ...variables.order }` is a shallow copy: nested objects and arrays are still the variable's.

- **Publish.** Every name a script writes literally must resolve to a declared, writable variable visible
  from the node. A refusal names the script position and the target: an undeclared name (`VF-WRITE-002`), or a loop's
  item or index, which is read-only (`VF-WRITE-004`). Draft validation reports the
  same, and warns about a computed or opaque write (`VF-WRITE-005`).
- **The may-write set.** Publish pins the variables a script may write as `runtime.mayWriteVariables`: each variable it
  writes literally, and each variable whose value it lets escape (into a local, an argument, a closure, or a method call
  on it, such as `push`), unless the variable is a scalar a script cannot change in place. An argument of a built-in
  function (`deepClone(variables.order)`) does not escape: the built-in gets a JSON copy. It does when the script
  declares its own function of that name or its source names `toJSON`, which making the copy runs. A loop's item or index is
  frozen, so it never counts. A computed or opaque write pins `runtime.mayWriteEveryVisibleVariable` instead. The
  concurrent-write warning and the overlap warning count these, and Studio shows the set in the node's properties
  (from the scoped-variable analysis). A
  script that is not a literal (bound to an expression) cannot be analyzed, so it counts as writing every visible
  variable. Destructuring (`[variables.a, variables.b] = …`), loop heads (`for (variables.k in o)`) and writes through a
  parenthesized value (`(variables.o || {}).x = 1`) count like plain assignments.
- **Run time.** An equal value writes nothing. A computed write to a name the script cannot see faults the step;
  nothing is created.
- **Transient variables.** The engine keeps none: a script that reads or writes one faults the step.
