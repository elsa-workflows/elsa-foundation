---
status: accepted
date: 2026-12-24
decision_context: Structure review of the whole repository, decided by Sipke Schoorstra
amends: ADR 0068 (one API assembly per domain)
---

# Modules use vertical slices and the engine uses ports and adapters

> [Proposed amendment in ADR 0106](0106-backend-capabilities-work-without-an-http-host.md). The accepted decision remains in force until the amendment is agreed and lands.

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
A module keeps its backend, Studio integration and tests under the same module directory. Studio code stays out of backend assemblies.

### Vertical slices inside a module

Follow the same capability name from the embedded operation to its optional HTTP entry point and
tests. [ADR 0106](0106-backend-capabilities-work-without-an-http-host.md) gives the rotation example.

- `Elsa.X.Core` holds the supported contracts, domain behavior, ordinary implementations and plain
  DI registrations. Keep a small capability flat. Add a subfolder when it improves navigation.
- `Elsa.X.Api` holds HTTP endpoints, wire types and transport concerns. Omit it for a module without HTTP.
- `Elsa.X` composes optional features using the same registrations. Keep EF code in the provider project.
- A separate contracts assembly needs an independent consumer or dependency reason. Keep the public
  surface focused on what callers, hosts and extension authors need.
- Keep shared policy with its owner. Use a supported service across capability boundaries.
  Never call another capability's endpoint or reach into its private implementation.
- Match namespaces to folders. A technical grouping inside a substantial capability is valid.
  A project-wide `Models`, `Services` or `Endpoints` directory spanning unrelated operations is not.

### Ports and adapters for the engine

The engine gets no slices. Start, resume, cancel and time out change the same state under the same rules, and a slice
per operation would copy those rules. It has folders by concern (inbox, turns, waits, timers, jobs, journal), an
execution model that does no I/O, and stores behind one contract ([ADR 0102](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md)).
Keep the HTTP API separate. Verify a published worker in a plain .NET environment before claiming
it runs without ASP.NET Core. Cover startup, persistence, restart, resume and shutdown.

## How it is applied

1. Remove dead paths after checking real consumers and distinct regression coverage.
2. Complete Secrets first. Verify embedded and HTTP use, replacement, denial, persistence failures,
   isolation, package dependencies and affected clients on integrated main.
3. After the reference passes, independent modules may move concurrently. Identify paths, public
   contracts, generated artifacts and affected consumers first. Serialize overlapping edits and
   changes to a contract on which another migration relies. Coordinate shared verification.
4. Preserve current owners and the announced windows for renames, consolidation and schema work.
   Keep the coordinated freeze for moves spanning the top-level folders, engine, activities and publishing.
   Changes to runtime or actor code require an explicit handoff from the existing owner.
5. Use separate pull requests for mechanical moves, deliberate behavior changes and data transitions.
   Update callers in the same change that breaks a contract. Avoid temporary forwarding layers.

The layout check must distinguish technical buckets at a project root from local groupings.
A legacy folder cannot exempt new code from namespace and dependency checks. Keep top-level
dependency tests. Review the entire backend against the agreed rules before release, including
unchanged files, and reconcile findings with their fixes or documented design reasons.

## Alternatives considered

- **Keep the layers and regroup folders by concept.** Smaller, but an operation still spans three projects.
- **Vertical slices everywhere.** Wrong for the engine, for the reason above.
- **One project per module, always.** Then a module that only needs another module's contract also loads its
  implementation and its dependencies.
- **Leave `essentials` and `extensions` in place.** Cheaper, but the top of the repository would still not show the
  architecture, and no reference rule could be attached to it.

## Consequences

- Package count follows consumer and dependency needs. Preserve existing feature identities.
- Consumers can install Core without the web stack. Verify the published dependency closure.
- HTTP route activation and assembly unloading are distinct. Retain the tests for each supported lifetime.
- A module in transition keeps its existing behavior until its migration is verified.
  Before the 4.0 release branch, complete the restructuring across Foundation, the engine, all modules,
  hosts, tests, tooling and samples. Verify affected Studio and other consumers against the integrated
  revision. Review the full tree, reconcile exceptions and requalify affected release artifacts.
  Existing release authority, schema controls and separately deferred work remain unchanged.
