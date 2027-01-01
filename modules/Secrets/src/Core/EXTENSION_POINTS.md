# Secrets Core Extension Points

Use `services.AddSecretsCore()` from `Elsa.Secrets.Core.Management` in an embedded host. It registers administration, storage and runtime resolution without adding HTTP endpoints or shell features.

Resolve `ISecretNameValidator` inside a scope. Each host shares its in-memory records across scopes and builds its store, type and scope catalogs once.
Store and type providers must be safe for concurrent calls and independent of request services.
The encrypted store shares its host’s validated key ring and protector. The default audit sink warns once per host.

## Administration

Resolve `ISecretAdministration` inside a scope. Call the operation directly to authorize and execute it. Use `Can.RotateAsync` when deciding whether to show an action. A later rotation checks again. Use `Try.RotateAsync` to check and rotate once when refusal is an expected outcome. Cancellation, version conflicts and infrastructure failures still propagate.

Register one scoped `ISecretCaller` from the host's trusted identity. It receives the normalized permission, tenant and normalized secret name. A null name requests the tenant inventory. Check the tenant as well as the permission. With no caller, administration requires authentication. A caller that supplies only an audit identity denies all operations.

The full module supplies an HTTP caller by default. Register your scoped `ISecretCaller` before `AddSecrets()`
or replace the HTTP registration with `services.Replace(ServiceDescriptor.Scoped<ISecretCaller, MyCaller>())`.
The host and shell reject multiple callers at startup.

To replace the implementation, call `services.UseSecretOperations(provider => ...)` once. The factory supplies an `ISecretOperations` instance once per scope. The host owns its lifetime. Keep the protected service registered and use it for all calls. A replacement must apply the filter returned by `SecretInventoryScope.GetFilterAsync` before searching, counting or paging. When a resource handler can hide names, register `ISecretNameVisibility` to supply a complete filter. Missing visibility must never expose an unfiltered list.

### Check access to one secret in a console app

Create a .NET 10 console app with references to `Elsa.Secrets.Core` and `Microsoft.Extensions.DependencyInjection`.
Replace `Program.cs` with this example. It uses a fixed identity for the exercise. In your app, use the
authenticated caller and grants from the host. Never accept them from the request.

```csharp
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Secrets.Core.Management;
using Microsoft.Extensions.DependencyInjection;

var services = new ServiceCollection();
services.AddScoped<ISecretCaller, ExampleReader>();
services.AddSecretsCore();

await using var host = services.BuildServiceProvider(validateScopes: true);
await using var scope = host.CreateAsyncScope();
var secrets = scope.ServiceProvider.GetRequiredService<ISecretAdministration>();

Console.WriteLine(await secrets.Can.FindAsync("shop", "Orders.Token"));
Console.WriteLine(await secrets.Can.FindAsync("other", "Orders.Token"));
Console.WriteLine(await secrets.Can.FindAsync("shop", "payroll.token"));

sealed class ExampleReader : ISecretCaller
{
    private static readonly string ReadPermission =
        PermissionKey.NormalizeRequirement(SecretAdministration.ReadPermission);

    public string ActorId => "sample-reader";

    public Task<OperationAuthorization> AuthorizeAsync(
        string permission, string tenantId, string? normalizedName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var allowed = tenantId == "shop" && normalizedName == "orders.token" && permission == ReadPermission;
        return Task.FromResult(allowed ? OperationAuthorization.Granted : OperationAuthorization.Forbidden);
    }
}
```

Run `dotnet run`. Expect `True`, `False`, `False`. The first call checks permission to read metadata.
You can run this check without creating a secret. Changing the tenant or the name denies access. A null name also fails this
policy, so the reader cannot browse the inventory.

If the first call returns `False`, check the permission comparison. The constant is `secrets:read` and
the caller receives `SECRETS:READ`. Normalize the expected requirement once for an exact match.
For a set of grants that follows Elsa's wildcard and implication rules, use `PermissionKey.Grants(grants, permission)`.

## Managed credentials

Use `AddManagedSecrets` at composition time to give a specific integration a name prefix, a management permission and a binding permission. The integration receives `ManagedSecrets` in its factory. Ordinary consumers continue to use `ISecretAdministration`. A host can wrap the default implementation once per scope with `DecorateDefaultSecretOperations`. This counts as its one selection.

The default `ISecretCaller.AuthorizeIntegrationAsync` checks both the integration permission and the Secrets permission. The HTTP adapter accepts the registered integration permission in place of a general Secrets grant. A handler can still deny access to the named credential.

Use the owner's creation identity for each `ManagedSecretField`. A replacement must preserve `OwnerId` and `PendingWrite`, validate the expected identity, revision and version on updates, and enforce the expected owner on deletion. For a managed replacement, pass the state from `FindAsync` to `RotateAsync`. A custom `ISecretOperations` must read the ID and revision together and reject a stale revision with `SecretChangedException`. An expired or revoked value still has a record revision. For work awaiting an owner save, commit the receipt after the save. If the save fails, first check whether a stored owner uses the credential. Roll back only an unchanged, unreferenced creation. For managed and pending writes, choose a writable store that returns `true` for `ISecretStore.IsRecordBacked`. Only opt in if withdrawing the exact record also withdraws its payload. The default is `false`. Ordinary writes still work without this guarantee.

An exchange authorizes one destination and cleanup of its temporary credential before it starts. Only select a runtime field when the integration must use that field without an interactive caller. See [OAuth refresh](../../../Integrations/src/Connectors/OAuth2/README.md#refresh-ac-5) for the connection and version checks.

## Runtime resolution

Resolve `ISecretValueResolver` inside a scope. Without a caller, a background read has no audit actor.

## Contracts

- `ISecretValueResolver` resolves a `SecretReference` at the point of use. A replacement using the same stores can call `SecretLifecyclePolicy` in `Elsa.Secrets.Core.Resolution` to check revocation, retirement, expiry, type and scope. Pass the same instant to the expiry check and `Secret.ToMetadata(now)`.
- Implement `ResolveOwnedAsync` for managed credentials. Check the tenant and owner on the record that supplies the value before reading the payload. Return its owner in the result metadata. A resolver that only implements `ResolveAsync` continues to handle deliberate name references and refuses managed lookups by default.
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
  If delivery fails after a confirmed write, the operation still returns its result. The warning identifies
  the operation, secret ID, outcome and exception type without including the exception message or payload.
  A pending creation still requires audit delivery before handoff. Value reads and one-time authorizations
  (issuance and consumption) keep their audit requirements.

Each typed failure lives next to the contract that throws it and derives from `InvalidOperationException` so a handler written against that type keeps working. `SecretVersionConflictException` is a rotate whose expected version is no longer current. `SecretNameInUseException` is a create whose name a secret that is not deleted already holds. `SecretStoreConfigurationException` is an unregistered store or type, or a type that does not support the store. A replacement `ISecretOperations` or registry throws the same types, so callers can classify a failure without matching its message. The audit `Reason` of a failed operation is the thrown exception's type name, so a taken name or an unusable store or type now records `SecretNameInUseException` or `SecretStoreConfigurationException` where it recorded `InvalidOperationException`; an audit consumer that filters on the reason must match the typed names.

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
