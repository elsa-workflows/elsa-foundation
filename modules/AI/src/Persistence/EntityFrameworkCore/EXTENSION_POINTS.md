# Assistant EF extension points

| Surface | Purpose |
| --- | --- |
| `AssistantEntityFrameworkCoreFeature` | Opt-in shell feature `AssistantEntityFrameworkCore`: provider, connection, schema, pooling and lease. Depends on `Assistant` and `Secrets`. |
| `AssistantEntityFrameworkCoreRegistration.AddAssistantEntityFrameworkCore` | Registers the module-owned contexts and the shared migration lifecycle, and selects the durable record store and audit store. |
| `AssistantEntityFrameworkCoreOptions` | Explicit choices for that registration. |
| `AssistantModelBuilderExtensions.AddAssistantModel` | Installs only the assistant mappings in a consumer-owned context. The host owns migrations. |
| `AssistantEntityFrameworkCoreRegistration.AddAssistantStores<TContext>` | Selects the stores over a registered context without requiring an Elsa base class. |
| `AssistantDbContext` and four provider contexts | Optional module-owned models with provider-specific migrations. |
| `AssistantEfModule` | Stable migration history identity (`ElsaAI`) and canonical schema chain. |

Consumers use the engine-free [assistant replacement contracts](../../Elsa.AI/EXTENSION_POINTS.md):
`IAssistantSessionRecordStore` and the audit sink, reader and ownership, selected through
`AssistantPersistenceSelection`. Entities, the codec and the EF stores remain internal. Generated
migration entry points appear in the package API baseline. See [registration and limits](README.md).
