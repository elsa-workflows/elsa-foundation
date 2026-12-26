# Elsa.Workflows.Engine.Persistence.Sqlite

A host readies the store that Elsa ships with `PrepareStoreAsync` on its `SqliteEmbeddedFoundation`. It runs the EF migrations while it holds the file, and binds the composition to that file. The same foundation instance supplies the owner, ingress with held replies, and committed reads. `SqliteEmbeddedHosting.PrepareStoreAsync` readies the file only, without binding a foundation.

The database lives on a local filesystem with one process per file. Use the database path directly or through a symbolic link. Keep the database, its WAL and its `.host-lock` sidecar together, and leave the sidecar in place. Hard links to the database are unsupported. A clean stop releases the lock. If a stop faults or the node is killed, the process retains the lock until it exits so a stuck store call cannot overlap a new host.

Every hosting connection runs WAL with `synchronous = FULL`, so an acknowledged commit survives power loss. The store refuses a connection below FULL.

This composition uses the owned writer in either fence mode.

The store takes self-sends, actor-owned Delay timers, attached or detached child starts, and sequenced workflow history.
