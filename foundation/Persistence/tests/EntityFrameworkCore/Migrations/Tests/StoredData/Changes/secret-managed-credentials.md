## What changes and why

`Secrets.txt` records two optional properties in `elsa_secrets.Payload`.
The `ownerId` identifies the connection that created a managed credential.
A temporary credential can carry a `pendingWrite` with its approved
`targetName` and the connection's `ownerVersion`. For an existing target,
`targetId` and `expectedVersion` identify the record and version to update.

## What happens to stored data

Existing rows remain readable without a schema change or backfill. Saving an
ordinary secret omits both properties. Reading a managed value requires its
record to match the supplied tenant and owner. This change adds the reader
without switching existing callers or assigning ownership based on a name.

The SQLite record store tests reopen and save older documents and documents
with both kinds of pending destination. They check the stored JSON directly.
