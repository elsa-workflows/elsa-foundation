# Elsa.ActorFoundation.BuiltIn.Durable

The durable inbox, fenced commits, timers, jobs and journal for the Built-in Actor Foundation.

The storage contract is here too, so a provider needs no other project: `IKernelStore` in `Store.cs`, and the types in
`StoreContract/` that a host and a provider share. Nothing here uses ADO.NET, EF Core or a database driver (ADR 0102).
