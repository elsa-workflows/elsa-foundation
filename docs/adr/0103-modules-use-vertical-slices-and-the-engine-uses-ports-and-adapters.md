---
status: accepted
date: 2026-12-24
decision_context: Structure review of the whole repository, decided by Sipke Schoorstra
amends: ADR 0068 (one API assembly per domain)
---

# Modules use vertical slices and the engine uses ports and adapters

> Amended by [ADR 0106](0106-backend-capabilities-work-without-an-http-host.md).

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

Group code by concern where operations advance the same state machine. Follow the
[ownership split between Actor Foundation and the Workflow Engine](0105-actor-foundation-is-independent-of-the-workflow-engine.md#the-engine-depends-on-actors).
Actor Foundation owns fencing, inbox delivery, timers, jobs and journal order. The Workflow Engine
owns workflow state transitions, waits and playback. Keep each shared rule with its owner across
start, resume, cancel and timeout. Keep the execution model free of I/O. Group the corresponding
storage adapters by provider behind [one contract](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md).
Every area, including these internals, is in scope for naming, readability, dependency, duplication and test review.

Apply that distinction within `engine/src/Runtime`.

| Area | Organize and verify |
|---|---|
| Core | Bring each capability's contracts, models and behavior together. Give genuinely shared execution contracts one owner. |
| Publications | Group by publication capability. Preserve executable identity, hashes and replay. |
| Persistence | Group by the capability being stored within its provider boundary. Coordinate the worker, store and commit handoffs first. Preserve transactions, fences and recovery. |
| Graph | Keep graph state and continuation machinery together by execution concern. Preserve ordering, waits and replay. |
| StandaloneTriggers | Group by trigger capability. Preserve delivery identity, retries, deduplication and recovery. |
| Inspection | Apply ordinary capability conventions and keep reads independent of HTTP. |

Apply ordinary capability conventions to other independent behavior, including host and serving adapters.
Do not duplicate a shared transition to make folders symmetrical. Require focused regression, simulation
and performance evidence for changes to ordering, ownership, scheduling, replay, recovery or atomicity.
Follow the [kernel async rules](../contributing/backend-conventions.md#keep-asynchronous-behavior-predictable).

Keep the HTTP API separate. Verify a published worker in a plain .NET environment before claiming
it runs without ASP.NET Core. Cover startup, persistence, restart, resume and shutdown.

## How it is applied

1. Remove dead paths after checking real consumers and distinct regression coverage.
2. Keep ASP.NET authorization requirements in the Identity web integration. Verify Identity Core
   without ASP.NET Core and integrate the architecture and stored-data checks before completing Secrets
   as the first production reference. On integrated main, verify embedded and HTTP use, replacement,
   denial, persistence failures, isolation, package dependencies and affected clients.
3. After the reference passes, independent modules may move concurrently. Identify paths, public
   contracts, generated artifacts and affected consumers first. Serialize overlapping edits and
   changes to a contract on which another migration relies. Coordinate shared verification.
4. Preserve current owners and the announced windows for renames, consolidation and schema work.
   Changes to runtime or actor code require an explicit handoff from the existing owner.
5. Use separate pull requests for mechanical moves, deliberate behavior changes and data transitions.
   A move or rename that changes stored content is a data transition. For example, a secret property
   can supply a stored JSON key and a namespace can supply a CLR type alias. Compare persisted JSON
   keys and enum values, type aliases, activity identifiers, executable hashes and the class names
   of compiled workflow nodes and bindings saved with a run. A clean schema check alone proves
   none of these. Keep stable names explicit or review the transition with the affected fixtures
   and migration, upcast or pre-stable regeneration evidence. Follow
   [Changing what is stored](../serialization.md#changing-what-is-stored) for the comparison and
   the change note required by CI. Follow the [4.0 schema policy](../../tools/ef/README.md#schema-changes-for-40).
   [On 31 December 2026](https://github.com/elsa-workflows/elsa-foundation/issues/2559#issuecomment-8266540141) the release owner
   authorized justified, independently reviewed schema improvements without individual sign-off until the first
   supported database or release candidate, whichever comes first.
   Update callers together with any deliberate contract break. Avoid temporary forwarding layers.

The layout check must distinguish technical buckets at a project root from local groupings.
A legacy folder cannot exempt new code from namespace and dependency checks. Keep top-level
dependency tests. Review the entire backend against the agreed rules before release, including
unchanged files, and reconcile findings with their fixes or documented design reasons.

## Alternatives considered

- **Keep the layers and regroup folders by concept.** Smaller, but an operation still spans three projects.
- **A slice per execution command.** This would duplicate shared transitions and make atomicity harder to verify.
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
