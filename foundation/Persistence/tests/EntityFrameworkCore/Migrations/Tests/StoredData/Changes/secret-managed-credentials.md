## What changes and why

`Secrets.txt` records two optional properties in `elsa_secrets.Payload`.
A managed credential stores the creating connection's identity in `ownerId`.
Reusing a connection name cannot transfer control of the previous credential.

A temporary credential for a one-time exchange also stores `pendingWrite`.
It binds the return to `ownerVersion` and `targetName`. For an existing target,
`targetId` and `expectedVersion` pin the exact record and version to update.
An exchange begun with no target can only create one.

## What happens to stored data

Existing rows need no schema change or automatic rewrite. An ordinary secret
without these properties stays unowned when saved. A name match alone cannot
authorize an integration to change or delete it. Previously managed credentials
without a recorded owner must be provisioned again under the correct connection
before it can manage them. Review the existing value before freeing its name.
A pending exchange without a recorded destination must be started again.

The SQLite record store tests reopen managed and ordinary records, check
that a reused name cannot claim an unowned row and verify that a later write
wins over a pending exchange.
