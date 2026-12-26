---
status: accepted
date: 2026-12-24
decision_context: Structure review of the whole repository, decided by Sipke Schoorstra
amends: ADR 0068 (one API assembly per domain)
---

# Modules use vertical slices and the engine uses ports and adapters

## Context

A .NET developer who is new to Elsa should be able to find, change and test one behaviour without understanding the
rest. The code does not allow that today.

- **Between projects** the layering is clean. No `.Core` references an implementation, and tests enforce it.
- **Inside projects** there is no shared pattern. Most use folders by kind of type: `Models`, `Services`, `Contracts`.
  Changing how a secret is rotated means reading five files in three projects.
- **At the top** `essentials` and `extensions` say which code is optional, not what it does. The engine is spread over
  `ActorFoundation` and twelve folders under `Workflows/Runtime`. Identity, Tasks, Attention and Dashboard are split
  between the two trees.

## Decision

### Four top-level code folders

```text
foundation/<Name>/{src,tests}        libraries every other part may use
engine/{src,tests}                   the workflow engine
modules/<Name>/{src,studio,tests}    everything built on the engine, authoring and publishing included
hosts/                               runnable applications
```

A folder references only itself and the folders above it in this list. `studio/` keeps the Studio shell and shared UI.
A module keeps its backend, its Studio UI and its tests together, as `extensions/<Name>` already does.

### Vertical slices inside a module

- `Elsa.X` holds the features, endpoints and logic. It has one folder per capability and below that one per operation:
  `Management/Rotate/RotateSecretEndpoint.cs` next to `RotateSecret.cs`.
- `Elsa.X.Core` exists only when something outside the module uses it. It holds only what those users need.
- `Elsa.X.Persistence.EntityFrameworkCore` holds all EF code of the module.
- A further project needs a reason: a heavy or optional dependency, or a separate deployment.
- An operation used only over HTTP lives entirely in its slice. An operation another module calls also has a method on
  the `.Core` contract.
- A slice does not use another slice. Code that two slices need moves one level up, into a class named after what it does.
- No folder is named after a kind of type (`Models`, `Services`, `Contracts`, `Helpers`, `Extensions`, `Requests`,
  `Endpoints`). The namespace equals the folder.

### Ports and adapters for the engine

The engine gets no slices. Start, resume, cancel and time out change the same state under the same rules, and a slice
per operation would copy those rules. It has folders by concern (inbox, turns, waits, timers, jobs, journal), an
execution model that does no I/O, and stores behind one contract ([ADR 0102](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md)).
Its HTTP API stays a separate project, so a worker can run the engine without ASP.NET Core.

## How it is applied

1. Unused types go first, so nobody restructures dead code.
2. Secrets moves first and is the example to copy.
3. Other modules follow one at a time, without a freeze. A module that has not moved keeps the old layout until its turn.
4. The top-level folders, the engine, activities and publishing move in one short code freeze.
5. Moving code and changing behaviour are separate pull requests. No forwarding types or old namespaces are kept.

`tools/ci/module_layout.py` enforces the rules. It compares a pull request with its base and reports only what the change
adds. The folder, namespace and slice rules start to apply to a module once it has no folder named after a kind of type,
so there is no list of exceptions to keep. `Elsa.Architecture.Boundaries.Tests` checks what each top-level folder references.

## Alternatives considered

- **Keep the layers and regroup folders by concept.** Smaller, but an operation still spans three projects.
- **Vertical slices everywhere.** Wrong for the engine, for the reason above.
- **One project per module, always.** Then a module that only needs another module's contract also loads its
  implementation and its dependencies.
- **Leave `essentials` and `extensions` in place.** Cheaper, but the top of the repository would still not show the
  architecture, and no reference rule could be attached to it.

## Consequences

- About 30 projects, and the package ids that go with them, disappear: most `*.Api` and `*.Persistence.Core` projects,
  the `*.Tooling` projects, and `.Core` projects nobody else uses. Shell feature names do not change.
- A module that contains endpoints depends on ASP.NET Core.
- ADR 0068 already gave up unloading for first-party REST modules. A module that merges its API drops the tests that
  still prove it.
- Moving a file breaks open pull requests that touch it, which is why the large move waits for a freeze.
- Framework constitution §2.1, §2.2 and §2.20 change with this decision.
