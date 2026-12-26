# Elsa.ActorFoundation.BuiltIn.Durable

The durable inbox, fenced commits, timers, jobs and journal for the Built-in Actor Foundation.

The storage contract is here too, so a provider needs no other project: `IKernelStore` in `Store.cs`, and the types in
`StoreContract/` that a host and a provider share. Nothing here uses ADO.NET, EF Core or a database driver (ADR 0102).
The contract is experimental in Elsa 4.0 and may change in a minor release
([storage model](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/architecture/storage-model.md#providers)).
