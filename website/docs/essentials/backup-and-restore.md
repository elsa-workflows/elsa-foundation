# Back up and restore

Elsa keeps workflows, published versions, waiting runs and their history in its database. This page explains how to make a backup that waiting runs can continue from, and what to expect after a restore.

## Two databases, one moment

On PostgreSQL, SQL Server and MySQL, Elsa uses one database or two:

- `ConnectionStrings:Elsa` holds workflows, published versions, user tasks, users and settings.
- The `ConnectionString` of the `WorkflowsRuntimeHosting` feature holds the runs. If it is empty, the runs are in the first database too.

Together they are one whole. A run points to its published workflow and its user tasks, and no foreign key can guard that across databases.

**Restore both databases to the same moment.** Otherwise a run can wait for something that the other database no longer has, or has already finished:

- If a run's published workflow is missing, the run becomes `Faulted` as soon as it has to continue.
- If a user task was answered between the two moments, the run can wait forever for an answer that was already given.

| Backup | Is it one moment? |
|---|---|
| Point-in-time recovery or a snapshot of the whole database server | Yes. This is the best choice, and hosts can keep working |
| One database for everything, with any backup that the database keeps consistent, such as `pg_dump` | Yes, and hosts can keep working |
| Two databases on two servers, each recovered to the same time | Nearly. The clocks can differ a little, so check the runs from around that time |
| Two dumps, one after the other | Only if every host is stopped before the first dump and started after the last |

If you gave another feature its own `ConnectionString`, include that database as well.

With SQLite, which is for a single host, stop the host and copy all its database files together.

## Also back up what is outside the database

- **The keys of the `Secrets` feature:** `EncryptionKey`, and every key in `Keys` with `ActiveKeyId` if you [rotated them](https://github.com/elsa-workflows/elsa-foundation/blob/main/docs/secrets-key-rotation.md). Without them, stored secrets are lost for good. Keep them in a secret store, not beside the backup.
- **Packages with your own activities.** A run can't continue without the activities it uses.
- **The configuration of the host:** its settings, `shells.json`, and workflows that it loads from files.
- **The signing keys and certificates in that configuration.** You can replace them, but then people have to sign in again.

## Restore

1. Stop every host. A host that still works on the old database sends messages for runs that you are about to set back.
2. Restore both databases to the same moment.
3. Start the hosts with the version of Elsa that made the backup. Upgrade afterwards, if you want to.
4. Wait until `/health/ready` answers 200. Then check a few runs that were waiting, and look for runs that are `Faulted`.

Waiting runs continue by themselves. A delay that ended in the meantime ends now. A Timer or Cron start that was missed happens once, not once for every missed time.

## What a restore can't undo

Elsa goes back in time, but the outside world does not:

- **Work after the backup can happen again.** A run that sent a request after the backup sends it again. **Send HTTP Request** uses the same `Idempotency-Key`, unless you set that header yourself, so a receiver that checks it can ignore the second request.
- **Work after the backup can be missing.** A run that started after the backup is gone, but the requests it sent are not. If you start it again, it is a new run with new keys, so a receiver can't recognise those requests. Check what already happened first.
- **An archive of your own can be ahead.** Read the finished runs again from well before the backup, as [Archive finished runs](archive-finished-runs.md#why-the-overlap-is-needed) explains.

## Practise it

Restore a backup on a separate server now and then. **Block its way to other systems first**, because its hosts continue every waiting run, with real requests and messages.

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/backup-and-restore.md).
