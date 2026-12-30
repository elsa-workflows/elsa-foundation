## What changes and why

`Secrets.txt` drops `latestActiveVersion` from `elsa_secrets.Payload`. The property duplicated
a version from `versions` and depended on the machine clock at serialization time. Readers
now determine the current version from `versions` at the operation's chosen time.

## What happens to stored data

Existing rows remain readable. The reader ignores the extra derived member and keeps the
full version history. The next save omits that member. No table change or rewrite is needed.
`Saving_an_older_document_preserves_the_versions_and_omits_the_derived_copy` checks this
through the SQLite store with two versions and a separate read context.
