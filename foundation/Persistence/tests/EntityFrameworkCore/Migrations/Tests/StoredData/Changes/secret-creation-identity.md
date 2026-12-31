## What changes and why

`Secrets.txt` now records `id` as required in `elsa_secrets.Payload`. Only creation
allocates an ID. Reading a document without one used to invent a different identity
each time it was loaded.

## What happens to stored data

Existing documents written by Elsa already contain the ID. Readers keep that string
unchanged. No migration or rewrite is needed. A missing, null or blank ID fails
deserialization. Restore its original ID from a trusted copy before retrying.
`Reading_a_row_requires_a_stored_identity` covers all three cases through a fresh
SQLite context. Both stores reject an update or delete that would
erase or replace the original ID, even with the current revision.
