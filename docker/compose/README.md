# Docker quickstart

Choose one path below: run published Workbench and Studio images without a checkout, or build the
PostgreSQL reference stack from source. You need Docker Engine with the Compose v2 plugin.

The published-image path can run from a new empty directory. For the source-build paths, clone this
repository first and run commands from its `docker/compose` directory. Multi-line shell examples on
this page use Bash; the published-image download also includes a Windows PowerShell command.

Three ways to run, fastest first:

- **Published images** — pull `elsaworkflows/elsa-workbench` + `elsaworkflows/elsa-studio` from Docker
  Hub and run them; no clone, no build. See [Quick start — published images](#quick-start--published-images-no-clone-or-build)
  right below. Best for just trying the stack.
- **Fast path (build)** — Postgres + Elsa.Workbench only, built from this repo. Good for API/backend work.
- **Full stack (build)** — adds Studio Workbench, built from the same checkout.

> This is a quickstart. For the full container/image reference — the complete environment-variable
> surface, mounts, the demo persistence composition, and troubleshooting — see
> [`docs/docker.md`](../../docs/docker.md).

---

## Quick start — published images (no clone or build)

CI publishes two images to Docker Hub — **`elsaworkflows/elsa-workbench`** and
**`elsaworkflows/elsa-studio`**. Every push to `main` publishes three tags: `latest`,
`4.0.0-preview.<n>` (`<n>` is the CI run number, so it increments but is not contiguous), and
`sha-<short-commit>`. There are no `4` / `4.0` / `4.0.0` release tags yet — Elsa 4 is pre-release.
Run the whole stack straight from these images.

> `elsaworkflows/elsa-studio` runs the Studio Essentials profile, which pairs with `elsaworkflows/elsa-essentials-host`.
> Against Workbench it shows the screens of the curated modules. The Studio app with every module compiled in publishes as
> `elsaworkflows/elsa-studio-workbench`, and the bare shell publishes as `elsaworkflows/elsa-studio-foundation`.
> See [Studio Docker](../../studio/docs/docker.md).

For a pinned, isolated check that Studio can create and run a workflow against Workbench, see
[Verify the published Studio–Workbench pair](../../docs/contributing/published-image-pair.md).

> The image stack keeps the Actor database, the shared Elsa platform database, and the Data
> Protection key ring on the `elsa-data` volume. Keep the volume across container recreations
> so Actor state and its publication material survive together. Separately configured SQLite
> files, such as diagnostics and Studio dashboards, stay in the container.
> See [Data Protection keys](../../docs/docker.md#data-protection-keys).
>
> The `elsa-data` volume needs an image built after #2191, which creates `/app/data` owned by the
> image's `$APP_UID` (1654). With an older image the volume starts out owned by root and the container
> cannot write to it: pull the newer image, or give the volume to `$APP_UID` once before the first start.
> With Compose, use the same project name and file as your startup command below (replace `elsa-demo`
> if you chose another name): `docker compose -p elsa-demo -f docker-compose.images.yml run --rm --no-deps --user root --entrypoint chown elsa-workbench 1654:1654 /app/data`;
> with the Docker CLI: `docker run --rm --user root --entrypoint chown -v elsa-data:/app/data elsaworkflows/elsa-workbench:latest 1654:1654 /app/data`.

### With Docker Compose

From a new empty directory, download the Compose file. On macOS/Linux:

```bash
curl -fLO https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/main/docker/compose/docker-compose.images.yml
```

On Windows PowerShell:

```powershell
curl.exe -fLO https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/main/docker/compose/docker-compose.images.yml
```

Use unused ports `13000` and `14000` and a unique Compose project name. For a local-only demo, change
both port mappings in the downloaded file to `127.0.0.1:13000:8080` and `127.0.0.1:14000:8080`.
Then, in either shell:

```bash
docker compose -p elsa-demo -f docker-compose.images.yml up
```

Replace `elsa-demo` if that project name is already in use. Keep the same project name and file for
later commands. Stop this stack with Ctrl+C, then remove its containers with
`docker compose -p elsa-demo -f docker-compose.images.yml down`. Add `--volumes` only when you intend
to discard this demo's stored data as well.

### Import an Elsa 3 definition in Studio

Use the [optional Elsa 3 import override](docker-compose.elsa3-import.yml) with the published-image
Compose file. It selects the Studio Workbench image and enables the import modules on the Workbench
server. The Workbench release must include the import modules, and Studio must support saving the
import as drafts. Use the image digests from the [verified candidate manifest](https://github.com/elsa-workflows/elsa-foundation/issues/2085#issuecomment-7241857355).
The default `:latest` tags can
resolve to an earlier pair.

Download both files:

```bash
curl -fLO https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/main/docker/compose/docker-compose.images.yml
curl -fLO https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/main/docker/compose/docker-compose.elsa3-import.yml
```

Pin Workbench in the base file and Studio Workbench in the override by digest. Bind both published
ports to loopback as above and use the **same** unique project name for every command:

```bash
docker compose -p elsa-import -f docker-compose.images.yml -f docker-compose.elsa3-import.yml config --quiet
docker compose -p elsa-import -f docker-compose.images.yml -f docker-compose.elsa3-import.yml up --detach
```

Sign in to Studio as usual. Open **Library → Import from Elsa 3**, upload the export, and review its
diagnostics and required dependencies before saving editable drafts. The import and workflow design
modules use the same Workbench database. Keep its named data volume when replacing the container.
Existing Elsa 3 instances continue on Elsa 3. This process imports definitions and the supported
dependencies they need.

Use both Compose files for `down` as well. The standalone [Elsa 3 import image](../profiles/README.md#use-a-released-profile)
serves the import API. Use the Workbench override for the authenticated Studio journey.

### With the Docker CLI

The following alternative uses Bash and OpenSSL. Before running it, check that the container names
`elsa-workbench` and `elsa-studio`, volumes `elsa-workbench-packages` and `elsa-data`, and ports `13000`
and `14000` are unused. Start the server, then Studio pointed at it:

```bash
# Elsa.Workbench uses SQLite. elsa-workbench-packages holds the Nuplane feed.
# elsa-data holds the Actor and platform databases and the Data Protection key ring.
# DEMO ONLY: Migrate__Policy=AutoMigrate applies the migrations as the container starts, as the compose file does.
# Real production keeps the image's default Validate policy and applies them first (see below the example).
# The demo supplies the retained Runtime recovery signing key, Secrets key, admin password,
# and an access-token signing key (generated using openssl).
docker run -d --name elsa-workbench \
  -p 127.0.0.1:13000:8080 \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -e Elsa__Persistence__EntityFramework__Migrate__Policy=AutoMigrate \
  -e Elsa__ModuleManagement__ApiKey=elsa-docker-demo-key \
  -e Cors__AllowedOrigins__0=http://localhost:14000 \
  -e CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__0=http://localhost:14000 \
  -e Elsa__DataProtection__EntityFrameworkCore__Enabled=true \
  -e "Elsa__DataProtection__EntityFrameworkCore__ConnectionString=Data Source=/app/data/data-protection.db" \
  -e CShells__Shells__default__Features__WorkflowsRuntimeKernelHosting__SqlitePath=/app/data/elsa-workbench-actors.db \
  -e "ConnectionStrings__Elsa=Data Source=/app/data/elsa.db" \
  -e CShells__Shells__default__Features__WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey=elsa-docker-demo-recovery-continuation-key \
  -e CShells__Shells__default__Features__Secrets__EncryptionKey=elsa-docker-demo-secrets-encryption-key \
  -e 'CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword=Password123!' \
  -e "CShells__Shells__default__Features__FoundationIdentityOpenIddict__SigningKey=$(openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 | openssl pkcs8 -topk8 -nocrypt -outform DER | base64)" \
  -v elsa-workbench-packages:/app/packages \
  -v elsa-data:/app/data \
  elsaworkflows/elsa-workbench:latest

# Elsa Studio, pointed at the server backend
docker run -d --name elsa-studio \
  -p 127.0.0.1:14000:8080 \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -e Studio__BackendBaseUrl=http://localhost:13000 \
  -e Studio__BackendModuleManagementApiKey=elsa-docker-demo-key \
  elsaworkflows/elsa-studio:latest
```

Then open **http://localhost:14000** (Studio); it calls **http://localhost:13000** (the server).
Sign in as `admin` / `Password123!`.

`Elsa__Persistence__EntityFramework__Migrate__Policy=AutoMigrate` is **demo-only**: it is what keeps this example
runnable against an empty volume. Real production leaves it out, so the image's Production settings apply their default
`Validate` policy, and applies the migrations out of process before the container starts, as a deployment pipeline does:
`dotnet elsa persistence apply --host "<host directory>" --modules DataProtection.Keys --provider Sqlite --connection-env ELSA_EF_CONNECTION`,
where `ELSA_EF_CONNECTION` reaches the same database file. Under `Validate`, a container on an empty `elsa-data` volume
exits as it starts with `EfPendingMigrationsException: EF module 'DataProtection.Keys' has pending migrations`, naming
that command (see [`docs/docker.md`](../../docs/docker.md#data-protection-keys)).

The workflow engine keeps its tables in its own database, `/app/data/elsa-workbench-actors.db` here, and needs a run of its own:
`dotnet elsa persistence apply --host "<host directory>" --modules ActorFoundation --provider Sqlite --connection-env ELSA_ENGINE_CONNECTION`,
where `ELSA_ENGINE_CONNECTION` reaches that file. Leave `--schema` out: the engine uses the default schema of its connection.
`--all` and `--from-host` leave the engine out and say so. Without this step the host refuses to start.

### Pointing Studio at the server backend

Four environment variables wire the two containers together (double-underscore = config nesting):

| Setting | On | Value | Why |
|---|---|---|---|
| `Studio__BackendBaseUrl` | Studio | `http://localhost:13000` | Backend URL the Studio client calls. It runs **in the browser**, so this must be the server's **host-reachable** URL — *not* the compose service name `http://elsa-workbench:8080`, which only resolves inside the Docker network. |
| `Studio__BackendModuleManagementApiKey` | Studio | `elsa-docker-demo-key` | The Elsa host management key the Studio management bridge attaches server-side when calling the server's module-management API. Never sent to the browser. **Must match** the server key below. |
| `Elsa__ModuleManagement__ApiKey` | Server | `elsa-docker-demo-key` | The Elsa host management key the server accepts. |
| `Cors__AllowedOrigins__0` | Server | `http://localhost:14000` | Lets the browser (served from Studio's origin) call the server cross-origin. |

To pin instead of tracking `latest`, use a preview or commit tag —
`elsaworkflows/elsa-workbench:4.0.0-preview.471` or `:sha-2e7dbf0`. The two images are versioned
independently (they are built by separate pipelines), so their run numbers do not line up; pick each
one from its own [Docker Hub tag list](https://hub.docker.com/r/elsaworkflows/elsa-workbench/tags).
Demo credentials and the demo-only warning are the same as the [table in section 4](#4-services-ports-and-demo-credentials).

> ⚠️ `elsa-docker-demo-key`, the `admin` password, the signing keys committed in the compose files, and
> the wide-open CORS origin are **demo-only**. Change the management key on both sides, replace the identity
> secrets (see [Identity in Production](#identity-in-production)) and the recovery continuation signing key,
> and scope CORS before exposing this anywhere. In `Production` the server's default shell refuses to activate
> without the recovery key or the identity secrets (see [`docs/docker.md`](../../docs/docker.md#environment-variables)).

---

## 1. Prerequisites

- **Docker Engine** with the **Compose v2** plugin (`docker compose ...`, not the legacy
  `docker-compose`). Check with:

  ```bash
  docker --version
  docker compose version
  ```

- **For the full stack:** Use Node.js 22.13 or later and pnpm to build the Studio frontend in this checkout.
- **No credentials required.** All NuGet feeds used by the image builds are public, so the builds
  work on a clean machine with no `~/.nuget` setup.

The first build downloads base images and restores packages, so it takes a few minutes. Subsequent
builds are cached.

---

## 2. Fast path — Elsa.Workbench + PostgreSQL

From `docker/compose`:

```bash
docker compose up --build
```

This builds the `elsa-workbench:local` image from the repo root. Compose waits for PostgreSQL,
creates the dedicated `elsa_actors` database through `actor-database`, and then starts `elsa-workbench`.

The stock local and Compose shells enable Actor HTTP Connections. Published workflow jobs can
use a tenant-owned HTTP connection with Basic, Bearer, or API key authentication, as can a direct Test
Run of the shell (spec 1261). Connections that refresh credentials are unsupported on this path. See the
[Workbench compatibility notes](../../docs/docker.md#workbench-mixed-preview-compatibility)
if you are replacing an earlier mixed-preview container.

Once the server reports healthy, hit its root endpoint:

```bash
curl http://localhost:13000/
```

Expected output:

```json
{"status":"Healthy","service":"elsa-workbench"}
```

That's the fast path — a running Elsa.Workbench backed by PostgreSQL. To also run the Studio UI,
continue to step 3.

> Tip: add `-d` (`docker compose up --build -d`) to run detached and get your terminal back;
> use `docker compose logs -f elsa-workbench` to follow logs.

---

## 3. Full stack — add Elsa Studio

From `docker/compose`, generate the Studio frontend assets and build the stack with the `studio` profile.

```bash
pnpm --dir ../../studio install --frozen-lockfile
pnpm --dir ../../studio build
docker compose --profile studio up --build
```

Then open **Elsa Studio** in a browser:

```
http://localhost:14000
```

Sign in with the demo credentials from step 4. Studio is a browser application: the browser
downloads the client and calls the backend's workflow APIs directly at `http://localhost:13000`
with the user's authorization. Host-control operations such as module management are the exception:
those go through the server-side Studio management bridge, which holds the Elsa host management key
(see the API key note below).

---

## 4. Services, ports, and demo credentials

| Service      | Host URL / port          | What it is                                              |
|--------------|--------------------------|--------------------------------------------------------|
| Elsa.Workbench  | `http://localhost:13000` | Workflow server API. Root path returns `Healthy` JSON. |
| Elsa Studio  | `http://localhost:14000` | Management UI. `studio` profile.  |
| PostgreSQL   | `localhost:5432`         | Persistence. Exposed for inspection only.              |

**Demo credentials & keys** (defined in `docker-compose.yml` / `elsa-workbench.shells.json`):

| What | Value |
|---|---|
| Postgres user / password / database | `elsa` / `elsa` / `elsa` |
| Elsa host management key | `elsa-docker-demo-key` |
| Studio / Workbench sign-in (seeded administrator) | `admin` / `Password123!` |
| Access-token signing key | the demo RSA key committed in both compose files |
| Secrets encryption key | `elsa-docker-demo-secrets-encryption-key` |

The Elsa host management key wires the server-side Studio management bridge to the server: the
server's `Elsa__ModuleManagement__ApiKey` **must match** Studio's
`Studio__BackendModuleManagementApiKey`. Both default to `elsa-docker-demo-key`. The key never
leaves the two containers — the browser neither sees nor sends it.

> ⚠️ **These are demo-only values.** Change every credential and key — and lock down the exposed
> Postgres port — before using this for anything beyond local experimentation.

### Identity in Production

Both compose files run the server with `ASPNETCORE_ENVIRONMENT=Production`. The image ships
`shells.Production.json`, which is layered over `shells.json` (the baked-in one or the mounted
`elsa-workbench.shells.json`). It turns off development mode for both identity features, seeds an
`admin` account, and blanks its password. Only environment variables sit above that overlay, so the
compose files supply two identity secrets as env vars:

| Variable (prefix `CShells__Shells__default__Features__`) | Without it |
|---|---|
| `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword` | The default shell fails activation: `/health/ready` returns `503 shell_activation_failed`. |
| `FoundationIdentityOpenIddict__SigningKey` | The default shell fails activation: `/health/ready` returns `503 shell_activation_failed`, and the log shows "No signing key is configured". |

For the rest of the identity settings, see
[`docs/reference/identity-configuration.md`](../../docs/reference/identity-configuration.md).

---

## 5. Verify Postgres persistence

The source stack stores design, publishing, identity, and retained Runtime metadata in the `elsa`
database. The `actor-database` init service creates `elsa_actors` on the same PostgreSQL server
before Workbench starts. Actor Foundation owns that database and installs its tables on shell
activation. The image-only stack stores its Actor database under the Workbench data volume.

```bash
docker compose exec postgres psql -U elsa -d elsa -c '\dt'
docker compose exec postgres psql -U elsa -d elsa_actors -c '\dt'
```

The metadata database contains each installed module's tables and its
`__EFMigrationsHistory_<module>` history table. The Actor database contains the workflow execution
state, inbox, and journal.

To confirm a workflow you designed actually landed:

```bash
docker compose exec postgres psql -U elsa -d elsa \
  -c "SELECT count(*) FROM elsa_workflow_definitions_v2;"
```

For the full explanation of the demo composition (which persistence lanes are included/omitted and
why), see [`docs/docker.md`](../../docs/docker.md#demo-persistence-composition) and the header notes
in [`elsa-workbench.shells.json`](elsa-workbench.shells.json).

---

## 6. Common operations

**Tear down** (stop and remove containers; the Postgres data volume survives):

```bash
docker compose --profile studio down
```

**Tear down and wipe data** (also drops the `pgdata` volume — a clean slate next time):

```bash
docker compose --profile studio down -v
```

**View logs:**

```bash
docker compose logs -f elsa-workbench        # or: postgres, elsa-studio
```

**Override the Postgres connection string** without editing the mounted `shells.json` — set the env
var on the `elsa-workbench` service (`docker-compose.yml` sets it):

```
ConnectionStrings__Elsa=Host=postgres;Port=5432;Database=elsa;Username=elsa;Password=elsa
```

**Override the Elsa host management key** — change it on **both** services so they still match:

```
# elsa-workbench
Elsa__ModuleManagement__ApiKey=<your-key>
# elsa-studio
Studio__BackendModuleManagementApiKey=<your-key>
```

**Override the recovery continuation signing key** — at least 32 UTF-8 bytes, the same on every
server node:

```
CShells__Shells__default__Features__WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey=<your-key>
```

**Replace the demo identity secrets** on the `elsa-workbench` service. The signing key is a base64 PKCS#8
RSA private key:

```bash
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 | openssl pkcs8 -topk8 -nocrypt -outform DER | base64
```

```
CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword=<your-password>
CShells__Shells__default__Features__FoundationIdentityOpenIddict__SigningKey=<base64-key>
```

The admin account is created only if it doesn't exist yet, so changing the password variable later leaves
an existing account's password as it was. To seed it again with a new password, wipe the data
(`docker compose down -v`).

**Encrypt the Data Protection keys at rest.** `docker-compose.yml` keeps the key ring that protects the sign-in
cookie and the antiforgery tokens in Postgres (`Elsa__DataProtection__EntityFrameworkCore__Enabled`), so recreating
the `elsa-workbench` container keeps everyone signed in. Without a certificate the keys are stored unencrypted, which
the container warns about as it starts. Mount a PKCS#12 certificate with its private key and point the server at it:

```
Elsa__DataProtection__Certificate__Path=/run/secrets/data-protection.pfx
Elsa__DataProtection__Certificate__Password=<certificate-password>
```

See [`docs/docker.md`](../../docs/docker.md#data-protection-keys) for what the key ring is and why every server
container on one database needs the same one.

---

## 7. Troubleshooting

Troubleshooting covers classic mounted shells that request `WorkflowsRuntimeResumption`,
`Failed to connect to 127.0.0.1:5432` connection-string binding, and Studio or CORS connectivity in
[`docs/docker.md`](../../docs/docker.md#troubleshooting). Start there.
