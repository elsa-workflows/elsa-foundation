# Extension points — Workflows.Runtime.Http domain

`WorkflowsRuntimeStandaloneHttp` supplies the standalone route projection and the default HTTP fault and
authorization handlers from `Elsa.Workflows.Runtime.Http`. It depends on `Http` for the shell route table and on
`Tasks` for startup and recurring convergence.

Each process maintains its own route table. The startup task loads persisted reservations and the post-commit
resource observer refreshes local changes. The recurring pump checks peer changes every
`RouteTableConvergenceIntervalSeconds` (default 5) and backs off on failure up to
`RouteTableConvergenceMaxBackoffSeconds` (default 60). A check materializes the scoped reservation rows and
replaces the table when the routes differ from the loaded ones. Request admission rechecks the protected reservation.

## Overridable contracts

### `IHttpEndpointRoutesResolver` *(Feature contract — `Elsa.Workflows.Runtime.Http`)*
- **Signature:** `ValueTask<IReadOnlyList<HttpRoute>> ResolveAsync(CancellationToken ct = default)`.
- **Default impl:** `HttpEndpointRoutesResolver` reads the reservations of standalone triggers in the shell's persistence scope and returns one route per reservation, relative to the HTTP base path. A route carries no access rule: request intake reads that from the reservation.
- **Override:** register a scoped replacement. Return unchanged routes in the same order, because a different list makes the node replace its table.

### `IHttpEndpointAuthorizationHandler` *(Core contract — `Elsa.Http.Core`; default impl here)*
- **Signature:** `ValueTask<bool> AuthorizeAsync(AuthorizeHttpEndpointContext context)` — `AuthorizeHttpEndpointContext(HttpContext, string? Policy)`.
- **Default impl:** `AuthenticationBasedHttpEndpointAuthorizationHandler` (this feature).
- **Override:** swap via the feature's `AuthorizationHandlerType` property (replaces the DI registration at feature startup) — or `services.Replace(...)` directly for custom authorization logic.

### `IHttpEndpointFaultHandler` *(Core contract — `Elsa.Http.Core`; default impl here)*
- **Signature:** `ValueTask HandleAsync(HttpEndpointFaultContext context)`, where the context holds the `HttpContext`, the exception and the cancellation token.
- **Default impl:** `HttpEndpointFaultHandler` (this feature) answers a timeout or cancellation with 408 and anything else with 500.
- **Override:** swap via the feature's `FaultHandlerType` property — or `services.Replace(...)` for custom fault handling (custom error shapes, logging, alerting).

---

## Contributed implementations (not overridable here)

### `UpdateRouteTableStartupTask` → `IStartupTask` *(Core — `Elsa.Tasks.Core`)*
- **Kind:** Registered startup task (Scoped).
- **Usage:** restores the per-shell `IRouteTable` from durable standalone reservations before request intake. It uses the same synchronizer as the resource observer and the convergence pump.

### `HttpEndpointRouteTableConvergencePumpTask` → `IRecurringTask` *(Core — `Elsa.Tasks.Core`; #2190)*
- **Kind:** Contribution into the Tasks recurring-task seam (`TryAddEnumerable`, Singleton), built on `BackoffSweepWorkerTask` with its adaptive schedule; runs on every node.
- **Usage:** each tick calls `IHttpEndpointRouteTableSynchronizer.ConvergeAsync`, which compares the reserved routes with the loaded ones and replaces the table only when they differ. Settings on the feature: `RouteTableConvergenceIntervalSeconds` (default 5, the convergence bound) and `RouteTableConvergenceMaxBackoffSeconds` (default 60); a non-positive or non-finite value fails `ConfigureServices`. Options type: `HttpEndpointRouteTableConvergenceOptions`. **Failure policy:** a failed check, a foreign `OperationCanceledException` such as a provider command timeout included, is logged at error level and widens the interval; only the shell's own cancellation ends a tick quietly.

---

## Internal serialization seam

### `IHttpEndpointRouteTableSynchronizer` *(internal seam — `Elsa.Workflows.Runtime.Http`; default impl `HttpEndpointRouteTableSynchronizer`)*
- **Kind:** Registered `TryAddSingleton`; owns a `SemaphoreSlim(1,1)`.
- **Signature:** `ValueTask<bool> ConvergeAsync(CancellationToken ct = default)`; true when it replaced the table.
- **Usage:** serializes startup, post-commit notifications and convergence. Each call resolves `IHttpEndpointRoutesResolver` in a fresh scope and replaces the table while holding the lock. It remembers the routes it loaded, not those that were refused, so the next check tries refused routes again. Replacements must preserve this ordering and retry behavior.

---

## Cross-references

- Route table, request body parsing and response content: [`Elsa.Http/EXTENSION_POINTS.md`](../../Elsa.Http/EXTENSION_POINTS.md).
- Repo-wide index: [`EXTENSION_POINTS.md`](../../../../../EXTENSION_POINTS.md).
- Constitutional basis: §2.6.2 + §2.22.1.

## Standalone resource route notification

`StandaloneTriggerResourceCommitted` is an inline post-commit management notification from Runtime Core. `StandaloneTriggerRouteObserver` handles HTTP resources by converging through the existing shared `IHttpEndpointRouteTableSynchronizer` before the management API acknowledges the change. Replaying an already committed authorized management request repeats the notification, repairing a failed local refresh without another mutation. It carries no invocation authority; the resolver reads the committed physical reservations. Peer nodes retain their existing background convergence. Direct store writes do not emit management notifications.
