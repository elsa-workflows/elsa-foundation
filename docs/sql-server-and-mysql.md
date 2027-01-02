# SQL Server and MySQL

Elsa runs on one SQL Server or MySQL database, with any number of hosts, in the same way as on PostgreSQL. It is tested with SQL Server 2022 and MySQL 8.4.

## Select the database

Name the provider and the connection once, for every module of the host, and give the workflow engine the same provider:

```json
"ConnectionStrings": { "Elsa": "<connection string>" },
"Elsa": { "Persistence": { "EntityFramework": { "Provider": "SqlServer" } } }
```

```json
"WorkflowsRuntimeHosting": { "Provider": "SqlServer" }
```

For MySQL, write `MySql` in both places. In an app of your own, call [`UseSqlServer` or `UseMySql`](../hosts/src/Hosting/Elsa.Hosting/README.md) instead.

The engine then shares the connection of the Runtime store. The [settings of the engine](postgresql-tuning.md#defaults), such as `AtomicAdmission` and `JobsPerHost`, have the same names, defaults and effects as on PostgreSQL. The Npgsql settings on that page do not apply.

## SQL Server

Create the database yourself, and turn on two settings:

```sql
CREATE DATABASE [elsa];
ALTER DATABASE [elsa] SET READ_COMMITTED_SNAPSHOT ON;
ALTER DATABASE [elsa] SET ALLOW_SNAPSHOT_ISOLATION ON;
```

Without the first one, readers and writers of the engine wait for each other. Without the second one, the engine cannot read several tables as of one moment. The database may hold other applications too, so Elsa never changes these settings. A host refuses to start when one is off or when the database does not exist, and names the commands to run. Run them while nothing else uses the database.

To put Elsa's tables in a [schema of their own](../foundation/Persistence/src/EntityFrameworkCore/README.md#putting-elsa-in-its-own-schema-operator-setting), connect as a user whose default schema is that schema. A connection string cannot name a schema on SQL Server, so the host refuses a user with another default schema.

On Azure SQL, a host can [sign in without a password](azure-database-identity.md#azure-sql).

## MySQL

- Create the database yourself with `CREATE DATABASE elsa;`. Elsa needs no special settings in it.
- We recommend **64 MiB** for `max_allowed_packet`. The engine requires **at least 33 MiB** for both the server and the session. Escaping a 16 MiB checkpoint can double its size on the wire. The extra 1 MiB covers the SQL command. If startup fails, check `SELECT @@GLOBAL.max_allowed_packet, @@SESSION.max_allowed_packet` (bytes). After raising the server limit, reconnect or restart the host to refresh pooled connections.
- A schema of its own is refused, because a schema is a database on MySQL.
- The [token store of Elsa's own sign-in](reference/identity-configuration.md#where-the-token-store-lives) does not support MySQL. Give it a SQL Server or PostgreSQL database, or sign in with an external identity provider. Migrate that database with a run of its own, `--modules Identity.OpenIddict`. On the Foundation image, `Nuplane:Capabilities:ef-provider` then has to name both engines, such as `MySql,PostgreSql`.
- Run each host under something that restarts it, such as Docker or Kubernetes. When MySQL accepts a connection and then stops answering during the TLS handshake for longer than the `Connection Timeout`, MySQL's own .NET driver ends the process ([MySQL bug 115572](https://bugs.mysql.com/bug.php?id=115572)). Another host then takes over its workflows. On a network that you trust, `SslMode=Disabled;AllowPublicKeyRetrieval=True` in the connection string avoids this.

## When a host disappears

A host that loses its power or its network leaves an open transaction behind, and the hosts that take over its workflows wait until the database ends it. MySQL does that after an idle time of 10 seconds, which Elsa sets on its own connections. SQL Server does it once its own TCP keepalive notices the lost connection, after about 36 seconds.

## How hosts wake each other

PostgreSQL tells a host at once that another host has work for it. SQL Server and MySQL have no such message, so each host reads a small table of signals several times per second. Work that a host makes for itself does not wait for that.
