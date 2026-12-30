---
status: accepted
date: 2026-12-29
amends: ADR 0103 (module layout and rollout), ADR 0095 (Decisions packaging), ADR 0068 (HTTP adapters), ADR 0080 (D3 and D5), framework and Elsa constitutions
---

# Backend capabilities work without an HTTP host

Status: accepted (29 December 2026)

## Context

A developer rotating a secret can use HTTP or call a service from an embedded application.
Both callers expect the same permission check, tenant boundary, version check and safe result.
Today the endpoint and manager each invoke the rotation operation. A check on the endpoint alone
does not protect a direct caller. Moving the operation to Core collides with the current rule
against behavioral implementations there.

A different case is compiling a decision table supplied by the caller. The compiler needs neither
a principal nor a web host. A third case is a workflow turn. Several operations advance the same
state machine and must commit together. One project layout cannot usefully describe all three.

## Decision

### Find an operation by what it does

Keep the four top-level areas and the execution boundary in
[ADR 0103](0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md).
Within a module, follow the capability name across projects. A developer looking for rotation
might find these paths under the Secrets module.

```text
src/Core/Management/RotateSecretRequest.cs
src/Core/Management/ISecretAdministration.cs
src/Core/Management/SecretAdministration.cs
src/Api/Management/RotateSecretEndpoint.cs
src/Elsa.Secrets/SecretsFeature.cs
tests/Tests/Management/SecretRotationTests.cs
```

These illustrate responsibilities. Keep a small capability flat. Add a folder for a substantial
operation or, inside a larger capability, a group such as `Management/Models`. No project-wide
technical buckets. Prefer a cohesive service over a forwarding class per method. Extract a complex
operation when that helps a reader follow it. Sharing a policy inside a capability is preferable to
copying it into sibling operations. Another capability uses the owning service's supported contract.

### Compose a module without its HTTP API

Core owns domain behavior, contracts, ordinary defaults and explicit service registration.
A consumer can use Core with plain dependency injection. Core has no dependency, including through
a helper or package, on ASP.NET Core, EF Core or CShells. An intrinsic dependency on another Core is
valid. Split contracts only for a demonstrated independent consumer or dependency boundary.
Keep provider dependencies in provider projects. Keep transport binding, wire models, security
metadata and response translation in the optional Api project. A module without HTTP needs no Api project.

For example, the default decision compiler and evaluator work through plain DI in Decisions Core
([ADR 0095](0095-decisions-owns-business-decision-semantics.md#packaging-and-authority)).
Keep parsing and evaluation independent of publishing and protected asset access.

CShells features call the same registration code. Preserve the feature names used by recipes and hosts. An optional integration may take
`CShells.Abstractions`. Split features for independent activation or dependency needs.
Register ordinary services explicitly and constrain conventional discovery to the intended assemblies.
When offering configuration, use `Use…` for one selection, `Add…` for contributions and `Configure…`
for options. A default yields to an explicit selection. Reject competing explicit selections
independently of registration order, including a conflict between shell and plain DI registration.
Use a scoped lifetime by default. Give shared state an explicit owner, lifetime and isolation policy.

Apply defaults, application configuration, explicit code and permitted shell overrides in that order.
Validate configuration early. A shell cannot relax a host restriction. A background operation
creates a scope with trusted tenant and caller context and observes its own shutdown policy.
An ordinary service never reads an HTTP context or invents a privileged caller.

### Protect the application service

A protected service has an explicitly declared partial consumer interface and an implementation
contract. A generated decorator enforces the declared policy on an ordinary method call.
Each operation declares its permission or intentional anonymous access. Missing or contradictory
declarations are build errors. Resource-dependent decisions stay in readable policy code.
A generated wrapper, a partial keyword or a naming convention alone cannot justify an interface.

- Resolve the protected contract through DI. Replace the implementation behind the decorator.
  A replacement cannot remove the check. Other modules use the same protected contract unless
  a specific integration contract has a documented purpose and authority boundary.
- Keep independently useful pure logic and provider mechanisms free of caller identity.
  Enforce tenant and storage invariants even when no HTTP request exists. Do not expose a parallel
  unprotected service for the same protected action.
- A normal call distinguishes missing authentication from denial through shared exceptions. The API translates both centrally.
  The generated `Can` member is advisory. A subsequent call authorizes again. An opt-in `Try`
  operation authorizes once and invokes the implementation at most once, only on success.
  Its result distinguishes authorization outcomes and carries the ordinary successful value.
  It never converts cancellation, domain errors or infrastructure failures into denials.
- Every endpoint retains [ADR 0068](0068-first-party-rest-apis-use-aspnet-core-minimal-apis.md)
  ownership and security metadata. Link it to the application operation where that is useful.
  A simple endpoint may delegate directly. Both paths use one policy definition. No permission
  claim supplied by a caller or HTTP result substitutes for service enforcement.

### Separate representation from behavior

Bind only writable fields. Distinguish omission from explicit null when the operation does.
Validate transport shape at entry, business rules in Core and invariants in the domain.
Validation frameworks are optional. Use natural return types, nullable lookups and specific
outcomes where appropriate. Preserve domain exceptions and existing error contracts.
Use direct calls for required results. Introduce mediator dispatch only for a concrete benefit
with explicit ordering, delivery and failure behavior. Use existing named events for independent
reactions and durable delivery where an effect must survive a restart.

Name persistence boundaries for their purpose. A secret record store and a secret payload store
have different responsibilities. One cannot replace the other. Avoid a mandatory generic CRUD
interface. EF may map a domain object directly. When storage shape, identity or provider behavior
differs, use a private provider entity and local mapping. Preserve normalization, isolation,
atomicity, concurrency and failure semantics across providers. Avoid an injectable mapper for a
pure conversion. Provider types and query expressions stay on the provider side.

An opaque storage revision answers whether a write can replace the observed state. A secret version
identifies a value in its history. Preserve both meanings. A transport change that adds an expected
version is a separate contract decision from moving the code. Keep idempotency selective, distinguish
infrastructure retries from workflow retries and preserve the actor commit rules in
[ADR 0105](0105-actor-foundation-is-independent-of-the-workflow-engine.md).

### Prove the change

Exercise a protected operation from a plain DI application and through the optional API.
Check denial before any mutation, permitted calls, replacement, cancellation, stale writes,
tenant separation and redaction. Include a plain compiler or evaluator as a control.
Prove the installed Core dependency closure separately from successful in-process resolution.

Before classifying a move as mechanical, compare the affected persisted contracts and executable
hashes. Follow the [transition rules](0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md#how-it-is-applied)
even when the physical schema is unchanged.

Use one test project initially. Split it for a distinct tier, environment, dependency or isolation
requirement. Share costly setup and invariant construction. Keep scenario inputs visible. Retain
provider-specific evidence where SQL, collation, transactions, locking, native types or failure behavior
can differ. A repeated test body alone cannot establish redundancy. Name the surviving proof or
retired behavior whenever removing a test.

Review the examples against the updated constitutions, contributor checklist and automated checks
as one change in policy. Test allowed and forbidden examples. A valid local folder must never hide
a new namespace or dependency violation. Keep existing checks until their replacements prove the
intended coverage. Run the same objective rules across untouched code before GA.

## Alternatives considered

- **Keep the current layout.** Endpoint and operation stay close, but embedding can bring the web
  stack along and permission enforcement can diverge between callers.
- **Give every operation its own projects, ports and invoker.** This makes boundaries visible but
  adds indirection and forces embedded callers through an invocation API for ordinary calls.
- **Use endpoint authorization alone or repeat checks inside every method.** The former omits embedded
  entry points. The latter makes replacement and consistent enforcement depend on each implementer.
- **Check every operation through a generator.** A pure calculation needs no caller. Restrict generation
  to protected interfaces, with explicit declarations and ordinary code for policy decisions.
- **Migrate all modules at once or serialize every change.** A single change obstructs concurrent work
  and obscures regressions. Permanent serialization delays independent work. Verify the reference
  module first and serialize only overlapping writes and contract transitions.

## Consequences

Some packages acquire a separate API assembly and others lose redundant layers. Each additional
project must justify its dependencies, deployment, testing requirements or independent use. The
protected service surface is a public contract and requires generator diagnostics and registration
tests. Existing applications inside the repository, Studio, examples and documentation move with
their affected contracts. The dependency direction, operational guarantees and independent deployment
of the engine remain unchanged.
