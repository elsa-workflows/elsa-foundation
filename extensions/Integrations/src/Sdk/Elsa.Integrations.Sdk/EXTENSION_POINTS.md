# Extension points — Integrations SDK

The per-domain catalog (framework §2.22.1) for `Elsa.Integrations.Sdk`. Activities-only: no shell feature.

---

## Replaceable services

### `ISecretValueResolver` *(core contract — `Elsa.Secrets.Core`)*
- **Kind:** Replacement owned by Secrets. The SDK consumes it; it does not replace or wrap it with a cache.
- **Usage:** credential inputs (`[ActivityInput(IsCredential = true)]`) resolve at activation through the runtime's `IRuntimeSecretResolver`, which sits on this contract. Connector tests use `InMemorySecretValueResolver` from `Elsa.Integrations.Sdk.Testing`.
- **Catalog:** [`extensions/Secrets/src/Core/EXTENSION_POINTS.md`](../../../../Secrets/src/Core/EXTENSION_POINTS.md).

### `IHttpConnectionApplicator` *(scoped service — `Elsa.Activities.Http.Connections`)*
- **Kind:** Replacement owned by Activities HTTP / Connections. The SDK consumes it; it does not replace it or add a second auth handler on the named client.
- **Usage:** HTTP `ConnectorActivity` types call `ApplyConnectionAsync` with a `ConnectionReference` after authored headers. `AddElsaIntegrationsRuntime` `TryAdd`s the unbound default. `AddConnectionsWorkflows()` replaces it with the resolving applicator and registers the named client's redirect handler. On the kernel host, the `ActorHttpConnections` feature replaces it and puts the same redirect handler on the named client, whose primary handler then stops following redirects; the host applies connections only to a run of its own tenant (#6396).
- **Catalog:** [`extensions/Http/src/Activities/EXTENSION_POINTS.md`](../../../../Http/src/Activities/EXTENSION_POINTS.md).

---

## Named HTTP client

The SDK does not own a second `HttpClient`. `AddElsaIntegrationsRuntime` registers the named `Elsa.Activities.Http` client (`HttpActivityConstants.HttpClientName`) without an auth `DelegatingHandler`. Outbound logging stays `HttpActivityClientLogger` on that client (spec 188 FR-019). See [`extensions/Http/src/Activities/EXTENSION_POINTS.md`](../../../../Http/src/Activities/EXTENSION_POINTS.md).

The `http` connection type (api-key, basic, bearer), `[ActivityConnection]`, `ConnectionReference`, `SensitiveValue`, `ConnectionUnavailable`, and `ConnectionsPermissions` belong to Connections.

---

## Packaging copy

`ConnectorManifest.FromAssembly` is a build-time packaging copy of `[Activity]` / `[ActivityInput]` / `[Version]` / `[TriggerActivity]`. It is not an `IActivityReconciliationSource` and is never a catalog. CLR reconciliation remains the source of activity metadata.

---

## Cross-references

- Repo-wide index: [`../../../../../EXTENSION_POINTS.md`](../../../../../EXTENSION_POINTS.md).
- Connections plan: [`../../../../../docs/plans/connections-and-secrets-model.md`](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/connections-and-secrets-model.md).
- Named credentials (host infrastructure, #2810): not this package.
- Constitutional basis: §E2.2, §E2.8, §2.22.1.
