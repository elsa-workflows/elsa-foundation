# Releasing Elsa 4.0

The order of the 4.0.0 release, tracked in [#2085](https://github.com/elsa-workflows/elsa-foundation/issues/2085). The
rules behind it are GA-001 to GA-006 in [spec 150](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/150-package-version-computation/spec.md). Only the owner
publishes, tags or approves a candidate. The product is `4.0.0`; its packages keep their own numbers, such as `4.0.32`.

## Preview for customers

A preview is a matching set of the four product images, the Elsa packages and the Studio packages, built from one `main`
commit. It can be repeated as often as needed until the candidate (step 7 below). It never moves `latest` or publishes to
NuGet.org or npm, so it needs only the Feedz and Docker Hub keys.
The environment `release` must require the owner's approval, because nothing else holds back the push to Docker Hub.

1. Pick a number. The images and the Studio packages share it: `4.0.0-preview.4000` is the first. Each next one is higher
   than the highest `elsa-studio` tag on Docker Hub and the highest Studio package on Feedz. The Elsa packages keep their
   own numbers, such as `4.0.40-preview`.
2. When the `main` commit you want has passed CI, start **Packages** on `main` with `publish: true` and, directly after
   it, **Studio Packages** on `main` with target `feedz-preview` and that number as `preview_version`. Check that both runs
   show the same commit. If something was merged in between, cancel both and start again. After that `main` can move on.
   If the Packages summary says that no package changed, start again with `force_advance: dotnet-elsa` and a reason: the
   images are built from the files of a run that published something.
3. When both have passed, run **Release images** on `main` with the two run ids. It builds the images and checks them as it
   does for a candidate, including the Compose file that customers use, on PostgreSQL. Then it waits.
4. The owner approves the job **Publish the preview images** in that run. Before the first push it refuses a number that
   already names other images. If it stops part way, run the failed job again.
5. Announce the number and the commit with a link to [Try a preview](../try-a-preview.md).

### Fix an earlier preview

A preview can be fixed without what `main` got after it. The result is a preview like any other: the same images and
packages, from a branch at that preview's commit. The fix must leave the database schema alone, so that the preview keeps
its data. The workflows run from the branch itself, so this works for previews from 4001 on.

1. Create the branch `preview-fix/4001.1` at the commit of preview 4001, which its announcement names, and never merge
   `main` into it. The name gives the version of the images and Studio packages, `4.0.0-preview.4001.1`. The Elsa
   packages that changed keep their own numbers, such as `4.0.41-fix.4001.1` ([how they sort](../../tools/versioning/README.md#preview-fix)). A second fix gets a new branch,
   `preview-fix/4001.2`, from the first one.
2. When `main` still has the defect, fix it there first and cherry-pick that commit. Review what goes on the branch as any
   other change.
3. Run **CI** on the branch with tier `all`. When it has passed, start **Packages** on the branch with `publish: true`,
   and **Studio Packages** with target `feedz-preview` and no `preview_version`. If the Packages summary says that no
   package changed, start it again with `force_advance: dotnet-elsa` and a reason.
4. Continue as for a preview, from step 3: run **Release images** on the branch with the two run ids, and the owner
   approves the push.
5. Announce the number and the Elsa packages that changed, with their versions from the Packages summary, and link to
   [Take a fix](../try-a-preview.md#take-a-fix-of-your-preview).

The environments `studio-publish` and `release` must accept the branch: if one limits its branches, allow `preview-fix/*`.

## Before the release branch

1. Merge the last change to a package's public API, folder or stored data. Each one invalidates a candidate.
2. Settle whether Line A is retired ([#2576](https://github.com/elsa-workflows/elsa-foundation/issues/2576)). It changes
   which packages move together.
3. Review the packages that become stable. The list follows the server images
   ([how](../../tools/versioning/README.md#release-candidate)), and this writes it to `/tmp/release/packages.md`:

   ```bash
   rm -rf /tmp/release
   git fetch origin publish-state
   dotnet run --project tools/versioning/Elsa.Versioning.Publisher -- plan --ref refs/heads/release/4.0 \
     --candidate true --output /tmp/release --summary /tmp/release/packages.md
   ```

   Don't use a trial **Packages** run for this: it signs, and signatures for final versions stay in a public log.
4. Write the API baseline: `python3 tools/versioning/public_api.py --ship` puts the surface being released in every
   library's [central `PublicAPI.Shipped.txt`](../../tools/versioning/README.md#public-api-baselines).
   From the release on, every public member is a promise: first make internal what nobody building on Elsa needs
   ([#2591](https://github.com/elsa-workflows/elsa-foundation/issues/2591)).
5. [Freeze the schema](../../tools/ef/README.md#schema-changes-for-40) before the first supported database or the
   first release candidate, whichever comes first. Confirm `FROZEN = True` in `tools/ci/schema_freeze.py` on `main`
   and one `Initial` per context and provider. Keep the check enabled in CI.
6. In the repository settings, check that the environment `release` requires the owner's approval, and put the
   `NUGET_API_KEY` and `NPM_API_KEY` that publish the release behind it. An approval protects a key only when that key
   is stored nowhere but in the environment: every workflow on every branch can read an organization or repository
   secret without it. So create both keys anew, store them only in `release`, and then take this repository off the
   access list of the organization secrets with those names. `FEEDZ_API_KEY`, `DOCKER_USERNAME` and `DOCKER_PASSWORD`
   stay organization secrets, because previews publish with them, so the approval does not protect them. If the
   `studio-publish` environment limits its branches, allow `release/*`, or the Studio candidate cannot be signed.

## Candidate

7. Stop preview publishing. A preview published after the candidate makes its versions stale.
8. Point `release/4.0` at a `main` commit whose CI passed. The branch never holds a commit of its own: a fix lands on
   `main` first, because previews cannot continue from a release that `main` does not contain.
9. Run **Packages** on that branch with `candidate: true`
   ([what it does](../../tools/versioning/README.md#release-candidate)), and **Studio Packages** with target `none`,
   which builds Studio at `4.0.0`. Both sign what they built and publish nothing.
10. Run **Release images** on the branch with those two run ids. It builds the Essentials Server and Studio, and the two
    Foundation images under them, from those packages. On AMD64 and ARM64 it starts the pair offline, migrates
    PostgreSQL with the candidate's own `dotnet-elsa`, and runs the trigger, task and form journeys in a browser;
    screenshots are in the `evidence-*` artifacts. It also starts the server Foundation image and runs a workflow
    on it. That image downloads its packages at startup; until they are published, the check hands it the candidate's. On a release branch it pushes nothing: its `release-images` artifact
    holds one multi-platform OCI archive per image, SBOM and provenance included, and `images.json` with each image's
    repository, tags and digest.
11. Qualify exactly those files: install, migrate, upgrade, run in a cluster, and the Studio journeys, on every supported
    database. Load the Essentials Server archive into Docker and run the [endurance test](../../tools/endurance/README.md) on it
    for three days, and a day with one shared database, on a machine that stays on: a CI job ends after hours. After 4.0, run the
    [upgrade check](../../tools/upgrade/README.md) on the saved databases of every version that people upgrade from. A fix
    means starting again at step 8.

## Release

12. Run **Release** on the branch with the three run ids and no approval. It verifies the signatures, writes
    `release-manifest.json` with every package and image by digest, and shows the manifest's SHA-256.
13. The owner reviews that manifest and runs **Release** again with its SHA-256 as `approved_manifest`. This publishes, in
    order: NuGet.org, the signed archives copied to Feedz, the versions on `publish-state`, npm, the images, and `latest`
    last. It first refuses the whole release if any destination holds other content. If it stops part way, run the
    failed job again: what is already published is skipped.
14. Point `docker/compose` and the quickstart docs at the published `elsa-essentials-host` and `elsa-studio` instead of the
    Workbench server, and follow the quickstart on a clean machine. The Essentials image has no Elsa 3 import screen:
    rewrite `website/docs/essentials/import-elsa-3.md` for the published conversion tool and
    [converted workflows](../../docker/profiles/essentials/converted-workflows.md), and delete
    `docker/compose/docker-compose.elsa3-import.yml`. Drop `--prerelease` and the Feedz source from the tool's install
    commands.
15. Keep the `release` artifact, tag the commit `v4.0.0` and announce it with the manifest attached.
16. Save the databases of the released Essentials image with the [upgrade check](../../tools/upgrade/README.md), and attach the
    folder to the GitHub release.
17. Resume previews. Main's next preview follows the released versions. Packing one fails when it changes the public API of
    a released package more than its version step allows, so raise `ElsaVersion` to `4.1` with the first addition
    ([the rule](../../tools/versioning/README.md#packing)).
18. Let `tools/ci/schema_freeze.py` and `ModuleMigrationTests` accept migrations that are added with `--add`. A released
    migration never changes again.
