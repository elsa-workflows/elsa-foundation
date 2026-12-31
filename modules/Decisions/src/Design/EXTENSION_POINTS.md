# Decisions Design extension points

## Overridable contracts

### IDecisionAccessPolicy

Use `UseDecisionsAccessPolicy<TPolicy>()` to select one scoped policy before or after adding the
[adapter default](README.md#selecting-an-access-policy). Without a policy the service reports unavailability.
The HTTP adapter supplies `HttpDecisionAccessPolicy`. An embedded host supplies its own trusted authority.

`IsAllowedAsync` receives the tenant and subject from the trusted caller, the permission, the resource
and the cancellation token. Check current grants and propagate cancellation. The default operations
share the same policy instance as the entry check for the lifetime of the scoped service.

### IDecisionOperations

Call `UseDecisionOperations` once if a host needs to supply a different implementation. The factory runs once per service scope and the host owns the lifetime of the returned instance. Create the implementation in the factory. Register its dependencies separately. Registering the implementation itself, even under its concrete type, would let callers bypass authorization and fails validation.

Resolve only `IDecisionAdministration` in application code. Plain DI hosts call `ValidateDecisionsDesign()` after registration. CShells checks the completed collection during startup.

The entry check cannot decide which fields of a stored record may be disclosed until the record is read. A replacement must enforce these checks itself, keep queries tenant-scoped and preserve the write and replay rules. Before saving a clone, recheck manage access after loading its source version.

## Implementable contributor interfaces

None. There is no handler fan-in or custom dispatch loop.

## Events

None. No background task, scheduler or execution authority is introduced.
