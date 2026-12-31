# Secrets Core Extension Points

Use `services.AddSecretsCore()` from `Elsa.Secrets.Core.Management` for storage and runtime resolution in an embedded host.
Resolve `ISecretValueResolver` and `ISecretNameValidator` inside a scope. Add a scoped `ISecretCaller` to identify the actor for auditing.
Without a caller, a background read has no actor. The registration adds no HTTP endpoints, shell features or management service.

The full module supplies an HTTP caller by default. Register your scoped `ISecretCaller` before `AddSecrets()`
or replace the HTTP registration with `services.Replace(ServiceDescriptor.Scoped<ISecretCaller, MyCaller>())`.
The host and shell reject multiple callers at startup.

Each host shares its in-memory records across scopes and builds its store, type and scope catalogs once.
Store and type providers must be safe for concurrent calls and independent of request services.
The encrypted store shares its host’s validated key ring and protector. The default audit sink warns once per host.

Use `SecretInventoryScope.GetFilterAsync` after authorizing a tenant read and apply the result before counting or paging.
If the host cannot supply a required filter, the call throws `SecretInventoryUnavailableException`.

## Contracts

- `ISecretManager`: what other modules may do with a secret: create, find, rotate and delete. The other operations are HTTP only. Lifecycle only — runtime value resolution lives on `ISecretValueResolver` (the W18 store-vs-resolver split), so the two are separately overridable.
- `ISecretValueResolver` resolves a `SecretReference` at the point of use. A replacement using the same stores can call `SecretLifecyclePolicy` in `Elsa.Secrets.Core.Resolution` to check revocation, retirement, expiry, type and scope. Pass the same instant to the expiry check and `Secret.ToMetadata(now)`.
- `ISecretNameVisibility` filters names for the current reader and tenant. Register one scoped policy when a resource handler can hide names. Resolving `SecretInventoryScope` rejects multiple policies. The full module reports a missing policy by handler name at startup. Without a required policy, list and picker refuse browsing and Attention reports the contribution as unavailable. A filter never grants read permission.
- `SecretNameFilter.Only` selects names and `SecretNameFilter.Except` removes them. An empty selection includes nothing. An empty exclusion removes nothing. Both accept up to `SecretNameFilter.MaximumNames` (1,000) names, independently of the 64-value facet limit. Replacement record stores must apply `request.Names` before search limits, counts and paging. In-memory implementations can use `request.Names.Matches`. The caller rejects rows outside the scope and totals larger than an explicit selection. Only the store can compute the correct total across all pages.
- `ISecretRecordStore`: metadata and version persistence boundary. The default implementation is in-memory; persistence packages can replace it. A name is unique only among secrets that are not deleted: a soft delete frees it, the deleted secret stays stored with its versions, and a secret created under the name afterwards is a new secret with its own id and versions. Lookups by name return the secret holding the name, or a deleted one only when none does. A replacement must keep these semantics; the interface documents them per method.
- `ISecretStoreRegistry` provides the registered stores to consumers including the OAuth integration. A host that supplies a registry must resolve the same descriptor names for administration, token storage and retrieval. Register individual `ISecretStore` implementations to add providers.
- `ISecretStore`: storage provider for a version payload. Built-ins are encrypted local storage and host configuration lookup, and both keep the payload inside the version. A store that keeps payloads elsewhere must key them by `Secret.Id`, not by name: a deleted secret's name can be taken by a new secret, which must never read the old one's values. Connection-owned field secrets and OAuth grant and PKCE secrets write to the store named by `WritableSecretStoreOptions.DefaultWritableStoreName` (`Elsa:Secrets:DefaultWritableStoreName`), which defaults to `encrypted`. A host-provided store is selected by that name, not by reusing `encrypted`.
- `ISecretKeyRing` resolves the active key and previous keys by ID. The default ring reads `SecretsOptions` and validates key IDs when the host first resolves the ring. See [key rotation](../../../../docs/secrets-key-rotation.md) for `EncryptionKey`, `Keys` and `ActiveKeyId`.
- `SecretTypeRegistry` lists and resolves the contributed type providers.
- `ISecretTypeProvider`: descriptor and validation provider for secret types.
- `SecretScopeRegistry`: read-only catalogue of scope suggestions from the active module composition. Its `List()` result is static metadata, not an allowlist or an inventory of stored Secrets.
- `ISecretScopeProvider`: static provider of advisory scope suggestions. Suggestions appear in the tenant-independent `/secrets/descriptors` metadata response; they do not constrain stored scopes, runtime resolution, or authorization.
- `ISecretAuditSink`: audit event sink. The default sink logs each audit record and warns once when auditing is left unconfigured; hosts can replace it (including with the opt-out `NullSecretAuditSink`).

Each typed failure lives next to the contract that throws it and derives from `InvalidOperationException` so a handler written against that type keeps working. `SecretVersionConflictException` is a rotate whose expected version is no longer current. `SecretNameInUseException` is a create whose name a secret that is not deleted already holds. `SecretStoreConfigurationException` is an unregistered store or type, or a type that does not support the store. A replacement `ISecretManager` or registry throws the same types, so callers can classify a failure without matching its message. The audit `Reason` of a failed operation is the thrown exception's type name, so a taken name or an unusable store or type now records `SecretNameInUseException` or `SecretStoreConfigurationException` where it recorded `InvalidOperationException`; an audit consumer that filters on the reason must match the typed names.

Secret scope suggestions use `SecretScopeDescriptor` (`Name`, `DisplayName`, optional `Description` and `Source`). The registry preserves the descriptor fields and sorts its immutable snapshot by name. It rejects case-insensitive duplicate names with a diagnostic naming the contributing providers. A provider should set `Source` only when it has a friendly contributor label to show; an omitted source stays null. No scope suggestions are built in. Existing secrets and references retain the open optional string contract, including custom or unregistered values.

## Safety Rules

- Public metadata models must not expose raw secret values.
- Runtime resolution returns values only through `ISecretValueResolver`.
- Stores must keep raw values out of metadata and audit records.
- Type providers must validate store compatibility before writes.

## Custom secret resolvers

Call `services.UseSecretValueResolver<MyResolver>()` once, before or after feature registration.
Elsa resolves the implementation once per scope. Use this signature and recompile your host and resolver
if you previously returned a `ValueTask`.

```csharp
Task<ResolvedSecret> ResolveAsync(string tenantId, SecretReference reference, CancellationToken cancellationToken = default);
```

For an immediate result, return `Task.FromResult(result)`. Keep passing the cancellation token to the store.
For managed reads, implement `ISecretValueResolver.ResolveOwnedAsync`. Verify the tenant and owner on the record that supplies the value before opening the payload. Return its owner in the result metadata. A resolver that implements only name-based reads declines managed reads.
