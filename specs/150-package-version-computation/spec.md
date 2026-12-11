# Feature Specification: Package Version Computation and Selective Publishing

**Feature Branch**: `150-package-version-computation`
**Created**: 2026-08-07
**Status**: Draft
**Input**: Compute every package's version from the repository instead of injecting one, publish only the packages that changed, and let each nuspec dependency range state what the package actually needs.

Decision of record: [ADR 0067](../../docs/adr/0067-package-versioning-uses-two-lines-with-computed-patch.md).
Depends on [spec 149](../149-canonical-dependency-map/spec.md) for project-graph facts, ownership
resolution and each packable project's package id, the key the last-published record (FR-014) is
joined on. Spec 149's dataset carries no publish state.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Install a feature into a host pinned at an older contract version (Priority: P1)

An operator runs a host pinned at contract surface 4.0.1. A bug is fixed in `Elsa.Tasks`. They install
the new `Elsa.Tasks` at runtime. The host is untouched, other domains are untouched, and other
features in the Tasks domain are untouched.

**Why this priority**: This is the whole point. Today a uniform version makes every feature declare it
needs the contracts at its own version, so a feature can only be installed into a host already pinned
at that version, which defeats runtime feature installation under Nuplane Strategy B.

**Independent Test**: Build a commit that changes only `src/Elsa/Tasks`, then inspect the produced
`.nupkg` files: exactly one package version advanced, and its declared floor on `Elsa.Tasks.Core` is
Core's current version rather than its own.

**Acceptance Scenarios**:

1. **Given** a commit touching only files owned by `Elsa.Tasks`, **When** the pipeline runs, **Then**
   `Elsa.Tasks` advances and no other package version changes.
2. **Given** that build, **When** the `Elsa.Tasks` nuspec is inspected, **Then** its dependency on
   `Elsa.Tasks.Core` states Core's current version, not the version of `Elsa.Tasks`.
3. **Given** a Line A contract change, **When** the pipeline runs, **Then** every Line A package
   moves to the same new version and no Line B version changes.
4. **Given** any produced package, **When** its dependency ranges are inspected, **Then** each range
   on an Elsa package carries an upper bound at the next major (FR-007).

---

### User Story 2 - Land a change without touching a version number (Priority: P1)

A contributor fixes a bug and opens a pull request. They edit no `<Version>` element, and two
concurrent pull requests touching the same package do not conflict on a version line or race each
other at publish time.

**Why this priority**: Hand-maintained per-package versions were the main objection to per-package
versioning, and they bring merge conflicts on hub packages plus a publish race where two pull requests
pass their gates independently and the second turns `main` red on merge.

**Independent Test**: Build the same commit twice on different machines and compare every produced
version; then merge two branches that both touch one package and confirm no version conflict.

**Acceptance Scenarios**:

1. **Given** a commit, **When** the version computation runs twice, **Then** it produces identical
   versions both times.
2. **Given** two branches that both touch `Elsa.Tasks`, **When** both merge, **Then** neither
   conflicts on a version, because no pull request edits a version or the last-published record; the
   next publish advances `Elsa.Tasks` to one past its last published version, carrying both changes.
3. **Given** any project in `src/`, **When** its `.csproj` is inspected, **Then** it declares no
   literal `<Version>`.
4. **Given** the packaging workflow, **When** it is inspected, **Then** it injects no global
   `/p:Version`.

---

### User Story 3 - Bump a third-party dependency and have dependents reflect it (Priority: P2)

A maintainer raises a third-party package version in `Directory.Packages.props`. The Elsa packages
whose nuspec lists it advance, because their published nuspec content genuinely changed: those that
reference it, and those that reach it only through their other dependencies, whose nuspec central
transitive pinning writes it into. Packages whose nuspec does not list it stay where they are.

**Why this priority**: `Directory.Packages.props` sits at the repository root and is owned by no
project, so change detection over owned files alone would miss it entirely and publish changed
content at an unchanged version.

**Independent Test**: Bump one third-party package used by a small number of projects, and confirm
exactly the projects whose packed nuspec lists it advance.

**Acceptance Scenarios**:

1. **Given** a commit raising one `PackageVersion` entry, **When** the pipeline runs, **Then** every
   project with an external or pinned-transitive edge to that package (spec 149) advances and no other
   project does.
2. **Given** a commit changing `Directory.Build.props` or `NuGet.config`, **When** the pipeline runs,
   **Then** every project advances, because those inputs affect all of them and no edge exists to be
   precise with.
3. **Given** a commit editing only a comment in `Directory.Packages.props`, **When** the pipeline
   runs, **Then** no project advances.
4. **Given** a commit raising only the pin of a package no project references directly, such as a
   security fix to `Microsoft.OpenApi`, **When** the pipeline runs, **Then** exactly the projects whose
   nuspec lists it advance, so every published nuspec that names it carries the fixed floor.

---

### User Story 4 - Publish previews that behave like releases (Priority: P2)

A developer testing against the preview feed sees packages that carry the same version scheme and the
same dependency floors they will carry at release, so the runtime-install path can be validated before
4.0 ships.

**Why this priority**: A preview scheme that flattens everything onto one shared counter reproduces
the floor inflation this work removes, and we would not catch it until release.

**Independent Test**: Inspect two consecutive preview builds and confirm unchanged packages kept their
versions and their floors did not move.

**Acceptance Scenarios**:

1. **Given** a build from `main`, **When** packages are produced, **Then** each carries
   `<major>.<minor>.<patch>-preview` with no run-number counter, and the patch is computed per
   FR-002.
2. **Given** a build from a branch, **When** packages are produced, **Then** each carries a
   branch-scoped prerelease label that cannot collide with a future `main` version, and none is
   pushed to a feed.
3. **Given** two consecutive `main` builds where one package changed, **When** the feed is inspected,
   **Then** only that package has a new version and the rest are unchanged.

---

### Edge Cases

- A package whose own files did not change but whose dependency floor moved: covered by FR-006a. It
  is not packed, and its published artifact stays correct because the newer dependency satisfies the
  floor it already declares.
- A publish that succeeds for some packages and fails for others: the last-published record moves
  only for the packages whose push succeeded, so the failed ones are still changed and the next run
  recomputes the same version for them. Those versions were never pushed, so the retry is an ordinary
  push.
- A push that reaches the feed but is not recorded — the run crashes before its write-back, or a push
  times out after the upload completed: the next run computes a version the feed already holds, and the
  feed rejects the push. FR-018 compares the rejected package's input fingerprint with the feed's copy.
  When they match, the push had in fact happened, so the record advances and the run continues; nobody
  intervenes. Without this, every later run would recompute the same version and fail on it
  indefinitely until an operator stepped in, because nothing else may write the record: not a read
  of the feed (FR-013), and not a pull request, since the record is not on `main` (FR-014).
- A genuine collision — the feed holds the computed version with different inputs, for example after
  history was rewritten or a record was lost: FR-018 fails the publish naming the package, the version
  and both fingerprints, and an operator settles it with the repair workflow (FR-019). The feed's copy
  is never overwritten.
- A revert: it is a change against the last published state, so it increments the patch. A revert
  that restores exactly the last published state, before anything else has been published since, is
  not a change and publishes nothing.
- A rewritten history on `main`: versions renumber. Accepted, and recorded as an operational
  constraint rather than defended against, because the last-published record and change detection
  both read history (ADR 0067, Consequences).
- A commit touching only files owned by no project: no package advances.
- A commit editing only documentation inside a project directory: no package advances, per FR-002a.
- A project that later starts shipping a file kind currently treated as non-affecting: that kind
  becomes package-affecting for that project, which is why FR-002a defines the exclusion by effect
  rather than by extension.
- A package whose directory moves with no content change: it is marked changed and its patch
  advances by one anyway (ADR 0067, Consequences). Eager, never wrong.
- A newly added project: it has no last-published record, so it is first published at patch 0 and
  the record is created from that publish.
- A project deleted and later re-added with the same package id: its record was never removed, so it
  continues at one past its last published version rather than restarting at patch 0.
- A package id renamed: the new id has no record and starts at patch 0; the old id's record is kept,
  unchanged, in case that id is ever reused.
- A package id whose last-published record is lost while the feed still holds versions of it: the
  computation produces a version the feed already has, and FR-018 fails the publish rather than
  overwriting it, since the feed's copy was built from different inputs; the repair workflow (FR-019)
  then sets the record from the feed. A bad bootstrap can still cause this; a pull request cannot,
  because the record does not live on `main` (FR-014).

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Line A packages MUST take their version from a single `ElsaContractsVersion` property.
  Line B packages MUST take `major.minor` from a single `ElsaVersion` property. Membership comes from
  the dependency map.
- **FR-002**: The patch digit MUST be computed from the package's last-published record (FR-014).
  Unchanged, the package keeps the recorded patch and is not published. Changed, its patch is
  exactly one past the recorded patch. A package is changed when its package-affecting inputs at the
  commit being built differ from those at the commit in its last-published record: its owned files,
  with ownership resolved from the dependency map at each of the two commits, minus the
  non-affecting files of FR-002a, plus the repository-wide inputs of FR-003 and FR-004. The
  comparison is between the two trees, not a walk of the commit history, so it does not depend on
  git following a rename. It is a boolean: any difference in paths as well as content counts as a
  change, and paths take no part in computing the number (ADR 0067, Decision). If the recorded
  version's `major.minor` differs from the current `ElsaVersion`/`ElsaContractsVersion` property,
  the patch starts at 0. A package id with no last-published record is a newly added project: it is
  first published at patch 0 and the record is created. Because records are never removed (FR-014),
  a package id without one has never been published. A change of package id is a new package, not a
  move, and has no record of its own; the old id's record is kept, unchanged. For Line A, change
  detection and the increment apply to the line as a whole: any changed member marks every member
  changed, and all move together to one past the line's last published version (consistent with US1
  acceptance scenario 3).
- **FR-002a**: A change to an owned file that does not affect the produced package MUST NOT advance
  the version. Documentation inside a project directory is the motivating case: a README edit ships
  nothing and must not oblige consumers to take a new package. The excluded set MUST be defined as
  files that do not contribute to the package artifact, rather than as a fixed list of extensions, so
  that if a file kind starts shipping it stops being excluded. A README packed through
  `PackageReadmeFile` is the worked example: no project sets that property today, so READMEs ship
  nothing; were one to set it, that project's README would become package-affecting.
- **FR-003**: A change to an entry in `Directory.Packages.props` MUST advance every project whose
  nuspec lists the affected package, and only those projects: each with an external edge to it, and
  each with a pinned-transitive edge to it, a package it reaches only through its other dependencies
  whose pin central transitive pinning writes into its nuspec (spec 149 FR-012). A project whose set
  of pinned-transitive edges changes MUST advance too, since its nuspec changed. A publish MAY also
  name packages to advance although none of their inputs changed (force-advance), with a stated
  reason that the computation records on each of them; a forced package advances exactly as a
  changed one does, and FR-012 holds for it.
- **FR-004**: A change to a repository-wide build input that has no external edge, specifically
  `Directory.Build.props` and `NuGet.config`, MUST advance every project.
- **FR-005**: No `.csproj` under `src/` may declare a literal `<Version>`, and the packaging workflow
  MUST NOT inject a global `/p:Version`.
- **FR-006**: The pipeline MUST pack and push only the affected set, and MUST derive that set
  locally from the repository: the last-published records in the record file (FR-014) and the commit
  being built, per FR-002. The record for a package id MUST be updated only after that package's
  push has succeeded. The set MUST NOT be derived from a query against the target feed, because that
  would make a correct build depend on network availability and feed consistency, nor from state
  held in CI, because that would make the same commit produce different results across re-runs.
- **FR-006a**: A package whose own files did not change MUST NOT be packed, even when a package it
  references has advanced. Its published artifact already declares a floor that the newer dependency
  satisfies, so repacking it would publish different content at an unchanged version and would raise
  its floor for no reason.
- **FR-007**: Every range on an Elsa package in a nuspec MUST carry an upper bound at the next major.
  A third party's range carries none.
- **FR-008**: While the 4.0 line is unreleased, every produced package MUST carry a `-preview` label
  with no counter. Builds from a branch MUST carry a branch-scoped label instead; they pack for CI
  artifacts and MUST never push to a feed.
- **FR-009**: Version computation MUST be deterministic for a given commit and a given revision of the
  last-published record (FR-014), independent of machine, clock, build number and working-directory
  state.
- **FR-010**: The last-published record MUST supply only the patch. Major and minor MUST come from
  the MSBuild properties, so the version is defined in one place.
- **FR-011**: The pipeline MUST NOT push with `--skip-duplicate`. An unchanged package is never pushed
  (FR-006), so a push rejected because the version already exists always concerns a changed package,
  and it MUST be settled by FR-018 rather than skipped. The feed answers a push of an existing version
  the same way whether its content is identical or different, so skipping would hide exactly the
  collision this requirement exists to catch.
- **FR-012**: A monotonicity gate MUST fail the build when a changed package's computed version is
  not greater than its last published version, naming the package, both versions, and the paths that
  marked it changed. The patch is monotonic by construction, always one past the last published
  value, rather than a count that happens to increase (ADR 0067, Consequences).
- **FR-013**: The pipeline MUST NOT repair or infer a last-published record from the feed; doing so
  would reintroduce the feed dependency FR-006 forbids. Two narrow reads are permitted, and neither
  derives what to publish: FR-018 reads the fingerprint of the one version a rejected push just
  targeted, to confirm a push the pipeline itself made; and the operator-run repair workflow (FR-019)
  reads the metadata of the version it is asked to settle. Publishing depends on the dependency map and
  the record file being correct, not merely present: a record that lags the feed makes the pipeline
  compute a version the feed already holds, and FR-018 is the backstop: it settles a push that had
  already landed, and fails the publish rather than overwriting the feed when the inputs differ.
- **FR-014**: The last-published record MUST be stored as `published-versions.json` on a dedicated
  `publish-state` branch, never on `main`: one entry per package id, sorted by package id, with
  deterministic serialization and no timestamps, so each commit's diff reflects only substantive
  changes. The file MUST also name the `main` commit its most recent publish was built from (FR-021).
  It MUST be written only by a publish from `main`, by the repair workflow (FR-019), or by the one-off
  bootstrap. A publish MUST add or update only the entries for packages whose push succeeded (FR-006).
  No entry MUST ever be removed.
- **FR-015**: `publish-state` MUST be protected against deletion and force pushes and MUST require no
  status checks, so the workflow's own token can push to it while its history cannot be rewritten.
  The record is kept off `main` deliberately: writing to `main` would need an identity able to bypass
  `main`'s required checks, and GitHub cannot limit such a bypass to a single file, so it would be an
  identity able to push any unchecked commit to `main`. Because the record is not on `main`, no pull
  request can change it and no check is needed to stop one. Only a publish, the repair workflow and
  the bootstrap push to `publish-state`; any other commit there is a defect, visible in its history.
- **FR-016**: Because the record never lives on `main`, no commit on `main` changes it: FR-002's
  change detection and FR-004's repository-wide inputs never see it, and a write-back never marks any
  package changed.
- **FR-017**: Write-backs MUST be pushed with the workflow's own token (`GITHUB_TOKEN`). Pushes made
  with that token start no further workflow runs, and they land on `publish-state` rather than
  `main`, so a write-back can never trigger a publish of its own.
- **FR-018**: Every packed package MUST carry, in its metadata, an **input fingerprint** — a digest of
  exactly the package-affecting inputs FR-002 compares — and the commit it was built from, as the
  nuspec's `repository` `commit`. The fingerprint MUST NOT be computed from the built bytes: assemblies
  embed the source commit in their informational version, so identical inputs built at two commits
  produce different bytes. When a push is rejected because the version already exists, the pipeline
  MUST read that version's fingerprint from the feed. If it equals the fingerprint just packed, the push
  had already happened: the pipeline MUST record the version as published (FR-014) and continue. If it
  differs, or cannot be read, the pipeline MUST fail the publish naming the package, the version and
  both fingerprints, and MUST NOT overwrite the feed's copy.
- **FR-019**: A genuine collision MUST be settleable by a manually triggered repair workflow run from
  `main`. It takes one package id and a stated reason, reads the version the feed holds at the
  collision together with that version's source commit (FR-018), and sets the package's record entry to
  them, so the next publish computes one past the feed's version and publishes the current content.
  It MUST refuse an entry lower than the current one, keeping the record monotonic (FR-012), and its
  write-back commit MUST name the package, the old and new entries, the reason and who ran it. It
  writes to `publish-state` the same way a publish does (FR-017), and besides a publish and the one-off
  bootstrap it is the record's only writer.
- **FR-020**: Publish runs MUST be serialized — at most one publishing at a time, with a run in
  progress never cancelled. A queued run MAY be dropped in favour of a newer one, because change
  detection compares against each record's commit rather than the previous run, so the newer run
  publishes every change the dropped run would have. Without serialization, two quick merges compute
  the same version for the same package and their write-back commits race.
- **FR-021**: A publish MUST only move forward along `main`. It MUST refuse to publish unless the commit
  it is building is the `main` commit the record names as its most recent publish (FR-014), or a
  descendant of it. Otherwise a re-run of an older workflow run would compare its older content with a
  newer record and could publish that older content at a higher version.

### Key Entities

- **Version line**: Line A or Line B, declared per project in the dependency map.
- **Last-published record**: per package id, in `published-versions.json` on the `publish-state`
  branch (FR-014) — not in spec 149's dependency map, and not on `main`: the version last pushed to the
  feed and the commit that version was built from. Committed state, written only by a publish from
  `main`, the repair workflow or the bootstrap, never by a contributor or a pull request. A one-off bootstrap publish seeds it for every package id before the mechanism is
  enabled. Never removed: a record whose package id no longer has a project — the project was
  deleted, or the package id was renamed — stays in the file, so an id that returns continues from
  its last published version rather than restarting.
- **Affected set**: the packages changed since their last-published record, per FR-002's change
  detection plus the repository-wide input rules, and the packages a force-advance names (FR-003).

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A commit touching one project advances exactly one package version.
- **SC-002**: No produced nuspec declares a dependency floor higher than the referenced package's
  actual current version.
- **SC-003**: Building the same commit twice produces identical versions for every package.
- **SC-004**: A third-party version bump advances exactly the projects whose nuspec lists it, whether
  they reference it or reach it only transitively.
- **SC-005**: Two pull requests touching the same package merge without a version conflict, and
  neither turns `main` red at publish.
- **SC-006**: A preview build republishes no package whose owned files did not change.
- **SC-007**: A build advancing only a contract package leaves every dependent package's published
  artifact untouched, and those artifacts still resolve against the new contract version.
- **SC-008**: The affected set is computed without contacting the feed, and is identical whenever the
  same commit is built against the same revision of `publish-state`, on any machine: both come from
  the repository.
- **SC-009**: A commit that changes only documentation advances no package version and publishes
  nothing.
- **SC-010**: A package moved to a new directory with no content change publishes at exactly one
  past its last published version.
- **SC-011**: No produced package version is lower than or equal to its last published version
  (monotonicity gate).
- **SC-012**: A publish write-back changes nothing on `main` and starts no workflow run
  (FR-016, FR-017).
- **SC-013**: A package id whose project is deleted and later re-added, or renamed and later reused,
  publishes at exactly one past its last published version, because its record was never removed.
- **SC-014**: A re-run of a publish for a commit older than the record's most recent publish refuses
  to publish (FR-021).

## Assumptions

- Spec 149 has landed, so the dependency map supplies project nodes, ownership resolution, typed
  external edges and each packable project's package id.
- A one-off bootstrap publish seeds the last-published record for every package id before the
  mechanism is enabled, so change detection has something to compare against from the first run.
- Spec 149's generator never reads or writes the record file, and its freshness check does not cover
  it: the record lives outside the dependency map entirely, so it is not among the tree-derived
  parts spec 149 regenerates or checks for staleness (spec 149, FR-011).
- At the 4.0 GA cut, `4.0.0` is the product release identifier, not a uniform package version.
  The approved stable package set advances using the ordinary calculator and drops the preview label
  (FR-002, FR-008, FR-012); Line A remains coordinated, Line B independent. No record is lowered,
  removed or reset. Final stable identities are built in a non-publishing candidate mode, qualified
  as immutable artifacts and promoted without rebuilding. See the 2026-12-08 owner decision below.
- Central package management is in use, so external versions are declared in one file.

## Out of Scope

- The magnitude gate that checks a bump against the real public API delta. It needs released baselines
  to compare against and is its own work unit.
- Implementation of the generated release manifest and immutable promotion path is tracked under #2085
  (#6732, #6733, #6734); the version continuity and candidate invariants below govern those work units.
- Deciding Line A membership. ADR 0067 (amended 2026-09-24) defines it by rule — the contracts every
  host shares with every feature, closed under dependencies. Its list of ten members is a dated record
  (2026-09-29); the list the implementation enforces today is `ElsaVersionLineAMembers` in
  `VersionLines.props`, and the GA inventory review (GA-001) decides what is current at the cut. This spec
  only consumes the line each project is declared on. Which assemblies each host shares is the clean host
  specification's concern (#1145).

## GA transition decision (2026-12-08)

Owner-approved in [#2085](https://github.com/elsa-workflows/elsa-foundation/issues/2085); see the
amendment to ADR 0067. A uniform `4.0.0` reset is rejected because it sorts below published
`4.0.N-preview` with N greater than zero. Keeping the numeric patch and stripping only the label
would be SemVer-monotonic but would require an exception to the implemented numeric gate.
Use the normal next-patch computation with no label instead; no special reset or suffix-only mode.

- **GA-001:** Compute against a frozen exact source commit, dependency map and publish-state revision
  for the approved stable package inventory and its first-party dependency closure. Excluded and
  retired package IDs retain their records and must not become stable incidentally. The ordinary
  numeric patch and Line A rules remain in force, including first-publication and partial-publish
  rules. Feed observations are validation, not inputs to version allocation. ADR 0080 D4 suspends
  Line A until GA, but as of 2026-12-11 the two-line machinery is still implemented (`VersionLines.props`
  lists ten members, `Directory.Build.props`, `PackageVersioning.props`, `PackageRanges.targets` and the
  calculator apply them) and #2576, which retires it, is open. Reconcile actual contract membership,
  graph/tooling and constitution §E5 (`.specify/memory/constitution.md`, v6.5.1: one version line until
  GA) with the two-line rule at the cut, through the applicable ratification gate. Record the reviewed GA
  inventory in the candidate plan (#6732) and the manifest (GA-004), the host pin closure with the GA-002
  qualification evidence, and the §E5 ratification on #2085. No early policy change is implied. The
  coordinated GA version must exceed every member's previous record; verify against the actual inventory
  rather than assuming the historical member list is current.
- **GA-002:** Provide a non-publishing candidate production mode with final stable package versions.
  It must not publish to public feeds or change publish-state. Qualify actual candidate packages,
  images and Studio distributions in controlled immutable storage; include stable dependency closure,
  host pins, profile locks, API/migration baselines and the approved release gates. Clearing the label
  must not trigger automatic stable publication. Coordinate competing producers and reject a stale
  or invalidated candidate plan. Candidate producer results MUST be ineligible for the downstream
  writers until artifact promotion is separately authorized: `docker.yml` admits any successful
  `Packages` run from `push` or `workflow_dispatch`, and `studio-docker.yml` admits a `Studio Packages`
  run whose publish target is `feedz-preview` or `public-release` with the repository publishing gate
  enabled; neither may accept a candidate run.
- **GA-003:** Build the candidate once using the final package metadata. A preview artifact cannot
  be relabelled as stable without changing it. Release publication must consume the exact qualified
  artifacts, never compile, repack or rebuild them. A release tag identifies the manifest; it is not
  a build trigger. Container tagging and any registry signing transformations must preserve and
  verify the approved producer-artifact relationship. The remaining publication paths are held to
  this: the `Packages` workflow keeps refusing every GitHub Release except the metadata-only
  contributor checkpoint, and the `Studio Packages` `public-release` target, which today takes a stable
  `v4.x.y` tag, derives the version from it and rebuilds before publishing when
  `ELSA_STUDIO_CONSOLIDATED_PUBLISHING` is enabled, MUST refuse until promotion replaces it.
- **GA-004:** Generate a complete immutable product release manifest from verified inventories:
  source, publish-state, candidate and product release identities; exact package IDs, lines and
  versions; original producer identities and artifact digests; supported OCI index/platform digests,
  Studio distributions, profile locks, signed evidence/SBOM/provenance and qualification/approval
  records. Reused unchanged artifacts retain their original producer. Consumers can pin the release
  composition rather than infer package versions from the release number.
- **GA-005:** Promotion requires separately recorded release authorization, exact candidate approval,
  valid artifact evidence, expected publication state and monotonic destination preflight. Preserve
  FR-011, FR-012 and FR-014–FR-021, with additional exact-artifact verification for GA; an input
  fingerprint alone does not establish byte identity. Publish in dependency order, record verified
  outcomes per destination, resume partial/unknown publication only from the same candidate, refuse
  mismatches and never overwrite. Announce completion and resume ordinary stable selective
  publishing only after reconciliation. No public release is authorized by this decision.
- **GA-006:** Establish the first released API surface baseline (where no previous stable baseline
  exists) and complete the public API magnitude gate for subsequent releases (#6735). The migration
  baseline is the one-time squash to one initial migration per context and provider at the announced
  release candidate freeze, tracked in #2580 (ADR 0080 D4); #1976 is closed as a duplicate of #2580 and
  is kept as decision lineage only. Require the #2580 freeze and native provider evidence for the exact
  final candidate. Existing preview qualification is not a substitute for exact final candidate
  evidence.

Implementation units: #6732 (candidate), #6733 (manifest), #6734 (promotion), #6735 (API baseline).
Existing qualification and producer owners retain custody. #2085 remains the GA acceptance index.

## Decisions

Recorded when #2079 implemented the calculator, `tools/versioning/Elsa.Versioning.Calculator`
([README](../../tools/versioning/README.md), which also gives the record's and the output's formats).

- **The line properties live in `VersionLines.props`**, beside the Line A list: `ElsaVersion` and
  `ElsaContractsVersion`, each a single unconditional literal `major.minor`, which the calculator reads
  from the commit being built and refuses anywhere else (FR-001, FR-010). They reach a package through
  FR-002's `major.minor` rule, not as file content, so opening a new Line B minor starts Line B at patch 0
  and leaves Line A where it is.
- **FR-002a excludes only Markdown that no build file names.** Without evaluating MSBuild the calculator
  cannot show that any other kind ships nothing: build packages read files by convention alone (the
  package-manifest generator reads a project's `elsa-package.overrides.json` whenever it exists). So every
  other owned file counts, and a Markdown document counts once an item or property in the project's build
  files names it — the `PackageReadmeFile` case.
- **FR-004's repository-wide inputs are the files every build of a package reads**: each
  `Directory.Build.props`, `Directory.Build.targets`, `Directory.Build.rsp`, `NuGet.config`, `global.json`
  and non-root `Directory.Packages.props` at or above its project, and every file those or its own MSBuild
  files import — which is how `VersionLines.props` counts. Comments and layout in them take no part, as
  US3 scenario 3 has it for `Directory.Packages.props`. An import that cannot be resolved statically is
  refused rather than guessed at.
- **FR-003 follows the nuspec, transitive pins included, with a force-advance beside it** — the owner's
  decision of 2026-09-27 on #2092, options (c) and (d) of the four put to them, which #2117 implements. With
  `CentralPackageTransitivePinningEnabled`, NuGet writes a pinned package into the nuspec of every
  project whose graph reaches it, through a package or a project reference, even when the pin does not
  raise its version. Spec 149's dataset records those as pinned-transitive edges (its FR-012, read from
  the list pack itself reads), and a package's inputs hold the `Directory.Packages.props` entries of every
  package it has an external or pinned-transitive edge to. So a bump of a pure pin such as
  `Microsoft.OpenApi`, a security fix among them, advances exactly the packages whose nuspec lists it, and
  Line A moves when one of its members' nuspecs does: that is the truthful outcome, since the member's
  package content changed. A package whose set of pinned-transitive edges changes advances although no
  pin moved — for instance when a package it references starts referencing a pinned package — which
  narrows FR-006a as a major advance does: its own files are unchanged, but its nuspec is not. The tool
  package `dotnet-elsa` declares no dependencies; its pinned-transitive edges are the pinned packages whose
  assemblies it carries, which change its content the same way. A widely used pin reaches most packages.
  Measured on 2026-09-27, `Microsoft.Extensions.Primitives` reaches 76 of the 129 packages and
  `Microsoft.Extensions.DependencyInjection.Abstractions` 92. Both reach Line A, so bumping either one
  alone advances 85 and 97 packages respectively. The force-advance is the escape
  hatch at publish time for a change no input shows: the calculator's `--force-advance` names packages and
  `--force-reason` says why; each advances as a changed package does, with the reason among its reasons in
  the output, and a name the commit has no package for is refused rather than advancing nothing. Everything
  else in `Directory.Packages.props` advances every package (FR-004).
- **A tool package's inputs include everything it carries.** `dotnet-elsa` packs as a tool, which carries
  the builds of the projects it references, `Elsa.Cli.Worker` among them, instead of declaring ranges on
  them, so FR-006a's reasoning does not reach it. Its inputs are the files of its whole reference closure,
  and it advances whenever a package it carries advances.
- **A major advance reaches the packages that reference it.** FR-007 bounds every range below the next
  major, so a dependent's published artifact does not accept its dependency's new major; the dependents
  advance with it, as ADR 0067 has it ("only a major change propagates through the reverse closure"). This
  narrows FR-006a, which is written for compatible advances.
- **A partly pushed Line A is completed, not moved.** When a publish pushed some Line A members and not
  others, and nothing changed since, the members left behind are pushed at the version the rest were — the
  partial-publish edge case applied to a line that moves as one.
- **A rewritten `main` stops publishing until the record names a commit of the new history.** The record's
  latest publish is no longer an ancestor of the rebuilt commits, so FR-021 refuses rather than renumbering
  silently; the renumbering the edge case describes follows only once the record is settled, which the repair
  workflow's `last_publish_commit` reset mode does (Decisions, 2026-09-28).
- **A dependency map that does not describe its commit is refused** — a project without a node, or a Line A
  that disagrees with `VersionLines.props` — since a project the map misses would own nothing and never
  publish.

Recorded when #2080 made packing read the calculator's output
([README, Packing](../../tools/versioning/README.md#packing)).

- **FR-007 bounds every range on an Elsa package, and no other** — the owner's decision of 2026-09-27 on #2092. An
  Elsa package is a project reference, or any package the dependency map records as one this repository produces.
  A third party's range is left exactly as central package management restores it. Bounding it would fail loudly, as
  `NU1608` or `NU1107` for a consumer who moves past the bound on the next .NET major, where leaving it open lets
  NuGet select a new major nobody built against; NuGet's own guidance is not to cap third-party packages, and the
  band ADR 0067 bounds is this repository's own. The bound is `(x+1).0.0` exclusive, as FR-007 and ADR 0067 write
  it; NuGet orders a prerelease of the next major, such as `5.0.0-preview`, below `5.0.0`, so such a range still
  admits it, and the owner kept that form the same day rather than bounding at `(x+1).0.0-0`.
- **A package keeps the recorded version of each package it references that is not being published** — label
  included, so a branch build's range on an unchanged package starts at the version on the feed, not at one carrying
  the branch's label (SC-002).
- **FR-008's label is data at the commit being built.** Main's label is `ElsaPrereleaseLabel` in `VersionLines.props`,
  `preview` until the lines are released and empty after; a branch's is `branch-` and its sanitized name. Unlike the
  two line properties, the label is ordinary content, so emptying it advances every package; the release itself is
  #2085's to shape.
- **Branch builds pack for CI artifacts and never push** — the owner's decision of 2026-09-27 on #2092. A branch label
  names the branch, not the commit, so two commits on one branch compute one version with different contents, and a
  feed would hold one of them behind a version the other also claims. Previews come from `main`. `packages.yml` packs
  a branch build for its run's artifact and pushes nothing.
- **A computed build stamps the package version on its assemblies too; a dev build does not.** With the calculator's
  output, `Version` is the package version, as `packages.yml`'s `/p:Version` makes it today. Without it only the
  package version is `<major.minor>.0-dev`: CLR activity versions and assembly-qualified names derive from the
  assembly version, and committed baselines hold them, so a dev build keeps the SDK's default.
- **FR-018's fingerprint is a file in the package**, `elsa-input-fingerprint.json` at its root, because NuGet has no
  custom nuspec metadata and silently drops an element it does not know; "in its metadata" is met by the source
  commit, which is the nuspec's `repository` `commit`, and by the fingerprint travelling in the package itself.

Recorded when #2081 and #2082 made `packages.yml` publish through `tools/versioning/Elsa.Versioning.Publisher`
([README, Publishing](../../tools/versioning/README.md#publishing)).

- **Whether `publish-state` exists decides what a push to `main` does.** Before it exists, a push to `main` packs every
  package at the bootstrap's versions as a dry run, and publishes nothing; its job summary says the bootstrap is
  pending. The bootstrap is a manual run of the workflow from `main` with `bootstrap: true`, because the owner's
  decision of 2026-09-27 on #2092 makes the first publish wait for their go. It refuses when `publish-state` exists,
  and while the feed holds, for any package it would push, a version that does not sort below the one it would push:
  the old `4.0.0-preview.N` and branch builds sort above `4.0.0-preview` or beside it, and the owner removes them
  first. A feed that cannot list a package's versions refuses it too. A bootstrap that stops part way records what it
  pushed, so the next push to `main` publishes the rest as first publishes.
- **A publish pushes in dependency order and stops at its first failure**, so no package reaches the feed with a range
  on a version the feed does not hold as computed; what did land is recorded, per the partial-publish edge case.
- **A push FR-018 confirms is recorded at the commit being built**, not at the feed copy's source commit: the equal
  fingerprint shows the two commits hold the same inputs, so change detection against either agrees, and FR-013 keeps
  the feed from supplying anything the record holds. The recovery needs no intervention when the next run sees the
  same inputs for the unrecorded package, as a re-run or any later commit that leaves the package alone does. A later
  commit that changes the package before any run records it computes the version the feed already holds, from other
  inputs, and FR-018 fails the publish for the repair workflow (FR-019).
- **The publish job re-establishes what the pack job assumed**: it asks the remote for `publish-state` again and
  refuses when a publish finds it moved since the versions were computed, or the bootstrap finds it existing; and it
  recomputes and requires the pack job's exact output, which runs FR-021 again. The write-back is one commit on top of
  the tip the plan named, pushed without force, so a branch that moved anyway rejects it and fails the run, and the
  next run records the packages through FR-018.
- **FR-020 serializes the whole run, not only the push**: every run from `main` shares the concurrency group
  `publish-state` from its plan to its write-back, since two runs computing against one record revision is the race
  FR-020 exists to prevent. The repair workflow writes `publish-state` too, and joins the group.
- **A branch build computes against the newest record revision whose latest publish it descends from**, or an empty
  record when none is. FR-021 would otherwise refuse every branch cut before `main`'s latest publish, and a branch
  build pushes nothing for the gate to protect.
- **A GitHub Release publishes nothing until the 4.0 release cut, #2085**; its job fails and says so. The release path
  it replaces stamped a global `/p:Version` and pushed with `--skip-duplicate` to feedz.io and nuget.org, which FR-005
  and FR-011 forbid, and uniform `4.0.0` would sort below computed `4.0.N-preview` where N > 0 (resolved in the
  2026-12-08 GA transition decision above). Failing is the
  loud choice: a release that quietly published nothing, or published the old way, would each look like success.
- **Amendment, 2026-10-07 (#2426/#2478):** the owner accepted one metadata-only contributor checkpoint exception: only
  a `prereleased` or `published` action with `prerelease: true` and a valid `contributor-preview-YYYY-MM-DD.N` tag may
  succeed. It creates no package artifact or feed write, and is excluded from the Docker image path. Ordinary and
  stable releases retain the refusal above until the reviewed, separately authorized promotion path
  is implemented; this documentation amendment does not enable it.

Recorded 2026-09-28, when #2083 gave the repair workflow its `last_publish_commit` reset mode
([README, Repair](../../tools/versioning/README.md#repair)).

- **The reset names a commit on `main` directly, with a reason.** An operator runs the repair workflow with
  `--main-commit`, which resets `last_publish_commit` to that commit and records why in the write-back, rather than
  computing it from anything the feed or the record already holds — a rewritten `main` leaves nothing else to compute
  it from.
- **A commit that is not on `main`'s history, at the commit the workflow runs from, is refused.** `--main-commit` must
  be an ancestor of, or equal to, `--commit` — the commit the repair workflow runs from, `main`'s tip — or the run
  refuses rather than pointing the record at history it does not descend from. Unlike a package's entry, which a
  repair never lowers (FR-012), the reset may move `last_publish_commit` backwards: that is exactly how an operator
  undoes a forward move a rewrite invalidated.
- **The write is non-forced, in the `publish-state` concurrency group.** The reset pushes onto the tip the run read
  (FR-017) the same way a publish's write-back does, so a write that lands while the run is in flight is never
  overwritten, and it joins the group every run from `main` shares (FR-020).
