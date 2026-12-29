# Elsa.Actors.Hosting

Call `EmbeddedActorTenant.Bind(configuredTenant)` during host composition with a tenant from trusted
configuration. Pass the resulting `BoundScope` to actor ingress. Never select the tenant from a message.
The process accepts one configured tenant. Repeating the call with the same tenant returns the same
scope. A different tenant is refused.

Use `EmbeddedActorTenant.Isolate(scope, purpose)` for host-owned work in a separate actor tenant.
Only the original configured scope can be used to derive an isolated scope. Keep the purpose stable
when the same work must be found after restart.
