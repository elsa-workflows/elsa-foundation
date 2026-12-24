# Running Elsa.Workbench in Docker

**What this covers:** the Workbench container image and the `docker/compose/` reference stack, which runs **PostgreSQL + Elsa.Workbench + Elsa Studio** with everything saved in PostgreSQL. The Workbench is a development and demo host, not the shipped Elsa product.

> Just want to run the prebuilt images from Docker Hub with plain `docker run` (no checkout, no
> build)? See the [Docker Hub quickstart](docker-hub-quickstart.md), which also covers supplying a
> custom `shells.json` and how Studio feature toggles are persisted.

For a server composed from NuGet packages, see [Foundation server image profiles](../docker/profiles/README.md) for Essentials, Elsa 3 import and custom image builds. Existing classic Full deployments use the [archived Full profile](../docker/profiles/full-compatibility.md).

| File | What it is |
|---|---|
| `server/apps/Elsa.Workbench.Host/Dockerfile` | The image: multi-stage, `net10.0`, non-root, port 8080 |
| `docker/compose/docker-compose.yml` | The reference stack |
| `docker/compose/elsa-workbench.shells.json` | The curated demo composition the stack mounts |

The repo default `server/apps/Elsa.Workbench.Host/shells.json` (SQLite) is intentionally left untouched; the compose stack mounts its own `shells.json` instead.

## Run the reference stack

Follow the [full-stack Compose quickstart](../docker/compose/README.md#3-full-stack--add-elsa-studio)
to generate Studio's frontend assets and build the Workbench and Studio images.

| Service      | URL                     | Notes                                   |
|--------------|-------------------------|-----------------------------------------|
| Elsa.Workbench  | http://localhost:13000  | Root path returns `{"status":"Healthy"}`|
| Elsa Studio  | http://localhost:14000  | Management UI (React). Sign in as `admin` / `Password123!`. |
| PostgreSQL   | localhost:5432          | user/pw/db: `elsa` / `elsa` / `elsa`    |

Run the Compose commands below from `docker/compose/`. The first command starts Workbench and PostgreSQL.

```bash
docker compose up --build        # postgres + elsa-workbench only
```

Prove persistence actually hits Postgres:

```bash
docker compose exec postgres psql -U elsa -d elsa -c '\dt'
# -> the EF module tables, plus one __EFMigrationsHistory_* table per module
docker compose exec postgres psql -U elsa -d elsa \
  -c "SELECT tablename FROM pg_tables WHERE tablename LIKE '__EFMigrationsHistory%';"
```

Tear down (including volumes):

```bash
docker compose --profile studio down -v
```

## Connecting Elsa Studio

To build Studio on its own, follow the [Studio source build instructions](../studio/docs/docker.md#build-from-source).

Studio wiring (see `docker-compose.yml`):

- **`Studio__BackendBaseUrl` must be reachable from the browser**, for example `http://localhost:13000`.
  The Studio client reads it from `GET /studio-runtime.js` and uses it to call the backend.
- **`Studio__BackendModuleManagementApiKey` must equal the server's `Elsa__ModuleManagement__ApiKey`.**
  This is the Elsa host management key, and it stays server-side in the Studio container — it is
  never published to the browser. Browser-facing host-control reads (module management, Extension
  Builder) go through the Studio management bridge, which attaches the key when calling the
  backend (see ADR 0037).
- The server's CORS policy must allow the Studio published origin (`Cors__AllowedOrigins__0`).

## Troubleshooting

- **`/health/ready` returns `503 shell_activation_failed`, and the log shows "SeedAdminUserName is configured
  but SeedAdminPassword is not"** — the container runs in `Production` without the seed password. Set
  `CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword`.
  Setting it in a mounted `shells.json` has no effect, because `shells.Production.json` blanks it.
- **`/health/ready` returns `503 shell_activation_failed`, and the log shows "No signing key is configured for
  the OpenIddict identity module"** (or "must be a base64-encoded PKCS#8 RSA private key") — set
  `CShells__Shells__default__Features__FoundationIdentityOpenIddict__SigningKey` to a valid key (see
  [Environment variables](#environment-variables)).
- **`/` returns 500 with `FeatureNotFoundException: WorkflowsRuntimeResumption`** — a mounted shell
  requests a classic workflow feature. Open that deployment with its [matching classic image and settings](#workbench-mixed-preview-compatibility).
  The stock Actor shell uses `WorkflowsRuntimeKernelHosting` and `WorkflowsRuntimeKernelRetainedApi`.
- **`Npgsql … Failed to connect to 127.0.0.1:5432`** — the feature fell back to its default
  connection string, meaning `ConnectionString` did not bind. Ensure it is a **top-level** property
  on the feature section (not nested under `Options`).
- **Studio shows connection/timeout errors to the backend** — `Studio__BackendBaseUrl` is not
  reachable from the browser, or the server's CORS policy does not allow the Studio origin.

## Reference

### Building the image on its own

The build context **must be the repository root** — the project references span the whole source
tree and the build needs repo-root `Directory.Packages.props`, the `.slnx`, and a NuGet config.

```bash
docker build -f server/apps/Elsa.Workbench.Host/Dockerfile -t elsa-workbench:local .
docker run --rm -p 13000:8080 \
  -v elsa-workbench-data:/app/data \
  -e Elsa__Persistence__EntityFramework__Migrate__Policy=AutoMigrate \
  -e CShells__Shells__default__Features__WorkflowsRuntimeKernelHosting__SqlitePath=/app/data/elsa-workbench-actors.db \
  -e "ConnectionStrings__Elsa=Data Source=/app/data/elsa.db" \
  -e Elsa__DataProtection__EntityFrameworkCore__Enabled=true \
  -e "Elsa__DataProtection__EntityFrameworkCore__ConnectionString=Data Source=/app/data/data-protection.db" \
  -e CShells__Shells__default__Features__WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey=elsa-docker-demo-recovery-continuation-key \
  -e CShells__Shells__default__Features__Secrets__EncryptionKey=elsa-docker-demo-secrets-encryption-key \
  -e 'CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword=Password123!' \
  -e "CShells__Shells__default__Features__FoundationIdentityOpenIddict__SigningKey=$(openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 | openssl pkcs8 -topk8 -nocrypt -outform DER | base64)" \
  elsa-workbench:local
```

With no `ASPNETCORE_ENVIRONMENT` the container runs as `Production`. The example supplies the retained
Runtime recovery signing key and the two identity secrets. It puts the Actor and platform SQLite databases
and Data Protection key ring on a named volume and enables demo migrations on startup. See [Environment variables](#environment-variables).


### A fatal startup error ends the container

The Workbench and Foundation host images run the host under [tini](https://github.com/krallin/tini) as PID 1 (`ENTRYPOINT ["tini", "--", "dotnet", ...]`). Without an init process, `dotnet` as PID 1 did not exit after a fatal startup exception: #2084 saw it run on for over 10 minutes, using CPU, while an orchestrator reported the container as running. Under tini it exited with code 134 in about 2 seconds. That is why a refusal to start, such as a host-version refusal, ends the container and a restart policy or orchestrator sees a crash loop.

To check a built image, make the startup fail on purpose and read the exit code. It needs no `--init` flag and should be non-zero within seconds:

```bash
docker run --rm -e ASPNETCORE_URLS=http://+:notaport elsa-workbench:local; echo "exit code: $?"
# -> the startup exception, then: exit code: 134
```

The Foundation host image has the same entry point, so the same check applies to it.

### Building with release package versions

That is a source build, as `docker compose up --build` is: the image records its Elsa packages at their
line's dev version, and Nuplane does not check a feed package's Elsa dependencies against the ones it shares.
The images CI publishes from main are built with the exact package versions the Packages workflow computed for
that commit - `.github/workflows/docker.yml`'s `versions` job downloads that run's `elsa-foundation-nuget-packages`
artifact rather than planning again, so a queued image build never races Packages' own plan and write-back to
`publish-state` (spec 150 FR-020, #2084). It refuses to build if main has moved past that commit, since the
builder can only build the branch's current tip. The images refuse a feed package that needs a newer shared Elsa
package than they carry ([Foundation host feeds](host-feeds/pinning-and-closures.md#why-a-declared-dependency-can-go-missing)).
To build one locally, compute the versions and pass them as the `ELSA_PACKAGE_VERSIONS` build arg, gzipped and
base64-encoded as `.github/workflows/docker.yml`'s `versions` job encodes the file it downloads:

```bash
dotnet run --project tools/versioning/Elsa.Versioning.Publisher -- \
  plan --ref refs/heads/main --commit HEAD --output /tmp/elsa-versions
docker build -f server/apps/Elsa.Workbench.Host/Dockerfile -t elsa-workbench:local \
  --build-arg ELSA_PACKAGE_VERSIONS="$(gzip -9n < /tmp/elsa-versions/package-versions.props | base64 | tr -d '\n')" .
```


### What is in the image

| Property | Value |
|---|---|
| Build / run base | `mcr.microsoft.com/dotnet/sdk:10.0` / `mcr.microsoft.com/dotnet/aspnet:10.0` |
| User | the base image's non-root `$APP_UID` |
| Init | `tini` as PID 1 (see [A fatal startup error ends the container](#a-fatal-startup-error-ends-the-container)) |
| Port | `8080` (`ASPNETCORE_URLS=http://+:8080`) |
| Health check | HTTP `HEALTHCHECK` against `/` (curl is installed for this only) |
| Writable folders | `/app/packages`, `/app/.nuplane`, `/app/.elsa` (and `/app/data`, see Mounts) |

### NuGet restore in a clean container

The build restores against the repo-root `NuGet.config` directly (no
`--configfile` override). Its `packageSourceMapping` maps every package the
solution uses — including third-party transitives such as FastEndpoints,
JetBrains.Annotations, Polly, `NuGet.*`, and `SQLitePCLRaw.*` — to an explicit
source, so restore is fully self-contained and needs no user-level
`~/.nuget/NuGet/NuGet.Config` fallback. Preview packages (CShells, Nuplane,
Elsa.Platform) map narrowly to their feedz.io feeds; everything else
maps to nuget.org. All feeds are public (no auth).

### Configuration

Configuration layers, lowest to highest precedence: `appsettings.json` → `shells.json` (baked in, or
mounted) → `shells.{Environment}.json` → the selected Production profile overlay → environment variables.
In Production the stock Actor shell loads `shells.Actor.Production.json`, which clears the development
recovery signing key. Standard .NET double-underscore (`__`) environment keys override config paths.

#### Environment variables

| Variable | Purpose | Compose value |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | Hosting environment | `Production` |
| `ASPNETCORE_URLS` | Kestrel bind (already set in the image) | `http://+:8080` |
| `Elsa__ModuleManagement__ApiKey` | The Elsa host management key the server accepts on its `/_elsa/module-management` API (header `X-Elsa-Module-Management-Key`). Server-side only — the browser never sees or sends it. **Must match** Studio's `Studio__BackendModuleManagementApiKey`. | `elsa-docker-demo-key` |
| `Cors__AllowedOrigins__0`, `__1`, … | Browser origins allowed by the `ElsaStudio` CORS policy. The Studio container's **published host origin** must be listed. | `http://localhost:14000` |
| `CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__0`, `__1`, … | Origins the development login provider may redirect back to after sign-in. Add the Studio origin when Studio is hosted separately from the backend. | `http://localhost:14000` |
| `CShells__Shells__default__Features__WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey` | HMAC key for retained Runtime recovery continuations. It must have at least 32 UTF-8 bytes and be identical on every node. The stock default shell requires it in Production. | `elsa-docker-demo-recovery-continuation-key` |
| `CShells__Shells__default__Features__WorkflowsRuntimeKernelHosting__SqlitePath` | Dedicated Actor SQLite database file. Put it on a persistent volume in containers running the SQLite composition. | `/app/data/elsa-workbench-actors.db` in the image stack |
| `CShells__Shells__default__Features__WorkflowsRuntimeKernelHosting__PostgresConnectionString` | Dedicated Actor Foundation database connection in the PostgreSQL composition. | `Host=postgres;Port=5432;Database=elsa_actors;Username=elsa;Password=elsa` in the source stack |
| `CShells__Shells__default__Features__Secrets__EncryptionKey` | Key the Secrets module encrypts stored secret values with. `shells.Production.json` blanks the development value committed in `shells.json`, so a Production container must supply it. Without it the shell still activates, but an encrypted secret cannot be stored. Use the same value on every node, and read [Secrets master-key rotation](secrets-key-rotation.md) before changing it. | `elsa-docker-demo-secrets-encryption-key` |
| `CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword` | Password for the `admin` account that `shells.Production.json` seeds. The overlay blanks it, and a seed username without a password fails default shell activation (`/health/ready` returns `503 shell_activation_failed`). | `Password123!` |
| `CShells__Shells__default__Features__FoundationIdentityOpenIddict__SigningKey` | Base64 PKCS#8 RSA private key that signs access tokens; whitespace in the value is ignored. The overlay turns off OpenIddict development mode, so without a usable key the default shell fails activation (`/health/ready` returns `503 shell_activation_failed`). See [identity configuration](reference/identity-configuration.md#foundationidentityopeniddict). | a demo key committed in the compose files |
| `ConnectionStrings__Elsa` | The relational connection every EF module falls back to **except** OpenTelemetry and the Elsa 3 import lane, which look for `ConnectionStrings__ElsaOpenTelemetry` and `ConnectionStrings__ElsaElsa3Import` unless the feature names a connection — see [Demo persistence composition](#demo-persistence-composition). A feature that names its own `ConnectionString` takes precedence. | `Data Source=/app/data/elsa.db` in the image stack, `Host=postgres;Port=5432;Database=elsa;Username=elsa;Password=elsa` in the source stack |
| `Elsa__Persistence__EntityFramework__Schema` | Optional database schema for every EF module's tables and history tables, for a deployment that shares a database with an application owning the default schema. Applied on SQL Server and PostgreSQL, ignored on SQLite, **refused on MySQL** — see below. | *(unset: the provider's own default)* |
| `Elsa__DataProtection__EntityFrameworkCore__Enabled`, `…__Provider` | Keep the Data Protection key ring — what the sign-in cookie and the antiforgery tokens are protected with — in the platform database, so it survives the container and is shared by every container on that database. Connects through `ConnectionStrings__Elsa` unless `…__ConnectionString` or `…__ConnectionName` names another. See [Data Protection keys](#data-protection-keys). | `true`, `PostgreSql` |
| `Elsa__DataProtection__Certificate__Path`, `…__Password` | A PKCS#12 certificate, the same on every container, that encrypts the keys at rest. Mount the file as a secret; the password is a secret too. | *(unset: the keys are stored unencrypted, which the container warns about as it starts)* |
| `Elsa__DataProtection__ApplicationName` | The name every protected payload is bound to: the same on every container of one deployment, distinct for a deployment that must not read another's payloads. See [Data Protection keys](#data-protection-keys). | *(unset: `Elsa`)* |

`Cors:AllowedOrigins` defaults (in `appsettings.json`) are localhost dev values for running the
server outside Docker; the compose file adds the Studio container origin.

#### Mounts

| Container path | Purpose |
|---|---|
| `/app/shells.json` (ro) | Shell composition. The compose stack mounts `elsa-workbench.shells.json`. |
| `/app/packages` | Nuplane directory feed — drop `.nupkg` activity/extension packages here to load them at runtime (watched). Backed by a named volume in compose. |
| `/app/workflow-definitions` (ro) | Workflow definition JSON files deployed at startup by the `JsonWorkflowReconciliation` feature (`FolderPath` + optional `PublishOnReconcile`). Path is conventional — it is whatever the feature's `FolderPath` points at. See [Deploying workflow definitions from files](docker-hub-quickstart.md#deploying-workflow-definitions-from-files). |
| `/app/data` | SQLite files meant to outlive the container; the image creates it writable by its runtime user. The published-images stack puts the Actor database, shared platform database, and Data Protection key ring on the `elsa-data` volume there. See [Data Protection keys](#data-protection-keys). |

### Data Protection keys

ASP.NET Core Data Protection signs and encrypts the sign-in cookie and the antiforgery tokens. Its key ring is the
host's, composed once on the host container and shared with every shell. Without configuration ASP.NET Core keeps it
in the runtime user's home directory inside the container, which no volume covers. Two things then fail:

- **A recreated container signs everyone out.** It starts with an empty key ring, so every cookie the old one issued is
  refused.
- **Two containers behind one load balancer refuse each other's cookies.** Without sticky sessions, a sign-in on one
  container fails on the next request that reaches the other, and so does a form post's antiforgery check.

The reference stack keeps the key ring in its PostgreSQL database instead (`Elsa__DataProtection__EntityFrameworkCore__Enabled`
in `docker-compose.yml`), in the `elsa_data_protection_keys` table of the `DataProtection.Keys` EF module. Every container
on that database then reads one key ring under one application name, `Elsa` unless `Elsa__DataProtection__ApplicationName`
says otherwise, whatever directory it runs from:

```yaml
Elsa__DataProtection__EntityFrameworkCore__Enabled: "true"
Elsa__DataProtection__EntityFrameworkCore__Provider: PostgreSql      # the engine ConnectionStrings__Elsa reaches
Elsa__DataProtection__Certificate__Path: /run/secrets/data-protection.pfx
Elsa__DataProtection__Certificate__Password: "…"                     # a secret, like the certificate
```

- **Encrypt the keys at rest.** Without a certificate each key's secret is stored as written, so whoever can read the
  table can forge a sign-in; the container warns about that every time it starts. Give every container the same
  PKCS#12 certificate with its private key. A relative path is read from the content root, `/app`. A certificate that
  cannot be loaded, or holds no private key, stops the container at startup, naming the key.
- **Migrations.** The key table is an EF module of its own. Under `AutoMigrate`, as in the compose stacks, the container
  creates it as it starts; under `Validate` it refuses to start until `dotnet elsa persistence apply --modules DataProtection.Keys`
  has created it, like any other module.
- **Half a configuration is refused.** Settings under `Elsa__DataProtection__EntityFrameworkCore__` without `Enabled`, and
  a certificate without the key store, stop the container at startup, naming the key.
- **A cluster without it is warned about.** A host that enables durable cluster membership but keeps its key ring to
  itself logs a warning as it starts, naming the switch to set. It still starts: a cluster whose features sign nobody in
  has nothing to share.
- **Separate deployments need separate names or separate stores.** The key table records no application, so two
  deployments that share a database, or containers that share a mounted home directory without the key store, read each
  other's cookies when their application names match. Give a deployment that must stay apart, staging beside
  production say, its own `Elsa__DataProtection__ApplicationName`, its own database, or both.
- **Upgrading signs everyone out once.** Images built before the application name was fixed named it after the content
  root, so the cookies and antiforgery tokens they issued are refused by the upgraded container: users sign in again.
  Changing the application name later does the same.

The published-images stack (`docker-compose.images.yml` and the `docker run` examples) keeps
the Actor database, shared platform database, and key ring as three SQLite files on the
`elsa-data` volume. The shared database holds the executable material, pins, and scopes the Actor
database relies on after restart. It also keeps the identity store. Files with their own connection
strings outside `/app/data`, such as diagnostics and Studio dashboards, are container-local.

```yaml
CShells__Shells__default__Features__WorkflowsRuntimeKernelHosting__SqlitePath: /app/data/elsa-workbench-actors.db
ConnectionStrings__Elsa: "Data Source=/app/data/elsa.db"
Elsa__DataProtection__EntityFrameworkCore__Enabled: "true"
Elsa__DataProtection__EntityFrameworkCore__ConnectionString: "Data Source=/app/data/data-protection.db"
volumes:
  - elsa-data:/app/data
```

All three files survive container recreation while the named volume exists. For deployments
using a container-local `/app/elsa.db`, preserve that database before replacing the existing
container if you still need its data.

- **The volume needs an image built after #2191,** which creates `/app/data` owned by the image's `$APP_UID` (1654).
  With an older image, Docker creates the volume's root owned by root, and the container cannot write its key store.
  Pull the newer image (`docker pull elsaworkflows/elsa-workbench:latest`), or give the volume to `$APP_UID` once before
  starting: `docker run --rm --user root --entrypoint chown -v elsa-data:/app/data elsaworkflows/elsa-workbench:latest 1654:1654 /app/data`
  (with Compose: `docker compose -f docker-compose.images.yml run --rm --no-deps --user root --entrypoint chown elsa-workbench 1654:1654 /app/data`).

These stacks migrate as they start
(`Elsa__Persistence__EntityFramework__Migrate__Policy=AutoMigrate`). Under the image's own `Validate` policy a container
on an empty volume exits as it starts, with `EfPendingMigrationsException: EF module 'DataProtection.Keys' has pending
migrations`, until the table exists: run `dotnet elsa persistence apply --host "<host directory>" --modules
DataProtection.Keys --provider Sqlite --connection-env ELSA_EF_CONNECTION` against that file first, or set the policy.

### Demo persistence composition

`docker/compose/elsa-workbench.shells.json` swaps the repo default (SQLite) for PostgreSQL:

- Almost every EF module sets `"Provider": "PostgreSql"` and falls back to the one `ConnectionStrings:Elsa`
  connection, which `docker-compose.yml` supplies as `ConnectionStrings__Elsa`. A module can override
  its own connection with a top-level `ConnectionString` property on its feature section — but two
  features share one context and must be changed together: `IdentityIamEntityFrameworkCore` and
  `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore` both bind `IdentityIamDbContext`, and
  registering them with different provider, connection, schema or pooling settings fails activation with
  *"Identity IAM EF persistence is already registered with different options"*.

  Two modules do **not** fall back to `ConnectionStrings:Elsa`: OpenTelemetry looks for
  `ConnectionStrings:ElsaOpenTelemetry` and the Elsa 3 import lane for `ConnectionStrings:ElsaElsa3Import`.
  A composition that supplies only the shared connection therefore has to say which connection those
  modules use — the demo composition gives `DiagnosticsOpenTelemetryEntityFrameworkCore` a
  `"ConnectionName": "Elsa"` — or the shell fails activation with *"EF requires ConnectionString or
  ConnectionName, or ConnectionStrings:ElsaOpenTelemetry, for a non-Sqlite provider"*.

- A feature the image's `shells.Production.json` composes, rather than the mounted `shells.json`, gets no
  provider from that overlay and so keeps the `Sqlite` default every EF feature class declares — while
  still resolving `ConnectionStrings:Elsa`, which here holds a PostgreSQL connection string that SQLite
  cannot open. The three EF identity stores the overlay adds are therefore also listed in the demo
  composition, purely to set `"Provider": "PostgreSql"` on them.

  `CommittedCompositionConnectionTests` resolves the EF features of every committed composition through
  the real resolver, so both of these fail in CI rather than at `docker compose up`. A feature it cannot
  see would be skipped rather than checked, so it also fails when a composed `*EntityFrameworkCore*` entry
  is missing from the catalog it scans out of source.

- The stack leaves `Elsa__Persistence__EntityFramework__Schema` unset, so Elsa's tables land in the
  provider's default schema (`public` on PostgreSQL). Setting it puts every module's tables, and every
  module's own `__EFMigrationsHistory_<Module>` table, in that schema instead; EF creates the schema on
  the first migration. A single module can override it with a `Schema` property on its feature section.
  **On MySQL the setting is refused**, because a MySQL schema *is* a database rather than a namespace
  inside one: name the database in the connection string (`Database=elsa`) instead. The refusal is
  deliberate — `MySql.EntityFrameworkCore` also emits `CREATE DATABASE IF NOT EXISTS …` with no
  statement terminator before its `CREATE TABLE` when a schema is set, so the first migration would fail
  against the server anyway.

- Every EF module migrates its own schema at shell activation. That is the `AutoMigrate` default; a
  deployment whose pipeline applies migrations out of process (`tools/ef/module-migrate.sh`) sets
  `Elsa__Persistence__EntityFramework__Migrate__Policy=Validate` instead, and the container then refuses
  to start against a database that is behind rather than changing it.

- Workflows design, activities design, publishing and retained Runtime metadata use EF modules in
  the platform database. The Actor Foundation owns the separate `elsa_actors` database, which the
  source Compose stack creates before Workbench starts. Its EF module, `ActorFoundation`, creates the tables under the
  same migration policy. It uses the default schema of its connection: `Elsa__Persistence__EntityFramework__Schema` does
  not move it. Apply its migrations with `--modules ActorFoundation`, its own connection and no `--schema`; `--all` and
  `--from-host` leave it out and say so.

- The stock Actor Production overlay clears the development recovery continuation signing key.
  Supply `WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence.RecoveryContinuationSigningKey`
  through the environment variable listed above. Without it, `/health/ready` reports
  `shell_activation_failed`. Use the same key on every node serving recovery pages.

- `DiagnosticsOpenTelemetryEntityFrameworkCore` and `DiagnosticsStructuredLogsEntityFrameworkCore`
  persist OpenTelemetry and structured logs on the same database, and `SecretsEntityFrameworkCore`
  holds the secrets lane. The dashboard projection feature
  is enabled explicitly so run-health and portfolio queries do not fall back to unavailable/in-memory sources.

### Workbench mixed-preview compatibility

Current Workbench runs workflows through the stock Actor shell. Restart the process to change the
Actor shell configuration. A refused live replacement leaves the active owner serving. It refuses an enabled
`Elsa:CorePreview:Enabled` setting before opening a store. Deployments with that setting must
drain their previous mixed Workbench on its matching immutable image, shell file and config.
The verified mixed Workbench image is
`elsaworkflows/elsa-workbench@sha256:f636daf45f0be85b7caa0c0b87792ba9b4c582518f0433e1b13afebcd36070aa`
for Linux AMD64 and ARM64. Use an earlier deployment's own digest if it was already pinned.
Pause new workflow ingress and recurring producers, and let the previous host settle runs already
committed to it. Keep its Actor and Runtime databases, executable artifacts, volumes and signing
keys together for history and replay. Only the earlier owner should open its Actor store.

Remove the mixed-preview setting when ready to start stock Workbench. Use a fresh dedicated Actor
database. Keep Runtime control separate from Actor storage. If earlier work still needs its own
delivery service, give stock Workbench a new Runtime control database as well. The
[Essentials workflow execution guidance](../docker/profiles/essentials/README.md#workflow-execution)
describes the storage boundary and cutover sequence.

Open an explicitly mounted classic shell with its matching immutable Workbench image and configuration.
Keep its `WorkflowsRuntimeEntityFrameworkCore` recovery and hierarchy signing keys with that deployment.
Current Workbench refuses the classic Runtime API and persistence selectors before opening a store.
Keep the matching classic deployment for prior opt-ins such as workflow Decisions, Agent human review,
ETL and Rules workflow waits, classic dispatch, JSON artifact import, reference cleanup and engine tracing.
The stock Workbench keeps the independent Decision, Agent authoring, ETL, Rules and OpenTelemetry modules.

For the historical apphost witnesses, build both Workbench and the Native runner from the same
checkout. Pass the checkout as the second argument after the configuration to the scripts in
`tools/ci/actor-foundation`:

- `check-workbench-core-preview.sh` uses `9e10496bb837b4ce66b0e9d7b1aca6340a0d06b3` for the final mixed apphost.
- `check-workbench-core-preview-reads.sh` uses `23a7c4a718363bc4f60886426551f189ecc95505` for the earlier diagnostic API.

Use both executables from the selected checkout when calling a historical Native runner mode directly.
