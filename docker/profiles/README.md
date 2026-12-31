# Foundation server image profiles

A profile runs `Elsa.Foundation.Host.dll`. `packages.txt` selects the NuGet packages available to the process. `shells.json` selects the CShells features active in each shell. Several deployments can use the same image digest with different shell files.

| Profile | Intended use |
| --- | --- |
| [Essentials](essentials/README.md) | The published server Essentials composition, including the shared token store, package registry, standard Production overlays, and a writable add-on feed. It can [run converted Elsa 3 workflows](essentials/converted-workflows.md). |
| [Core](core/shells.json) | Design, publish and start a workflow explicitly with local identity, SQLite and JavaScript expressions on the workflow engine. Core installs no HTTP or scheduling triggers, User Tasks or Forms. It is not published: build it from your checkout. |
| [Elsa 3 import](elsa3-import/shells.json) | Analyze and import Elsa 3 reusable activity definitions through the migration API. Includes mapping, publishing, persistence and expressions used by the import path. It is not published: build it from your checkout. Native and Flowchart consumers execute on the workflow engine. |
| [Archived Full](full-compatibility.md) | The published classic server composition for deployments that still need the previous runner. Use its exact image and matching deployment data. |

## Build Essentials from your checkout

From the repository root in Rider's terminal or a shell on macOS or Linux, run:

```sh
python3 tools/docker-profiles/local-server-profile.py
```

The helper takes a scratch snapshot of the working tree, including saved staged and unstaged changes and new files Git has not ignored. It computes versions, in which a later build counts as a later version whatever its commit, packs the profile's Elsa dependencies into a local NuGet feed, and builds Foundation and the profile. The build uses the normal external dependencies and needs Git, Python 3, the repository's .NET SDK, and Docker with BuildKit.

[Rivetline](https://github.com/valence-works/rivetline) resolves and locks the packages of a profile. It is a build tool that `.config/dotnet-tools.json` pins, and nothing in the images depends on it. It reads what Foundation supplies from a registry, so the helper runs a local one during the build.

The default recipe is `essentials` on Linux ARM64. Select another recipe with `--profile core` or `--profile elsa3-import`, or build an AMD64 image with `--platform linux/amd64`. The helper prints the image tag and a `source` command for loading the scratch directory and image names into the current shell.

For a demo, pass `--output-root` with an existing directory outside the checkout. The helper preserves its source snapshot, local feed, and locks there. You can load `demo.env` and replay the Docker builds using those inputs.

To check a standalone Core image offline, build with `--profile core`, load the printed `demo.env` and run
`python3 tools/docker-profiles/smoke.py "$ELSA_PROFILE_IMAGE" --variant core`.

## Choose an Essentials database preset

The [published Essentials profile](essentials/README.md) includes [SQLite](essentials/presets/sqlite.env)
and [PostgreSQL](essentials/presets/postgresql.env) deployment presets. Use the files from the commit the image was
built from, which its `org.opencontainers.image.revision` label names.

## Change only the shell defaults

Mount an edited `shells.json` when deploying a released profile, or bake it into a small derived image. Replace the example tag with your selected release and put `shells.json` beside this Dockerfile.

```dockerfile
FROM elsaworkflows/elsa-essentials-host:4.0.0-preview.4000
COPY shells.json /app/shells.json
```

Build from that directory. The released image already carries the locked packages. To change those, [build the image yourself](#change-the-packages-of-an-image).

```sh
image=elsa-server-essentials:local
docker build -t "$image" .
```

## Change the packages of an image

Edit the recipe in your checkout and [build it](#build-essentials-from-your-checkout) with the helper. It resolves the packages again and builds the image from them.

- Edit `packages.txt` to select what the image carries. Lines such as `@workflow-engine` and `@sqlite` select the groups of package roots in [`packs`](packs). List an Elsa package by its ID. Give an external package an exact pin using `Package.Id [1.2.3]`, from a feed that the repository's `NuGet.config` names. List your CLR activity package explicitly. The build restores the dependencies of the listed packages.
- Edit `shells.json` to select active features and their settings. A package can remain available while its features are disabled. Keep the features and package dependencies the shell needs to activate. Do not include deployment credentials in the recipe.

The image holds the packages in `/app/profile-packages`, their versions and SHA-512 hashes in `/app/nuplane.lock.json`, and the list to load in `/app/profile-desired.json`. At startup, Nuplane reads the exact package IDs, versions and feed names from that manifest and verifies the baked archives in `/app/profile-packages` against the lock. Core and Elsa 3 import use only the baked manifest. Essentials also watches its separate add-on directory.

## Build your own image on the Foundation base image

A published `elsa-foundation-host` image starts from `/app/profile` when that folder holds a `profile-desired.json`: the packages in `packages`, their lock `nuplane.lock.json` and the shell settings in `shells.json`. It then contacts no feed. The image's `package-versions.json` names the version of every Elsa package that belongs to it:

```sh
docker run --rm --entrypoint cat "elsaworkflows/elsa-foundation-host:$version" /app/package-versions.json
```

Restore exactly those versions, the dependencies you don't name included: NuGet would take the lowest version a dependency allows, which can be one without a fix. The label `io.valenceworks.image-profile.versions` names the file, and Rivetline 1.6 or later reads it.

For another database than SQLite, choose it in that `shells.json`: `Elsa:Persistence:EntityFramework:Provider` and `Nuplane:Capabilities:ef-provider`, both `PostgreSql` for example. The features `WorkflowsRuntimeHosting` and `FoundationIdentityOpenIddict` each need it as their own `Provider` too, and so does `DatabaseDistributedLocking`: add that feature, because the file lock in its default folder is refused on a database server. The migration tool doesn't see environment variables, so it refuses a provider that is only set there.

The image also carries the [migration tool](../../hosts/src/Cli/Elsa.Cli/README.md), which takes the modules and settings from the same profile. Apply the migrations with your own image before its first start. The engine needs a run of its own, because it can have a separate database:

```sh
export ELSA_EF_CONNECTION="<database>"
docker run --rm -e ELSA_EF_CONNECTION --entrypoint sh "$image" -ec '
  apply="dotnet-elsa persistence apply --host /app --provider PostgreSql --restore"
  $apply --all
  $apply --modules Engine'
```

## Configure a deployment

Copy the profile's `shells.json` from source or from `/app/shells.json` in the built image. Edit the copy, then mount it at the **same path**. The mount replaces the complete file, including its feature lists. Omit the mount to use the shipped defaults. Environment variables override individual settings; command-line settings take precedence. Restart the container to apply a revised mount.

```sh
docker run --rm --name elsa -p 127.0.0.1:8443:8443 \
  --env-file ./elsa.env \
  -e 'ASPNETCORE_URLS=http://+:8080;https://+:8443' \
  -e ASPNETCORE_Kestrel__Certificates__Default__Path=/run/secrets/elsa.pfx \
  --mount "type=bind,source=$PWD/elsa.pfx,target=/run/secrets/elsa.pfx,readonly" \
  --mount type=volume,source=elsa-data,target=/app/data \
  --mount "type=bind,source=$PWD/shells.json,target=/app/shells.json,readonly" \
  "$image"
```

This example expects a TLS certificate in `elsa.pfx` readable by the container user and its `ASPNETCORE_Kestrel__Certificates__Default__Password` in `elsa.env`. Clients use HTTPS on port 8443. Port 8080 remains internal for the Docker health check. This example uses the Core profile and its `/app/data/elsa.db` database. Core also keeps its OpenIddict token store at `/app/data/identity.db`. See the [Essentials profile settings](essentials/README.md) for deployments of the Essentials image. Persist the [Data Protection key ring](../../docs/docker.md#data-protection-keys) for deployments that retain sign-in sessions across container replacement. Supply deployment secrets independently of the image. For the shipped `default` shell, the following feature settings use the environment key prefix `CShells__Shells__default__Features__`.

| Feature setting (after prefix) | Value |
| --- | --- |
| `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword` | Password for the initial `admin` user. |
| `FoundationIdentityOpenIddict__Issuer` | Stable logical issuer URI for first-party tokens. The Core default is `https://elsa-identity.local/`; keep one value across nodes and restarts. |
| `FoundationIdentityOpenIddict__SigningKey` | Deployment-provided base64-encoded PKCS#8 RSA private key of at least 2048 bits. Keep the same key across restarts and supply it through the deployment's secret configuration. Core refuses startup without a usable key. |
| `FoundationIdentityOpenIddict__EncryptionKey` | Separate persistent encryption secret. Keep it stable across nodes and restarts; do not reuse the RSA signing key. |
| `WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey` | Persistent signing key with at least 32 UTF-8 bytes for Core, Essentials and Elsa 3 import. |

When Studio uses a separate origin, set `Studio__BackendBaseUrl` on Studio to the Server's browser-facing URL, such as `https://api.example.test:8443`. If users open Studio at `https://studio.example.test:9443`, add both settings to the Core Server's `elsa.env`:

```dotenv
Cors__AllowedOrigins__0=https://studio.example.test:9443
CShells__Shells__default__Features__FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__0=https://studio.example.test:9443
```

The CORS setting allows API calls from Studio's browser origin. The identity setting allows sign-in to return the browser to Studio. Use the exact scheme, hostname and port shown in the browser, with no path or trailing slash.

Core persists engine runs in `/app/data/elsa-engine.db`, alongside the separate control-plane database.

Core installs no HTTP or scheduling trigger packages. It serves no authored HTTP endpoint, Cron or Timer and no
standalone trigger catalog. Essentials serves all of them.
Before disabling a transport in a shell that keeps its databases, unpublish the active slots that require it.
On startup the host reloads those publications and requires the transports they use. An existing engine
database is bound to its schedule owner mode. Keep the previous scheduling setting when reusing that
database. To change the owner mode, settle pending work and start with a fresh engine database. Keep the
previous database for run history and rollback.

The Elsa 3 import image keeps `elsa.db` and `elsa-engine.db` separately under `/app/data`.
Persist the directory so publication material, executable pins, and engine state survive together.
When mounting a complete shell, carry over the engine and retained Runtime feature selections from
the import profile.

## Published images

The [Release images workflow](../../.github/workflows/release-images.yml) builds `elsaworkflows/elsa-essentials-host` and the `elsaworkflows/elsa-foundation-host` base image, together with their Studio counterparts, on native Linux AMD64 and ARM64. It runs a smoke test on the Foundation base image and on the Essentials server and Studio images, and checks the pair in a browser, before anything is published. The base image carries no packages: its default shell downloads the ones in [`foundation/packages.txt`](foundation/packages.txt). The workflow itself publishes previews only. [Releasing Elsa 4](../../docs/contributing/releasing.md) lists the steps.
