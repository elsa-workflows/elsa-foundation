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

## Candidate

8. Stop preview publishing. A preview published after the candidate makes its versions stale.
9. Cut `release/4.0` from a `main` commit whose CI passed.
10. Run **Packages** on that branch with `candidate: true`
    ([what it does](../../tools/versioning/README.md#release-candidate)), and **Studio Packages** with target `none`,
    which builds Studio at `4.0.0`. Keep both runs' artifacts; Actions deletes them when their retention ends.
    *To build: the attestation job and its verifier accept only package runs from `main`, so a candidate's packages carry
    SBOMs but no attestation yet.*
11. Build the matched Server and Studio images from those packages
    ([#6619](https://github.com/elsa-workflows/elsa-foundation/issues/6619)). *To build: the image workflows accept only
    package runs from `main`, on purpose, and need a candidate path that pushes nothing.*
12. Qualify exactly those files: install, migrate, upgrade, run in a cluster, and the Studio journeys, on every supported
    database. A fix means a new commit on the branch and starting again at step 10.

## Release

13. Generate the release manifest from the qualified files
    ([#6733](https://github.com/elsa-workflows/elsa-foundation/issues/6733)): versions, digests, SBOMs and image digests.
    *To build once a candidate run shows the real inventories.*
14. The owner approves that manifest by its digest.
15. Promote the files it names, without rebuilding
    ([#6734](https://github.com/elsa-workflows/elsa-foundation/issues/6734)): NuGet packages in dependency order, then
    npm, then image tags. Push each NuGet package to NuGet.org first and copy the signed file to Feedz, because
    NuGet.org changes the archive when it signs it. *To build, resumable and tested against fake feeds.*
16. Record the stable versions on `publish-state`, then tag `v4.0.0` and announce it.
17. Empty `ElsaPrereleaseLabel` or raise the version lines, and allow stable selective publishing again.
    `PackagePublisher` and the Studio `public-release` target refuse it until then.
