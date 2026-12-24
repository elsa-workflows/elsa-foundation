# Releasing Elsa 4.0

The order of the 4.0.0 release, tracked in [#2085](https://github.com/elsa-workflows/elsa-foundation/issues/2085). The
rules behind it are GA-001 to GA-006 in [spec 150](../../specs/150-package-version-computation/spec.md). Only the owner
publishes, tags or approves a candidate. The product is `4.0.0`; its packages keep their own numbers, such as `4.0.32`.

## Before the release branch

1. Merge the last change to a package's public API, folder or stored data. Each one invalidates a candidate.
2. Publish a stable `Elsa.Specifications.PackageManifests` as the same file on NuGet.org and Feedz
   ([elsa-specifications#7](https://github.com/elsa-workflows/elsa-specifications/pull/7), then its Release workflow).
   Fix [elsa-specifications#6](https://github.com/elsa-workflows/elsa-specifications/issues/6) first: the generated
   manifests state wrong defaults for some settings, and they ship inside our packages.
3. Pin that version in `Directory.Packages.props` and `studio/Directory.Packages.props`, and update the
   `packages.lock.json` files and the Foundation host's feed list and `nuplane.lock.json`. Until then a candidate fails
   to pack with NU5104.
4. Settle whether Line A is retired ([#2576](https://github.com/elsa-workflows/elsa-foundation/issues/2576)). It changes
   which packages move together.
5. Review the packages that become stable: the packages table in the summary of a trial **Packages** run with
   `candidate: true`. The list follows the server images
   ([how](../../tools/versioning/README.md#release-candidate)). From the release on, the public API of each one is a
   promise.
6. Give every package in the candidate an API baseline
   ([#6735](https://github.com/elsa-workflows/elsa-foundation/issues/6735)): `PublicAPI.Shipped.txt` holds the surface
   being released. Do this after the code is restructured, or the baselines are written twice.
7. Reduce the migrations to one initial migration per context and provider
   ([#2580](https://github.com/elsa-workflows/elsa-foundation/issues/2580)).
8. In the repository settings, create the environment `release` with the owner as required
   reviewer, and give it the `NUGET_API_KEY`, `FEEDZ_API_KEY`, `NPM_API_KEY`, `DOCKER_USERNAME` and `DOCKER_PASSWORD`
   secrets. If the `studio-publish` environment limits its branches, allow `release/*`, or the Studio candidate cannot
   be signed.

## Candidate

9. Stop preview publishing. A preview published after the candidate makes its versions stale.
10. Point `release/4.0` at a `main` commit whose CI passed. The branch never holds a commit of its own: a fix lands on
    `main` first, because previews cannot continue from a release that `main` does not contain.
11. Run **Packages** on that branch with `candidate: true`
    ([what it does](../../tools/versioning/README.md#release-candidate)), and **Studio Packages** with target `none`,
    which builds Studio at `4.0.0`. Both sign what they built and publish nothing.
12. Build the matched Server and Studio images from those two runs
    ([#6619](https://github.com/elsa-workflows/elsa-foundation/issues/6619)). *To build: the image workflows accept only
    package runs from `main`. A candidate run must push nothing and upload an artifact named `release-images`: one
    multi-platform OCI archive per image, SBOM and provenance included, and `images.json`, a list of
    `{"repository", "tags", "archive", "digest"}` with every base image before the images built on it.*
13. Qualify exactly those files: install, migrate, upgrade, run in a cluster, and the Studio journeys, on every supported
    database. A fix means starting again at step 10.

## Release

14. Run **Release** on the branch with the three run ids and no approval. It verifies the signatures, writes
    `release-manifest.json` with every package and image by digest, and shows the manifest's SHA-256.
15. The owner reviews that manifest and runs **Release** again with its SHA-256 as `approved_manifest`. This publishes, in
    order: NuGet.org, the signed archives copied to Feedz, the versions on `publish-state`, npm, the images, and `latest`
    last. It first refuses the whole release if any destination holds other content. If it stops part way, run the
    failed job again: what is already published is skipped.
16. Keep the `release` artifact, tag the commit `v4.0.0` and announce it with the manifest attached.
17. Resume previews. Main's next preview follows the released versions.
