# Connections Workflows Extension Points

## Override

- `IHttpConnectionApplicator`: `ActorHttpConnectionsFeature` (`ActorHttpConnections`), and `AddConnectionsWorkflows()`, replace the unbound default that `KernelActivitiesHttp` and the Integrations SDK register with `HttpConnectionApplicator`, which resolves the bound http connection for the execution partition and applies the matching `IHttpRequestAuthenticator`. Revealed credentials are registered with `IRuntimeSecretMask`. On the kernel host an installed activity with a connection input uses it in its run's scope, and the host runs such an activity with a bound connection only for a run of its own tenant (#6396).
- `IWorkflowHttpConnectionApplier`: `ActorHttpConnectionsFeature` registers `ActorHttpConnectionApplicator`, which a protected Actor job's Send HTTP Request uses to apply a bound connection of the job's tenant.
