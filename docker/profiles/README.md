# Foundation server image profiles

A profile runs `Elsa.Foundation.Host.dll`. `packages.txt` selects the NuGet packages available to the process. `shells.json` selects the CShells features active in each shell. Several deployments can use the same image digest with different shell files.

| Profile | Intended use |
| --- | --- |
| [Essentials](essentials/shells.json) | Design, publish and execute a workflow with a small activity set, local identity and SQLite. Actor Foundation serves the runtime API and enables authored HTTP, Cron and Timer starts. |
| [Curated Essentials](essentials-curated/README.md) | The published server Essentials composition, including the shared token store, package registry, standard Production overlays, and a writable add-on feed. |
| [Elsa 3 import](elsa3-import/shells.json) | Analyze and import Elsa 3 reusable activity definitions through the migration API. Includes mapping, publishing, persistence and expressions used by the import path. Native and Flowchart consumers execute on the built-in Actor Foundation. The same image can [run already-converted Elsa 4 files](elsa3-import/migrated-files.md) from a read-only `migrated/` mount. |
| [Archived Full](full-compatibility.md) | The published classic server composition for deployments that still need the previous runner. Use its exact image and matching deployment data. |

## Build Essentials from your checkout

From the repository root in Rider's terminal or a shell on macOS or Linux, run:

```sh
python3 tools/docker-profiles/local-server-profile.py
```

The helper takes a scratch snapshot of the working tree, including saved staged and unstaged changes and new files Git has not ignored. It computes versions, packs the profile's Elsa dependencies into a local NuGet feed, and builds Foundation and the profile with both generated locks. The build uses the normal external dependencies and needs Git, Python 3, the repository's .NET SDK, and Docker with BuildKit.

The default recipe is `essentials` on Linux ARM64. Select the release composition with `--profile essentials-curated` or build an AMD64 image with `--platform linux/amd64`. The helper prints the image tag and a `source` command for loading the scratch directory and image names into the current shell.

For a demo, pass `--output-root` with an existing directory outside the checkout. The helper preserves its source snapshot, local feed, and locks there. You can load `demo.env` and replay the Docker builds using those inputs.

### Try Essentials with Nuplane Image Builder

Run the same helper with `--image-builder` to assemble lean Essentials with
`nuplane-image`. This path needs Docker with Buildx and Docker API 1.49 or newer
for platform-specific image inspection. The helper packs the source snapshot,
builds its Foundation base, and saves `recipe.json` and `recipe.lock.json`
alongside the shell settings in the lab directory. The recipe uses the lab's
local feed and base image.

```sh
python3 tools/docker-profiles/local-server-profile.py --image-builder
```

The helper prints a command to load `demo.env`. After running that command, use
the offline acceptance test to discover and execute a CLR activity:

```sh
python3 tools/docker-profiles/smoke.py "$ELSA_PROFILE_IMAGE" --variant essentials
```

When replaying the saved recipe directly with `nuplane-image`, set
`RestoreEnablePackagePruning=false` for `plan` and `build`. The helper sets this
for you so the lock retains the dependencies Nuplane resolves offline.

This candidate reads its shell configuration from `/app/profile/shells.json`.
Mount a complete shell file at that path to override the baked defaults.
The candidate discovers CLR activities from the first-party .NET 10 Elsa
assemblies in lean Essentials. For recipes that add external CLR activity
packages, use the standalone profile build described below.
To test the candidate in GitHub Actions, manually dispatch **Docker Images**
with **image_builder_essentials** and the exact SHA of the selected ref. Both
native runners use the same local helper and upload the recipe, lock and smoke
evidence.

## Use a released profile

To use the lean profile recipe, set `ELSA_VERSION` to its release tag suffix, such as `4.0.0-preview.1234.1`. The same release pairs `elsaworkflows/elsa-foundation-host:$ELSA_VERSION` with `elsaworkflows/elsa-foundation-host:builder-$ELSA_VERSION`. Each Elsa NuGet package has its own version, selected by the builder's release plan.

```sh
image="elsaworkflows/elsa-foundation-host:essentials-${ELSA_VERSION}"
docker pull "$image"
```

Use the [lean deployment settings](#configure-a-deployment) with this image. The `elsa3-import` profile uses the same tag pattern. For existing Full deployments, use the [archived image pin](full-compatibility.md).

## Choose an Essentials database preset

The [published Essentials profile](essentials-curated/README.md) includes [SQLite](essentials-curated/presets/sqlite.env)
and [PostgreSQL](essentials-curated/presets/postgresql.env) deployment presets. Use the files from the
matching build artifact with the same versioned image.

## Change only the shell defaults

Mount an edited `shells.json` when deploying a released profile, or bake it into a small derived image. Replace the example tag with your selected release and put `shells.json` beside this Dockerfile.

```dockerfile
FROM elsaworkflows/elsa-foundation-host:essentials-4.0.0-preview.1234.1
COPY shells.json /app/shells.json
```

Build from that directory. The released image already carries the locked packages. Use the standalone build below when you need to change the package set.

```sh
image=elsa-server-essentials:local
docker build -t "$image" .
```

## Author a standalone profile

Copy a profile directory or its release build context into your project. Keep the Dockerfile, package list, shell files, and any settings the Dockerfile copies. The directory is the complete build context. Docker with BuildKit and Linux containers is sufficient. The builder image carries the .NET SDK, package version plan, feeds and built-in package packs.

- Edit `packages.txt` to select what the image carries. Lines such as `@actor-engine`, `@http-trigger` and `@sqlite` select built-in groups of package roots. List a first-party package by ID to use the release plan. For example, an `Elsa.Expressions.Liquid` line selects that package at the matching release version. Give an external package an exact pin using `Package.Id [1.2.3]`. List your CLR activity package explicitly so the builder includes its assembly in the activity reconciliation folder. The builder restores the dependencies of the listed packages.
- Edit `shells.json` to select active features and their settings. A package can remain available while its features are disabled. Keep the features and package dependencies the shell needs to activate. Do not include deployment credentials in the profile directory.

### Generate and review locks

From the customer profile directory, set `ELSA_VERSION` to the paired release version and export a candidate lock set into a separate directory. The `locks` target resolves packages and exports the lock files without producing a runtime image.

```sh
candidate=$(mktemp -d)
docker buildx build --target locks --output "type=local,dest=$candidate" \
  --build-arg "ELSA_VERSION=$ELSA_VERSION" .
```

Review `packages.lock.json` for the resolved NuGet versions and dependency changes. Review `nuplane.lock.json` for the exact archives and SHA-512 hashes staged in the image. For an update, compare each candidate file against the current lock before replacing it. Copy both reviewed files into the profile directory and keep them with `packages.txt`, `shells.json` and the Dockerfile.

```sh
cp "$candidate/packages.lock.json" "$candidate/nuplane.lock.json" .
```

The default Docker target requires both locks and fails if either is missing or the locked package closure differs. Build or replay it with the same profile files, paired release and platform.

```sh
image=elsa-server-essentials:local
docker build --build-arg "ELSA_VERSION=$ELSA_VERSION" -t "$image" .
```

If you have both reviewed lock files from a release artifact, you can go straight to this build. Changes to `shells.json` affect only the final layer and leave the package lock set valid. For a package update, change the roots or paired release, generate and review both locks, then build again.

The build generates `/app/profile-desired.json` from the verified Nuplane lock. At startup, Nuplane reads the exact package IDs, versions and feed names from that manifest and verifies the baked archives in `/app/profile-packages` against the strict lock. Essentials and Elsa 3 import use only the baked manifest. Curated Essentials also watches its separate add-on directory.

The build defaults to the local Linux architecture. For a different target, use the same `--platform linux/amd64` or `--platform linux/arm64` on both builds and make sure your BuildKit installation can run that platform. For replay from release tags, set `ELSA_VERSION` to the published pair. To replay the artifact references in `build.json`, load the native builder archive for your platform and pass those exact `PROFILE_BUILDER_IMAGE` and `FOUNDATION_IMAGE` references. The runtime stage checks that the Foundation files match those used to resolve the profile.

To define your own named packs, put the package lists in `packs/`, add `COPY packs/ /profile/packs/` to the `profile-builder` stage, and give both `assemble` commands `--packs-directory /profile/packs`. Keep the packs the manifest references in that directory. The standard Dockerfile uses the packs supplied by the builder image.

For private feeds, supply a NuGet configuration that covers the whole package graph, including Elsa's feeds. In both `RUN elsa-profile assemble` instructions, add `--mount=type=secret,id=nuget,required=true` immediately after `RUN` and pass `--nuget-config /run/secrets/nuget` to the assembler. Add `--secret id=nuget,src=/path/to/NuGet.config` to both Docker build commands. BuildKit mounts the file only during the restore step.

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

This example expects a TLS certificate in `elsa.pfx` readable by the container user and its `ASPNETCORE_Kestrel__Certificates__Default__Password` in `elsa.env`. Clients use HTTPS on port 8443. Port 8080 remains internal for the Docker health check. This example uses the minimal Essentials profile and its `/app/data/elsa.db` database. See the [curated profile settings](essentials-curated/README.md) for deployments of the existing server Essentials image. Persist the [Data Protection key ring](../../docs/docker.md#data-protection-keys) for deployments that retain sign-in sessions across container replacement. Supply deployment secrets independently of the image. For the shipped `default` shell, the following feature settings use the environment key prefix `CShells__Shells__default__Features__`.

| Feature setting (after prefix) | Value |
| --- | --- |
| `FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword` | Password for the initial `admin` user. |
| `WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey` | Persistent signing key with at least 32 UTF-8 bytes for Essentials, Curated Essentials and Elsa 3 import. |

Lean Essentials persists Actor runs in `/app/data/elsa-kernel.db`, alongside the separate control-plane database.
When upgrading from the previous lean profile, stop new workflow ingress and settle pending work with the earlier
image. Keep that image and its volumes for existing run history and rollback. Start the Actor profile with a fresh
dedicated Actor database and keep its matching control-plane database. Follow the same drain, history and storage
sequence as [Curated Essentials](essentials-curated/README.md#workflow-execution).

Lean Essentials enables authored HTTP endpoints, Cron and Timer by default. The profile bakes the
`@http-trigger` and `@schedule-trigger` packs and uses `WorkflowsRuntimeKernelOptionalHttpHosting`
so the mounted shell can switch either trigger family off. To disable HTTP, set `Http`,
`KernelActivitiesHttp` and `WorkflowsRuntimeStandaloneHttp` to `false`. To disable authored
Cron and Timer, set `KernelActivitiesScheduling` to `false`.

The standalone trigger management API is disabled by default. Enable `StandaloneTriggersApi`
to manage standalone triggers. For HTTP, also enable `StandaloneHttpTriggerAuthoring`. For Cron
and Timer, also enable `StandaloneScheduleTriggerAuthoring` and `PreparedStandaloneScheduleTriggers`.
Lean Essentials excludes workflow templates by default.
Before disabling a transport in a shell that keeps its databases, unpublish the active slots that require it.
On startup the host reloads those publications and requires the transports they use. An existing Actor
database is bound to its schedule owner mode. Keep the previous scheduling setting when reusing that
database. To change the owner mode, settle pending work and start with a fresh Actor database. Keep the
previous database for run history and rollback.

The Elsa 3 import image keeps `elsa.db` and `elsa-kernel.db` separately under `/app/data`.
Persist the directory so publication material, executable pins, and Actor state survive together.
When mounting a complete shell, carry over the Actor and retained Runtime feature selections from
the import profile.

## Build in GitHub Actions

Use **build_profiles** on a manual **Docker Images** dispatch to build only the profile builder and profiles. The workflow publishes a run-specific Foundation base tag for the build. That mode uses release-specific Foundation tags. It generates one lock set per profile for the native Linux AMD64 and ARM64 builds. Each image runs the profile smoke with networking disabled and an empty Nuplane cache before export. The lean recipe also runs with mounted shells that exercise each trigger family independently. The published Essentials composition runs both database presets on the same image in Production over HTTPS. The SQLite smoke runs without a network. The PostgreSQL smoke uses an internal Docker network. Both must retain completed Actor history and resume a suspended workflow after restart.

Artifacts are retained for seven days. Download the artifact for your architecture and run `docker load -i image.tar.gz` to import the tested runtime image. The profile files and both locks are the build context for replay. To replay using the artifact references, load the native builder artifact's `image.tar.gz` too. Use the `builderImage`, `foundationImage` and `platform` values in the profile artifact's `build.json` as the `PROFILE_BUILDER_IMAGE` and `FOUNDATION_IMAGE` build arguments and the `--platform` option.

To publish the tested images, a maintainer can select **publish_profiles** on `main`. After all six native builds and smoke tests pass, the workflow stages the tested archives by architecture. It publishes the matching Foundation and builder tags before exposing multi-platform profile tags such as `essentials-4.0.0-preview.<run>.<attempt>`. Foundation maintainers own the packaged profile definitions and their release inputs here.

An ordinary `Docker Images` run builds and qualifies the curated Essentials server profile on both native
architectures. The writer publishes those tested manifests under the existing preview and short SHA tags.
It then confirms that main still matches the build commit before moving `elsaworkflows/elsa-essentials-host:latest`.

To build the matched Core Server and Studio pair as artifacts only, a maintainer selects **produce_core_pair** by itself on a manual **Docker Images** dispatch from `main`. Set **commit** to a `main` commit with a successful Packages run whose producer files match `main`. The [Core pair producer](../../.github/workflows/core-pair-producer.yml) builds both Foundations natively on AMD64 and ARM64 from the same .NET SDK and ASP.NET runtime digests, and joins each pair into one OCI index. It resolves the complete offline Server feed with the profile assembler in the digest-pinned builder and packs the Studio Core packages as `4.0.0-core.<run number>.<attempt>`. Each architecture then builds Core Server and Core Studio with `plan_core_pair.py`, reading both Foundations from local OCI layouts. Package restores and the Core image stages run with networking off; only the profile builder stage installs python3 from the network. The producer pushes no image and uses only the read-only `GITHUB_TOKEN`. It keeps two artifacts for 90 days, named by the run ID and the attempt that selected the source commit. Re-running failed jobs keeps those names, and no upload replaces an artifact of the same name. To rebuild a finished run, re-run all jobs, which starts a new attempt with new names:

- `core-pair-<run>.<attempt>` holds `core-server.oci.tar` and `core-studio.oci.tar`, each an OCI layout whose index pins both native children. `core-pair.json` records every index and child digest, the Foundations, the .NET SDK and ASP.NET runtime digests, and both package inventories. The artifact also holds the package-run manifest, the lock files, each architecture's Buildx provenance and `SHA256SUMS`.
- `core-package-run-<run>.<attempt>` holds the package run the images were built from: the computed versions, the offline Server feed, the Studio packages and both Foundation layouts under `foundations/`. The images' `org.opencontainers.image.base.name` labels and `core-pair.json` name each Foundation as its repository at that index digest. Until a promotion publishes them, those indexes exist only in these layouts.

Before upload, each architecture's job loads both images into the runner's Docker and smokes them with networking off. The Server smoke, `tools/docker-profiles/smoke.py --variant core`, checks the baked lock and the Strict offline package settings, signs in as the seeded admin and starts a published workflow explicitly. That workflow's WriteLine text is a JavaScript expression, and the smoke requires the computed line in the container log and the WriteLine completion in Actor History. Positive checks require the JavaScript expression type, the expression descriptors capability and the addable `RunJavaScript` activity. Negative checks refuse the standalone trigger and HTTP endpoint capabilities, a served standalone trigger catalog, the HTTP endpoint, cron and timer activities in any catalog, the User Tasks capability, any capability or link named for User Tasks or Forms, and any such activity that is addable or available. Create User Task is a primitive activity, so the full catalog may list it only as unavailable. The Studio smoke, `studio/docker/profiles/essentials/smoke.py --profile core`, checks the read-only profile and empty Nuplane cache, the management challenges and module assets under default auth, a module manifest equal to the lock plus the built-in modules, and enabled features equal to `shells.json` plus Events. It requires the JavaScript expression editor and refuses any User Tasks, Secrets, Attention or ETL module or feature. `core_pair.py pair` requires both results to name the inventoried image for that platform and copies them to `provenance/<arch>/`, which `SHA256SUMS` covers.
