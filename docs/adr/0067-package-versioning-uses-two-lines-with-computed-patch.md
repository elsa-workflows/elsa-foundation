---
status: proposed
date: 2026-08-07
amended: 2026-12-08
decision_context: FR-1 discussion on issue #1144, agreed by Joey Barten, Sipke Schoorstra and Frans van Ek
amendment_context: 2026-09-22, patch derivation changed from commit height to last-published state after the rename hazard was measured; agreed on PR #1948 by Frans van Ek, Joey Barten and Sipke Schoorstra, the same three who agreed the original. 2026-09-24, Line A membership is defined by a rule rather than a heuristic, which settles the six undecided packages; proposed by Sipke Schoorstra and, on 2026-09-25, recorded by him as agreed on behalf of Frans van Ek and Joey Barten. 2026-09-24, the last-published record moves out of the generated dependency map into its own committed file that only publishing, or its audited repair workflow, writes, and on 2026-09-25 onto a dedicated publish-state branch so that writing it needs no bypass of main's protection; proposed by Sipke Schoorstra and, on 2026-09-25, recorded by him as agreed on behalf of Frans van Ek and Joey Barten. 2026-09-28, Line A sharing corrected: both hosts now share all ten (#2130, #2126); approved by Sipke Schoorstra. 2026-09-29, host-composed shares: every host also shares Elsa.Cluster.Core and Elsa.Persistence.Schema, kept on Line B by the rule; the sharing decided by Sipke Schoorstra on #2093 (2026-09-28), delivered by #2143. 2026-09-29, every Elsa assembly's AssemblyVersion is its line's major, so a host's shared-assembly entries can match; decided by Sipke Schoorstra on #2092 (2026-09-29), delivered by #2150 on Nuplane 0.0.11-preview.94. 2026-09-29, Elsa.Foundation.Host additionally shares Elsa.Persistence.EntityFramework and EF Core, which it now carries for its EF cluster membership provider (ADR 0076, amended 2026-09-29); decided by Sipke Schoorstra on #2093, delivered by #2151.
superseded_in_part_by: ADR 0080 D4 (2026-10-10), Line A retired until GA; one version line, computed patch kept
---

> **Line A retired until GA** by [ADR 0080 D4](0080-elsa-4-simplification-decisions.md#d4--pre-ga-cleanup). Every package uses one version line until GA; the computed-patch and selective-publishing rules below still apply.

# Package versioning uses two version lines with a computed patch digit

## Context

Every push publishes all 151 packable projects at a single injected `4.0.0-preview.<run_number>`.
Because `dotnet pack` derives each nuspec dependency range from the referenced project's version, a
uniform version makes every feature declare that it requires the contract packages at that same
version, even when an older one would satisfy it.

That inflated floor is not cosmetic. Under Nuplane Strategy B the host pins a contract surface and
features arrive at runtime, so an inflated floor means **a feature can only be installed into a host
already pinned at the feature's own version**. Every feature update drags a host upgrade behind it,
which defeats runtime feature installation.

Two measurements taken over the repository's full history (2026-05-08 onward, 1030 commits touching
`src/`) shaped the decision:

- A commit touches a median of two projects; 46% touch exactly one; 53% touch no contract package at
  all. Per-package version maintenance is therefore small, not large.
- The `.Core` suffix is not a stability boundary. `Elsa.Workflows.Runtime.Core` has 281 commits, the
  most-churned project in the repository, against 4 for `Elsa.Pipelines.Core` and 7 for
  `Elsa.Events.Core`. A contract bundle defined by naming would move constantly and be worthless to
  pin. (Commits touching a project, not public API deltas, and the period is pre-release.)

## Decision

**Two version lines.**

**Line A, the host baseline.** The cross-cutting contract packages a host pins share one version that
moves only when the contract surface changes, under framework §4.2 SemVer.

**Line A is the set of contracts every host shares with every feature, closed under dependencies.** A
package belongs on Line A when its types cross the boundary between separately loaded units — host and
feature, or one feature and another — for every domain, so that a feature carrying its own copy would see
types that do not match the host's. And the set is closed: a Line A package depends only on Line A
packages, because a Line B dependency's floor moves with every release and would drag the baseline with
it. A domain's `.Core` is shared only within its own domain, and stays on Line B.

Membership, as decided on 2026-09-29, is `Elsa.Primitives`, `Elsa.Events.Core`, `Elsa.Tasks.Core`,
`Elsa.Serialization.Core`, `Elsa.Mediator.Core`, `Elsa.Attention.Core`, `Elsa.Expressions.Core`,
`Elsa.Pipelines.Core`, `Elsa.Locking.Core` and `Elsa.Caching.Core`. This is a dated record, not the
approved GA closure; see the 2026-12-08 amendment below for the current state of the implementation.
`Elsa.Caching.Core` has since been removed with the caching packages
([#7351](https://github.com/elsa-workflows/elsa-foundation/pull/7351)).

*Amended 2026-09-24.* Membership was first chosen on cross-domain reach and low churn. That heuristic left
six packages undecided and could not say which way the next borderline package should go, so it is
replaced by the rule above. Applied to the six, measured against the tree on 2026-09-24:

- `Elsa.Pipelines.Core` is **required by the closure**: `Elsa.Events.Core` and `Elsa.Mediator.Core`
  reference it directly, and `Elsa.Serialization.Core` transitively. It is also small and stable — six
  public types, seven commits over the repository's history.
- `Elsa.Locking.Core` and `Elsa.Caching.Core` are **cross-cutting contracts** — not any one domain's —
  that `Elsa.Workbench` already shares, each with three public types and seven and eight commits
  respectively.
- `Elsa.Http.Core` is the Http domain's own contract — 41 public types and the most change of the six,
  19 commits — and stays on Line B with its domain.
- `Elsa.Expressions.JavaScript.Core` belongs to an optional engine; a host without JavaScript should not
  pin it. It stays on Line B with the Expressions domain.
- `Elsa.Modularity.Core` is host composition machinery that no feature binds to — one other domain
  references it, and no shared assembly depends on it. It stays on Line B.

`Elsa.Persistence.Core` was a member in the original text and was removed on 2026-09-01, when the project
itself was deleted.

**Host-composed shares.** *Amended 2026-09-29.* Every host also shares a small set of Line B packages: the contracts
of what a host composes once on its own container rather than in a shell, which a package reaches only if it sees the
host's types. Cluster membership is selected per host, on the host container
([ADR 0078](0078-workflow-executions-are-virtual-actors-and-cluster-membership-is-a-foundation-contract.md), amended
2026-09-27; spec 183, FR-017), and every EF module's schema finalization gate and every feature that waits for a
finalized schema version reach it. An EF module arrives as a package that carries its own copy of
`Elsa.Persistence.EntityFramework` in a load context of its own, so the types it reaches membership through must not
be defined there. The set is:

- `Elsa.Cluster.Core`, the membership contract and the shared dormancy check;
- `Elsa.Persistence.Schema`, the EF-free half of the schema-family surface: the finalization gate's view of the
  fleet, what a host observed of the finalization records, the registry of a container's gates that the dormancy
  check reads, the finalization record's model and status, and the reflection-only reader of family declarations.
  The assembly declares its own namespaces, `Elsa.Persistence.Schema` and `Elsa.Persistence.Schema.SchemaFinalization`,
  not those of `Elsa.Persistence.EntityFramework`, so a type's namespace names the assembly that owns it.

They are not Line A under the rule above. Their types cross the boundary between host and package for the
persistence and cluster domains, not for every domain, and they change with the cluster-safe schema rollout rather
than stabilising with the baseline; placing them on Line A would move the baseline with every step of that work. So
they keep Line B's computed patch, and the cost of sharing a Line B package applies to them as it does to the domain
`.Core` packages `Elsa.Workbench` already shares: a host pins its copy, and where it declares the package
host-provided, as every build with computed versions does, a feed package that needs a newer one is refused at
reconciliation rather than loaded against the older copy. Like every share they are closed under Elsa project
dependencies, and each reaches only Line A, so sharing them drags in no other domain. `SharedAssemblyClosureGuardTests`
fails the build when a host does not share both or does not carry them, and `HostProvidedPackagesGuardTests` holds
their declarations in step with every other share. A further package joins this set only when a host composes on its
own container something packages must reach by type. Sharing them on every host was decided by Sipke Schoorstra on
[#2093](https://github.com/elsa-workflows/elsa-foundation/issues/2093) (2026-09-28), leaving open whether as a named
share or as an addition to Line A; keeping them off Line A is this rule's answer. Delivered by
[#2143](https://github.com/elsa-workflows/elsa-foundation/issues/2143).

*Amended 2026-09-29 ([#2151](https://github.com/elsa-workflows/elsa-foundation/issues/2151)).* `Elsa.Foundation.Host`
also shares `Elsa.Persistence.EntityFramework` and EF Core's `Microsoft.EntityFrameworkCore`, `.Abstractions` and
`.Relational`, because it now carries them for its EF cluster membership provider
([ADR 0076](0076-persistence-tooling-runs-inside-the-host-closure.md), amended 2026-09-29). They are not host-composed
shares by the rule above, since no package reaches membership through them; they are shared because, once a host
carries `Elsa.Persistence.EntityFramework`, its copy must be the only one its modules bind, or `dotnet elsa persistence`,
which runs through the host's copy, cannot see them. So on that host an EF module binds the host's copy whenever the major
matches, and one built against another major is refused when it loads. `Elsa.Workbench` carries
the assembly but does not share it, and keeps the shape the paragraph above describes.

**Line B, everything else.** All features and all domain `.Core` packages share `major.minor` across
the repository, with the patch digit per package. A domain's `.Core` ships with its domain, because a
domain is a delivery unit.

**The patch digit is computed, not authored.** No `<Version>` element is hand-edited anywhere.

*Amended 2026-09-22.* The patch was originally the count of commits touching a package's own files
since the release tag. It is now derived from the package's **last published version, recorded per
package id in the dependency map**: a package whose own files changed since it was last published
increments its patch; an unchanged package keeps its number and is not published. Paths take no part
in the computation.

The change is confined to how the digit is derived. Everything else this decision records — the two
lines, selective publishing, derived floors with an upper bound, release-shaped previews, and the
absence of authored version elements — is unaffected, and the reasons for them are untouched.

*Amended 2026-09-24, and on 2026-09-25.* The last-published record is kept in its own committed file,
not inside the dependency map, and on a dedicated `publish-state` branch rather than on `main`. The map
is generated from the tree and changes through pull requests; holding both in one file would give it
two writers, so every publish write-back would contend with pull requests that regenerate the map, and
the map would stop being a function of the tree alone. Keeping the file off `main` follows from the
same separation: writing to `main` would need an identity able to bypass `main`'s required checks, and
GitHub cannot limit such a bypass to one file, so the record's own branch lets the publishing workflow
write it with its own token while `main`'s protection stays absolute. It is written only by a publish,
or by its audited repair workflow. The record is keyed by package id and joined to the map's nodes when
the patch is computed. No record is ever removed, so a package id that returns after being deleted or
renamed continues from its last published version.

**Publishing is selective.** Only packages whose own files changed are published. Unchanged packages
keep their last published version, so dependency floors are never restamped for a change the package
did not take part in. This is what keeps derived floors honest without stitching ranges at pack time.

**Previews are shaped like releases.** No run-number suffix on `main`; branch builds carry a branch
label; release promotes the artifact already built and tested rather than rebuilding from a tag.
While the 4.0 line is unreleased, packages carry a plain `-preview` label with no counter so nothing
on the feed reads as generally available.


*Amended 2026-12-08 (owner decision, [#2085](https://github.com/elsa-workflows/elsa-foundation/issues/2085)).*
**The product release and its packages have separate identities.** Elsa's first GA product release is
`4.0.0`; the packages that constitute it retain the computed versions of their respective lines.
There is no uniform package reset and no same-numeric-patch suffix-stripping exception. Removing
`ElsaPrereleaseLabel` changes package-affecting inputs; normal patch advancement applies (for
example, `4.0.31-preview` becomes `4.0.32`, subject to the final computation). Line A remains
coordinated and Line B independent. Existing last-published records are never lowered or removed.
An unrecorded package starts at patch zero under the ordinary rule.

ADR 0080 D4 suspends Line A until GA and plans to retire its machinery ([#2576](https://github.com/elsa-workflows/elsa-foundation/issues/2576),
open). That retirement has not landed. As of 2026-12-11, `VersionLines.props` still lists the ten
members above in `ElsaVersionLineAMembers`; `Directory.Build.props` still derives each project's
`ElsaVersionLine` from that list; `PackageVersioning.props` and `PackageRanges.targets` still apply the
two lines; and the calculator in `tools/versioning` still moves Line A as one. The current
implementation therefore preserves today's production behavior, and the list is still what it enforces.
The constitution (`.specify/memory/constitution.md` §E5, v6.5.1) already states one version line until
GA, with post-GA versioning revisited once #2576 retires Line A. This amendment changes none of that and
does not end the pre-GA suspension early.

Before the final candidate is produced, close the gap between the two explicitly:

- Review the actual contract membership and its dependency closure against the rule above, and record the
  result as the explicit GA package inventory in the candidate plan under #6732, then in the release
  manifest (spec 150 GA-001, GA-004). Do not assume the historical ten-member list is the current approved
  closure.
- Record the host pin closure with the candidate's qualification evidence (spec 150 GA-002).
- Restore the applicable §E5 gate through the constitution's normal ratification path, recorded on
  [#2085](https://github.com/elsa-workflows/elsa-foundation/issues/2085), the GA acceptance index.
- Verify that the coordinated Line A version is above every member's previous record.

If the implementation or the constitution still differs after that, resolve it before producing the
final candidate.

**Build with final identities, qualify, and promote.** A GA candidate is a lifecycle state, not a
prerelease suffix. Produce the final stable package identities and corresponding images and Studio
distributions in a non-publishing mode, pinned to an exact main revision, dependency map, approved
package inventory and publish-state revision. Qualify the actual immutable artifacts before public
promotion. An existing preview package cannot be renamed or repacked as stable without changing
the qualified artifact; the new build happens before qualification, never at release publication.
The release tag and GitHub Release identify the approved manifest, not a rebuild trigger. Container
tags may refer to already qualified digests. Distribution-service signing transformations must be
verified against the original producer identity.

The approved stable inventory is a dependency-closed subset of the current package graph, not
the historical record. Retired and deferred packages keep their history and are not implicitly
made stable. Stable packages must have stable first-party dependencies; external prerelease
dependencies require explicit review. Verify actual dependency floors, host-provided versions and
deployment locks as part of candidate qualification.

A generated, immutable manifest maps the product release to exact package versions and their
original producer revisions and runs, artifact digests, image indexes and platform digests,
Studio distributions, signed inventory/SBOM/provenance, profile locks and qualification and approval
receipts. Reused unchanged packages retain their original producer identity. The manifest is the
source of the qualified composition and reproducible installation defaults.

Before any stable-label change can enable ordinary publication, implement explicit candidate and
promotion gates across all producer workflows. Candidate production writes neither public feeds nor
publish-state. The guards that exist today and must keep holding are: the `Packages` workflow refuses every
GitHub Release except the metadata-only contributor checkpoint; `docker.yml` admits only successful
`Packages` runs from `push` or `workflow_dispatch`; and `studio-docker.yml` has its own admission, which
for package-backed images requires a `Studio Packages` run whose publish target is `feedz-preview` or
`public-release` with the repository publishing gate enabled. Two further paths need explicit change
first: `Studio Packages` has a manual `public-release` target that takes a stable `v4.x.y` tag, derives
the version from it and rebuilds before publishing when `ELSA_STUDIO_CONSOLIDATED_PUBLISHING` is enabled,
so it must refuse until promotion replaces it; and candidate results of every producer must be ineligible
for the `Docker` and `Studio Docker` admissions until artifact promotion is separately authorized. Prevent concurrent allocations from invalidating the frozen plan. Promotion requires
separate release authorization and validates the manifest, artifact identity, expected state and
destination versions; partial writes resume from the same approved artifacts with durable
per-destination outcomes. A matching input fingerprint alone is not sufficient evidence of exact
artifact identity. Never replace a conflicting published artifact or advertise an incomplete release.
Resume normal stable selective publishing only after reconciliation. Establish the initial released
API baseline at GA and apply the API magnitude gate to subsequent releases. The migration baseline is
the one-time squash to a single initial migration per context and provider at the announced release
candidate freeze ([#2580](https://github.com/elsa-workflows/elsa-foundation/issues/2580), ADR 0080 D4);
[#1976](https://github.com/elsa-workflows/elsa-foundation/issues/1976) is closed as a duplicate of it
and remains the decision lineage. The exact final candidate needs #2580's freeze and provider evidence.

This amendment is approved by Sipke Schoorstra in chat on 2026-12-08; the documentation PR is subject
to the normal independent review and CI gates. Implementation: #6732, #6733, #6734, #6735 under
#2085. Approval of the architecture is not approval to publish or dispatch hosted qualification.

**Dependency ranges carry an upper bound**, `[x.y.z, next-major)`, so the SemVer band is expressed
rather than assumed.

**An assembly version carries only its line's major.** *Amended 2026-09-29.* Every Elsa assembly's
`AssemblyVersion` is `<line major>.0.0.0`, today `4.0.0.0` on both lines, in a source build and a build
with computed versions alike. `FileVersion` and `InformationalVersion` keep the full version, so a file
still says which build it came from, and every version derived from the informational version is
unchanged. One reads the assembly version instead: the `ActivitySource` version that
`ActivitySourceWorkflowEngineTracer` reports now reads `4.0.0.0` in a source build, where it read `1.0.0.0`
(a computed build read `4.0.N.0`), so a trace consumer that keys on that version sees the line major. A host shares an assembly with the packages it loads through a Nuplane
`Loading:SharedAssemblies` entry, and Nuplane's matcher takes an entry only when its `MajorVersion`
equals the referenced assembly version's major. While assembly versions followed the package version,
`1.0.0.0` from source and `4.0.N.0` when computed, and every Elsa entry declared `0`, no Elsa entry
could match. Pinned to the major, a reference compiled against any build of a line names the version
every host on that line carries, and the major its entries declare. Nuplane honours such an entry since
`0.0.11-preview.94` ([valence-works/nuplane#101](https://github.com/valence-works/nuplane/pull/101)); before
it, an entry whose `PublicKeyToken` was `null` was dropped while binding, `""` was refused, and a
host-integrated package graph loaded its own copy of a shared assembly regardless, so no entry took effect
whatever its major. Now a package that carries its own copy of a shared assembly binds the host's, and one
whose host has no copy at the entry's major is refused when it loads. A package that needs a newer copy
than the host's is still refused at reconciliation, by its dependency range and the host-provided
declaration, not at binding. `PackageVersioning.props` sets the version and fails a build that overrides it;
`SharedAssemblyMajorVersionGuardTests` binds each host's entries with Nuplane's own code and holds them,
under Nuplane's own matcher, to the reference a source build and a computed build give a package; and
`FoundationHostBootTests` boots `Elsa.Foundation.Host` over a package that carries its own copies of two
shared assemblies, with the entries as shipped and with one at another major. Decided by Sipke Schoorstra on
[#2092](https://github.com/elsa-workflows/elsa-foundation/issues/2092) (2026-09-29), delivered by
[#2150](https://github.com/elsa-workflows/elsa-foundation/issues/2150).

**Version magnitude is enforced, not asserted.** `Microsoft.CodeAnalysis.PublicApiAnalyzers` makes an
unacknowledged public addition a build error, and `Microsoft.DotNet.ApiCompat.Tool` detects removals
and signature changes against the last released package. A gate compares the resulting delta class
against the bump and fails when the bump is smaller than the delta requires. The gate runs against
the release baseline, not per pull request.

**A compatible dependency update does not oblige dependents to republish.** Only a major change
propagates through the reverse closure.

**Line A stabilizes by policy after 4.0**, with breaking contract changes batched into planned majors.

## Considered options

- **Line A chosen on cross-domain reach and low churn**, this decision's original selection rule, was
  replaced on 2026-09-24 because it is a heuristic: it left six packages undecided and gives no answer for
  the next one. It also missed that `Elsa.Pipelines.Core` was already required by two members.
- **Line A as whatever hosts share today** was rejected: `Elsa.Workbench` shares domain `.Core` packages,
  including `Elsa.Workflows.Runtime.Core`, the most-changed project in the repository, so Line A would move
  on almost every commit.
- **Whole-version lockstep across the repository**, the current behaviour, was rejected because
  derived floors inflate and runtime feature installation stops being independent of the host. It is
  sanctioned by framework §2.13, so this is a release-engineering choice rather than a compliance
  correction.
- **Per-package versions everywhere**, as originally proposed in FR-1, was rejected as more
  granularity than the evidence supports once the contract line is separated. Its cost was
  concentrated in the reverse-closure bump obligation, which this decision removes.
- **A shared patch digit per domain subset** was rejected on measurement: 59% of (commit, domain)
  pairs touch exactly one package in that domain, rising to 72% for `Elsa.Persistence`. Banding would
  restamp unchanged siblings in the majority of cases, and in domains containing mutually exclusive
  provider leaves it would tell a consumer their provider changed when it did not. Sets that genuinely
  co-change already receive matching numbers from the computed patch, derived rather than declared.
- **A contracts meta-package** aggregating the contract surface was deferred. Third-party domains ship
  their own contract packages that cannot live inside a package published here, so such a package
  would describe the first-party subset of an open surface. Its membership is also a judgment call
  that a published identity would freeze, and the host whose pin list would define it does not exist
  yet. Elsa §E already holds back `Elsa.Foundation.Core` on the same reasoning.
- **Git-height versioning tooling** such as Nerdbank.GitVersioning was declined in FR-1 on
  directory-scoping and tool-dependency grounds. The commit-height patch this decision originally
  adopted used `git rev-list` with ownership resolved through the dependency map, which answered both
  objections without adding a tool to the publishing pipeline.
- **Commit height over a package's own files**, this decision's original mechanism, was replaced on
  2026-09-22 because **`git rev-list` does not follow renames**. Ownership resolution through the
  dependency map addressed directory *nesting*, which is what the original wording anticipated; it
  does not address a directory *moving*. Measured on this repository against the Elsa 3 move: a
  baseline at the move's parent commit gives an identical count (8 against a true 8), a baseline 25
  commits earlier gives 8 against a true 11, and at 80 commits the digit runs **backwards** — computed
  8 where 9 was already published. A published version that decreases is not recoverable by the
  monotonicity gate alone, because the gate can only reject the build, not supply the right number.
  Renames are not a tail risk here: `git log --follow` shows `Elsa.Agent.Core` has already moved
  through `src/Elsa/Foundation/Agent/Abstractions`, `src/Elsa/Agent/Abstractions`,
  `src/Elsa/Agent/Core` and `extensions/Agent/src/Core`.
- **Declared lineage**, keeping commit height but having each packable project record its prior
  directories so the count spans them, was considered and held in reserve. It preserves the property
  that a version is a pure function of (commit, package) with no external state, at the cost of a
  declaration on every move and a guard to enforce it. It remains the fallback if the dependency map's
  role in publishing is later judged too load-bearing.
- **`git log --follow` auto-discovery** of a package's historical directories was rejected. It works,
  but it is similarity-heuristic — its output for `Elsa.Agent.Core` includes an almost certainly
  spurious `src/Elsa/Foundation/Identity/Abstractions` — git's documentation cautions against it for
  complex histories, and a shipped version number must not depend on a heuristic that can vary between
  git versions.

## Consequences

- A feature can be installed into a host pinned at an older contract version whenever its declared
  floor allows, which is the behaviour FR-2's resolution-time gate depends on.
- Version numbers are never hand-maintained, so version lines cannot conflict between concurrent pull
  requests and a changed package cannot be published at a stale version.
- FR-2's publish-time gate no longer needs to stitch nuspec ranges from the dependency map. Ranges
  derive from project versions, and unchanged packages keep theirs.
- The dependency map becomes load-bearing for publishing, not only documentation: it resolves file
  ownership for the patch computation and generates the `SharedAssemblies` list and the host
  compatibility manifest.
- A revert increments the patch rather than decrementing it, which is correct because the content
  changed again.
- The patch is **monotonic by construction**: it is always one past the last published value, rather
  than a count that happens to increase. Change detection is a boolean, so a rename marks a package
  changed and bumps it — eager, never wrong — where a count would have silently undercounted.
- Version numbers remain stable only against a stable history. Rewriting `main` renumbers, because the
  last-published record and the change detection both read history. No scheme considered here survives
  a rewrite.
- Publishing now depends on the dependency map and the last-published record being **correct**, not
  merely present: a stale or wrong record yields a wrong version. For the map this deepens an existing
  dependency rather than adding one, since the map already resolves floors and change detection and
  already carries a freshness gate. The record is not derived from the tree, so no freshness gate can
  check it; it is protected instead by living on a branch of its own that only publishing and its
  audited repair workflow write to.
- Consumers hold a release number rather than a package version. A generated release manifest records
  which package versions constitute a given release.
- Line A membership follows from the rule rather than from judgment, and a new package is placed the
  same way. The closure property is mechanically checkable — a Line A package referencing a Line B package
  is a defect — and should be enforced by an architecture test once the dependency map records each
  project's version line.
- Every host must share all of Line A. Both hosts now do: `Elsa.Workbench` has since
  [#2130](https://github.com/elsa-workflows/elsa-foundation/issues/2130) and `Elsa.Foundation.Host`
  since [#2126](https://github.com/elsa-workflows/elsa-foundation/issues/2126). Which assemblies each
  host shares is the clean host specification's concern (#1145), which now has a rule to derive them
  from.

  *Amended 2026-09-28:* This decision originally said neither host shared all of Line A: `Elsa.Workbench`
  shared seven of the ten, omitting `Elsa.Events.Core`, `Elsa.Attention.Core` and `Elsa.Pipelines.Core`,
  and `Elsa.Foundation.Host` shared no Elsa assembly at all. Both hosts now share all ten. `Elsa.Workbench`'s
  `ComputedVersions/appsettings.Production.json` declares all ten as of
  [#2130](https://github.com/elsa-workflows/elsa-foundation/issues/2130). `Elsa.Foundation.Host` references
  the ten Line A contract projects listed in `VersionLines.props`, shares them with the Nuplane packages it
  loads, and a computed-version build records them in its `deps.json` and `appsettings.Production.json` at
  the version the feed carries, per [#2126](https://github.com/elsa-workflows/elsa-foundation/issues/2126).

  *Amended 2026-09-29:* Both hosts also share the two host-composed contracts, `Elsa.Cluster.Core` and
  `Elsa.Persistence.Schema` (Decision, "Host-composed shares"; [#2143](https://github.com/elsa-workflows/elsa-foundation/issues/2143)).
- An assembly-qualified name that carries a version reads `Version=4.0.0.0` in every build of the 4.x
  line, where it read `1.0.0.0` from source and `4.0.N.0` when computed. The runtime binds a name to an
  equal or higher version, so one written by a source build still resolves and one written by a computed
  build above `4.0.0.0` does not. Elsa persists no such name: types travel by alias, and a single-node
  task's lock name, the one runtime use, lives only while the lock is held; across the upgrade to this
  change, as across every computed patch before it, nodes of the two builds take different lock names.
  *Amended 2026-10-01:* a single-node task's lock name no longer carries an assembly-qualified name: it is the
  shell's name and the task type's full name. From this change on, two releases share one lock; the first upgrade
  across this change still uses different lock names, because the older release takes the assembly-qualified one
  ([#2192](https://github.com/elsa-workflows/elsa-foundation/issues/2192)). A
  matching major is what a shared-assembly entry needs from the version, not all it needs: the entry must
  also bind, name the assembly's public key token, none for an Elsa assembly, and be honoured by every way
  Nuplane loads a package, which Nuplane does since `0.0.11-preview.94` (Decision, "An assembly version
  carries only its line's major"; [#2150](https://github.com/elsa-workflows/elsa-foundation/issues/2150)).
- A share now refuses as well as shares. A package that carries its own copy of an assembly an entry leaves
  to the host fails to load when the host has no copy at the entry's major, naming the package, the
  assembly and the entry, and `Reconciliation:StartupFailurePolicy` decides what that does to startup; by
  default the host does not start. An entry for an assembly a host does not carry is therefore not
  harmless: it refuses every package graph that holds that assembly.
- Nuplane must promote a domain's `.Core` to a shared assembly within that domain's subtree, for
  first-party and third-party domains alike; otherwise two features in one domain load separate copies
  and their types do not match. That work belongs to the clean host effort.
- Contract tests at each seam are required for an independently versioned package to be trustworthy
  on its own, since a green build of the whole tree only proves the combination that was built.

## Linked decisions

- [Elsa packaging snapshot](../../.specify/memory/constitution.md): §E5, which this decision amends
- [Framework §2.13 packaging and versioning, §4.1 per-package versioning, §4.2 SemVer for `.Core`](../../.specify/memory/constitution-framework.md)
- FR-1 discussion: https://github.com/elsa-workflows/elsa-foundation/issues/1144
