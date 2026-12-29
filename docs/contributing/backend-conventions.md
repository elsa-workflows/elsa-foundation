# Backend conventions

Use these defaults when changing a capability. Start with the [architecture decision](../adr/0106-backend-capabilities-work-without-an-http-host.md)
and [review checklist](review-checklist.md) for boundaries, authorization and tests. Keep existing automated
checks in place until the replacement checks pass their regression tests.

## Trace an operation

Start with the method a caller needs. Keep related methods together. Separate a complex operation
when that makes its behavior easier to follow. Remove classes that only forward calls. Return the
natural value, use a nullable lookup for ordinary absence and introduce a specific outcome when
a caller must choose between several expected alternatives. Translate failures at the boundary.

Make explicit registrations useful to both embedded hosts and CShells. Apply defaults, application
configuration, explicit code and permitted shell overrides in that order. Validate before use.
Create an immutable trusted caller and tenant context at the operation boundary. A background scope
must establish its own authority. A correlation ID never grants access. Release scope-owned resources
at the end of each run and use durable execution where recovery is required.

Show one short plain DI example with optional HTTP and CShells additions. Document supported
customization, lifetimes and failures near the contract. Keep examples executable when practical.

## Keep data easy to reason about

- Share a model when meaning, lifetime and exposure coincide. Bind only writable inputs.
  Make omission, explicit null and replacement distinct where they have different effects.
- Use small positional records for obvious values. Prefer named `required` and `init` properties
  as shapes grow. Use classes for identity or mutable state. Remove meaningless default values.
- Keep secrets out of generated `ToString()`, structured log capture, exception details and telemetry.
  Exclude sensitive fields from list projections. Exercise redaction on success and failure. A safe string representation alone
  cannot protect a destructured object.
- Prefer local, handwritten conversions. Remove an injected mapper when it performs only a pure
  conversion. Put provider-specific mapping next to the provider.
- Return empty collections by default. Materialize read-only results before releasing the owning
  scope. Choose streaming or stronger immutability when the caller actually needs those guarantees.

## Read and write reliably

Use consistent paging defaults. Shared sorting and consolidated paging contracts in `Elsa.Primitives`
are planned. Align callers when those contracts land.
Use typed filters and focused projections from the owning Store. Keep `IQueryable` and provider
expressions private. Introduce a separate query service only for a clear consumer or read model.
Use offsets for ordinary lists and cursors for large or changing sets. Counts can be optional.
Filter and page at the store. Test the actual query and deterministic command budgets where relevant.

Cache only for a demonstrated need. Bound the cache and specify ownership, keys and invalidation.
Include tenant and visibility in the key when results depend on them. Keep cached types within
their permitted lifetime.

Order by explicit fields with a unique tie-breaker, such as creation time and ID. Include both
in the cursor and match the index and comparison rules. UUIDv7 does not replace a sort contract.
Use `IIdentityGenerator` during creation. Default to UUIDv7 for new ordinary identifiers.
Apply that default when migrating the [current design persistence registration](../reference/identity-generators.md#why-the-format-matters).
A capability with a documented need for compact IDs can select `Short` explicitly.

Keep partition-prefixed engine run references, partitioned actor addresses, deterministic identifiers
and identifiers fixed by a protocol in their required formats. Preserve routing and identity on retry. Compare opaque string IDs exactly. Use a composite reference for a meaningful
combination and a stronger ID type when confusion is a demonstrated risk. Centralize name
normalization in the owning capability. Test lookup, uniqueness and ordering across providers.

- For ordinary optimistic writes use opaque string `Revision` and `ExpectedRevision` values.
  The shared `ConcurrencyException` for stale writes is planned. Until it lands, keep the existing
  conflict signal and its translation. Keep business versions distinct.
- Identify the changes that must commit together. Let the provider commit atomically. Use a
  coordinator only where a shared transaction is warranted. Define recovery across resources.
- Use `IdempotencyKey` for operations at risk of duplicate effects. Scope by caller, tenant and
  operation, verify intent and authority, specify retention and commit the receipt with the change
  where possible. Do not retry a stale user edit. Reconcile uncertain commits before replay.
- Bound retries where safety is understood. Avoid automatic application-service retry decorators.
  Keep infrastructure retries separate from workflow execution retries.
- Inject `TimeProvider` into services. Pass timestamps into domain logic. Use controllable time
  in tests. Replace direct system clock reads when migrating ordinary backend code.

## Keep asynchronous behavior predictable

For ordinary backend code prefer `Task`. Retain `ValueTask` for framework requirements or measured
benefit. Offer optional `CancellationToken` parameters at public entry points. Require and propagate
tokens for cancellable internal work. Enforce CA2016. Respect durable acceptance and shutdown boundaries.

Use plain `await` in application code. Context-independent libraries use `ConfigureAwait(false)`.
Only those libraries may opt in to centrally configured, build-private `ConfigureAwait.Fody` per
project. Verify continuation behavior before removing explicit calls.

Keep `ConfigureAwait.Fody` off in kernel projects and in mixed projects containing any continuation-sensitive
path. This includes actor turns and graph continuations. Preserve existing `Task`, `ValueTask` and await
choices there unless a specific semantic requirement or measurement justifies a change. Verify scheduling,
ordering and recovery with focused tests, simulation and performance comparisons. A project-wide rewrite
cannot establish that each continuation is safe.

## Explain failures without leaking data

Log at the point that handles a failure. Remove catch-log-rethrow blocks without distinct diagnostic
value. Retain the audit path for security outcomes and preserve incidents. Use structured templates, PascalCase placeholders and
standard scopes and trace context. Enforce CA2254 and CA1727. Reserve generated logging for repeated
or frequent operations.

Instrument meaningful boundaries. Make per-activity tracing configurable. Keep high-cardinality IDs
out of default metrics. Require explicit configuration for additional detail and retain privacy limits.

## Keep contracts explicit

Use enums for closed sets and named strings for extensible or externally defined sets. Preserve
existing user values, payloads and deliberate formats. Follow the [HTTP binding rules](../adr/0068-first-party-rest-apis-use-aspnet-core-minimal-apis.md#binding-and-json)
for new contracts. Reject negative pages and nonpositive sizes. Cap oversized requests only under
an explicit contract. Verify the actual response for a granted operation, including its body and
status. Excluding one failure code can still allow a different failure to pass the test.

Use `System.Text.Json` with `JsonBaseline.Options` for ordinary data. Use `IPayloadSerializer` when
a domain payload requires its extra behavior. Preserve [carried JSON and hashing semantics](../serialization.md#json-rules).
For unloadable APIs, keep explicit module-owned JSON contexts and verify that caches release their
types. The proposed MinimalEndpoints analyzer should diagnose missing reachable metadata and offer
a code fix when the registration can be inferred safely. Verify published package support before
relying on a new analyzer or parser default.
