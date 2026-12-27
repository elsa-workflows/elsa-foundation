# Agent EF extension points

| Surface | Purpose |
| --- | --- |
| `AgentSourcesEntityFrameworkCoreFeature` | Selects the provider, connection, schema and pooling of the agent sources for the shell. |
| `AgentEntityFrameworkCoreRegistration.AddAgentSourcesEntityFrameworkCore` | Registers the module-owned contexts, the source ports and the shared migration lifecycle. |
| `AgentEntityFrameworkCoreOptions` | Explicit choices for that registration. |
| `AgentEntityFrameworkCoreRegistration.AddAgentSourceStore<TContext>` | Composes `IAgentSourceReader` and `IAgentSourceWriter` over the shared `EfSourceRevisions` in a consumer-owned context that maps `AddSourceRevisions`. The host owns its migrations. |
| `AgentDbContext` and four provider contexts | Optional module-owned models with provider-specific migrations. |
| `AgentEfModule` | Stable migration history identity and canonical schema chain. |

Use one built-in context configuration per shell. The scoped context may have no pending unrelated writes when a source
operation starts; domain-owned transactions use shared staged operations instead. See [README](README.md) and the
[shared capability](../../../../../foundation/Persistence/src/EntityFrameworkCore/EXTENSION_POINTS.md#shared-source-revisions).
