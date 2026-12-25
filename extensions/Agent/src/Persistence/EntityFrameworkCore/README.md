# Agent EF sources

`Elsa.Agent.Persistence.EntityFrameworkCore` stores typed agent sources: working copies, captures and history. The package
carries EF Core and Relational APIs; the host supplies its selected engine. Enable shell feature
`AgentSourcesEntityFrameworkCore`, or register directly:

```csharp
services.AddAgentSourcesEntityFrameworkCore(new()
{
    Provider = "Sqlite",
    ConnectionString = "Data Source=agents.db"
});
```

SQLite, SQL Server, PostgreSQL and MySQL have separate context and migration sets. The module uses the shared EF startup
policy, named connections, schema selection and pooling. The stable history module is `ElsaAgent`.

An application can instead map `AddSourceRevisions("your_prefix", provider)` in its own `DbContext` and register
`AddAgentSourceStore<ApplicationDbContext>()`. Its host owns migrations. Source writes use that scoped context and refuse
pending unrelated changes; resolve a separate scope for concurrent operations.

Normal module startup applies migrations and admits the schema write gate before source operations. The shared writer
stamps new rows before that gate checks them and retains the verified shadow stamp when reattaching a copy.

`IAgentSourceReader`/`IAgentSourceWriter` own typed instructions, model reference, business contract and policy.
Tenant, partition and authority come from trusted composition. The source API requires `agent/definitions:read` or
`agent/definitions:manage`; generic activity permissions do not grant it. Saving returns its exact committed revision;
capture, history, fork and discard use the shared engine. One agent copy per source is the cardinality policy. Discard
retains history and capture pins.

The reader and writer ports are paired replacement contracts. A competing context selection fails immediately; startup also
refuses late duplicate or substituted registrations. The database is never selected by registration order.

Regenerate the Initial migrations with `bash tools/ef/generate-module-migrations.sh 'Agent.*DbContext'`; temporarily remove
the generated migration API entries while their types are absent, then restore the API baseline and build normally.
