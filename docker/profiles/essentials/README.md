# Essentials server profile

This profile builds the `elsaworkflows/elsa-essentials-host` image. It starts
`Elsa.Foundation.Host.dll` with a curated NuGet package set, the shared OpenIddict token store, and module
management. The shell file stays mountable at `/app/shells.json`. Development and Production keep their
standard configuration overlays. The default shell includes User Tasks and Forms for workflows that wait for a human response.

The image is published as `elsaworkflows/elsa-essentials-host:$ELSA_VERSION`. In Production, prepare module schemas before
starting the process with its default Validate policy. Use the same preset and connection settings
for the migration CLI and the running containers. The workflow engine has its own database and needs its own run of
the CLI. See [Apply the migrations](#apply-the-migrations).

To run this image with Studio and PostgreSQL on one machine, use [`docker-compose.yml`](docker-compose.yml) as
[Try a preview](../../../docs/try-a-preview.md) describes.

The image can also [run converted Elsa 3 workflows](converted-workflows.md).

## Database presets

Set `ELSA_VERSION` to the release you want and pull its image. Use the preset files from the commit that the image was
built from, which its `org.opencontainers.image.revision` label names.

```sh
image="elsaworkflows/elsa-essentials-host:${ELSA_VERSION}"
docker pull "$image"
```

| Preset | What to provide |
| --- | --- |
| [SQLite](presets/sqlite.env) | The default provider. Mount a writable volume at `/app/data` for the module, OpenIddict and workflow engine database files. Run one process per SQLite file. |
| [PostgreSQL](presets/postgresql.env) | Two databases on an operator-supplied PostgreSQL service. The module database holds workflow definitions, publication, identity (including OpenIddict), and module tables. The separate workflow engine database holds workflow execution state. |

In the Docker deployment command, pass `--env-file ./presets/sqlite.env` or
`--env-file ./presets/postgresql.env` before `--env-file ./elsa.env`. Use the baked shell for the
preset. In `elsa.env`, provide the usual [Production settings](../../../docs/docker.md#configuration).
For the PostgreSQL preset, add both connection strings below. The engine connection must override the preset placeholder.

| Environment variable | Database |
| --- | --- |
| `ConnectionStrings__Elsa` | PostgreSQL module database |
| `CShells__Shells__default__Features__WorkflowsRuntimeHosting__ConnectionString` | Dedicated PostgreSQL workflow engine database |

The preset names the provider once, as `Elsa__Persistence__EntityFramework__Provider`. A module you add uses that provider and
`ConnectionStrings__Elsa` too, unless its feature has a `Provider` or a connection of its own. A feature that connects to another
engine needs both. The workflow engine and the OpenIddict
token store have settings of their own.

Switching a deployment from SQLite to PostgreSQL requires a separate data migration. Keep the same preset and
database paths across restarts.

For Production, supply a recovery continuation signing key under
`CShells__Shells__default__Features__WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey`.
Use at least 32 UTF-8 bytes and the same value on every node. The other Docker profiles
have their own [feature settings](../README.md#configure-a-deployment).

## Apply the migrations

Under the Production `Validate` policy the host refuses to start until its migrations are applied. The workflow engine
has its own database, so this takes two runs of the `dotnet-elsa` tool. Install the tool that matches the image, then run
it inside the image, because the image's package paths only resolve there:

```sh
docker run --rm -v "$PWD/elsa-cli:/cli" mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet tool install dotnet-elsa --tool-path /cli --version <package version> \
  --add-source https://f.feedz.io/elsa-workflows/elsa-4/nuget/index.json

export ELSA_EF_CONNECTION="<module database>" ELSA_ENGINE_CONNECTION="<workflow engine database>"
docker run --rm -v "$PWD/elsa-cli:/cli:ro" -e ELSA_EF_CONNECTION -e ELSA_ENGINE_CONNECTION \
  --entrypoint sh "elsaworkflows/elsa-essentials-host:$ELSA_VERSION" -ec '
    apply="/cli/dotnet-elsa persistence apply --host /app --provider PostgreSql --environment PostgreSql"
    $apply --restore --all
    $apply --modules Engine --connection-env ELSA_ENGINE_CONNECTION'
```

- `--restore` unpacks the image's own packages. Without it the tool does not find the modules.
- `--environment PostgreSql` reads [`shells.PostgreSql.json`](shells.PostgreSql.json) from the image. The tool does not
  see the provider settings in the environment preset.
- For SQLite, use `--provider Sqlite` without `--environment`, mount the data volume at `/app/data`, and point the
  connections at `/app/data/elsa-essentials.db` and `/app/data/elsa-engine.db`. The sign-in tokens have a file of their own
  there, so add a run with `--modules Identity.OpenIddict` for `/app/data/elsa-identity.db`.

## Workflow execution

The default shell runs Native and Flowchart workflows. `Provider` selects the
database used by that foundation. Its dedicated
SQLite file is `/app/data/elsa-engine.db`. Mount a writable volume at `/app/data` to keep workflow
execution state across container replacement. Run one process per SQLite file. The module
connections hold workflow definitions, published executables, identity, and other module data.

To use a dedicated PostgreSQL database for workflow execution, set these feature values under the
`CShells__Shells__default__Features__WorkflowsRuntimeHosting__` environment variable prefix.

| Setting | Value |
| --- | --- |
| `Provider` | `PostgreSQL` |
| `SqlitePath` | Empty |
| `ConnectionString` | Connection string supplied through your deployment configuration |

The default shell delivers standalone Event, HTTP, Timer and Cron through the prepared Runtime store and
the same workflow engine execution host. Its installed publisher authority pins the configured tenant and
handoff mode.

A workflow engine database created by an earlier preview cannot be upgraded, and the host refuses it at startup.
Start with an empty one. See the
[release notes](../../../docs/release-notes/4.0-preview.md#the-workflow-engine-uses-ef-migrations-7095).

## Run several hosts

Hosts that share the two databases of the PostgreSQL preset divide the work, and take over from each other when one stops.
Give every host the same settings and keys, and add:

```sh
Elsa__Cluster__Membership__HostId=<a name that no other host has, and that stays the same after a restart>
Elsa__Cluster__Membership__EntityFrameworkCore__Enabled=true
Elsa__Cluster__Membership__EntityFrameworkCore__Provider=PostgreSql
Elsa__DataProtection__EntityFrameworkCore__Enabled=true
Elsa__DataProtection__EntityFrameworkCore__Provider=PostgreSql
```

The baked shell keeps its locks on the disk of the container, where other hosts don't see them, so a host of a cluster refuses to
start with it. Mount a copy of [`shells.json`](shells.json) at `/app/shells.json` that keeps them in the database: replace
`"FileSystemDistributedLocking": {}` with `"DatabaseDistributedLocking": { "Provider": "PostgreSql" }`.

A host that can't reach the database while it starts ends with an error. Let Docker or your orchestrator start it again, for example
with `--restart unless-stopped`. A host that already runs waits for the database by itself.

A host that is told to stop while the database doesn't answer can't finish its work. Let Docker or your orchestrator kill it after the
usual grace period. Like after a crash, nothing is lost: another host goes on with its work once its leases have run out.

A host that loses power, or a network that drops everything, never tells the other side that a connection is over. Both sides then
keep it for two hours, which is the default of TCP, and PostgreSQL also keeps the lock that the host held while it published a
workflow. The engine frees its own rows after ten seconds. For that lock, and for the rows of the other modules, make both sides ask
after a minute whether the other one still lives:

- PostgreSQL: `tcp_keepalives_idle = 60`, `tcp_keepalives_interval = 10`, `tcp_keepalives_count = 6`.
- Both connection strings: `Tcp Keepalive=true;Tcp Keepalive Time=60;Tcp Keepalive Interval=10`.

[Running several hosts as a cluster](../../../docs/host-feeds/clustering.md) explains these settings and how to roll out a new
version. The [endurance test](../../../tools/endurance/README.md) runs this setup and breaks it.

## Build

[Build the image from your checkout](../README.md#build-essentials-from-your-checkout). `settings/appsettings.json` and `settings/appsettings.Production.json` layer onto the
Foundation settings at image build time. The runtime and migration CLI both see them in the standard files.

Nuplane admits each curated archive using its version and SHA-512 lock. The writable watched `/app/packages`
directory accepts separately selected add-ons. The baked cache supplies the curated manifest.
