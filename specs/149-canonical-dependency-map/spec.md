# Feature Specification: Canonical Dependency Map

**Feature Branch**: `149-canonical-dependency-map`
**Created**: 2026-08-07
**Status**: Draft
**Input**: Make one generated machine-readable dataset the source of truth for the repository's project graph, with the existing markdown maps becoming projections of it, so that publishing can resolve which project owns a file without depending on a documentation tool.

Superseded in part by [spec 259](https://github.com/elsa-workflows/elsa-foundation/blob/0ca147264ba72bca1bfa7b8a6e8aae30e52f418d/specs/259-derived-dependency-map/spec.md): the dataset is no longer committed; the versioning calculator derives it per commit with the shared scanner, so SC-005 now holds as "the calculator never runs the generator", not "never scans a project file".

Decision of record: [ADR 0067](../../docs/adr/0067-package-versioning-uses-two-lines-with-computed-patch.md), which records that the dependency map "resolves file ownership for the patch computation and generates the `SharedAssemblies` list and the host compatibility manifest". Its Decision keeps each package's last published version in its own committed file, which only publishing writes, and not in this dataset; spec 150 specifies that record and consumes this dataset.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Resolve which project owns a changed file (Priority: P1)

The publishing pipeline needs to know, for any repository-relative path in a commit, which project
owns it, so spec 150 can decide whether a package changed since it was last published, by comparing
ownership at two commits. Project directories nest, so `src/Elsa/Workflows/Runtime/Core/Foo.cs`
belongs to `Elsa.Workflows.Runtime.Core` and not to `Elsa.Workflows.Runtime`.

**Why this priority**: This is the capability that unblocks spec 150. Without it, either the
publishing pipeline takes a dependency on the documentation generator, or the ownership rule is
implemented twice and the two can disagree about the same file.

**Independent Test**: Given the dataset alone, with no repository scan, resolve the owning project of
a set of paths including nested-project cases, and compare against the project each file actually
compiles into.

**Acceptance Scenarios**:

1. **Given** the dataset, **When** a consumer resolves `src/Elsa/Workflows/Runtime/Core/Foo.cs`,
   **Then** the owning project is `Elsa.Workflows.Runtime.Core`, the longest matching project path.
2. **Given** the dataset, **When** a consumer resolves a path under `src/` that no project directory
   contains, **Then** the result is "no owner" rather than a nearest-ancestor guess.
3. **Given** the dataset, **When** a consumer resolves a path under `tests/`, **Then** the owning
   test project is returned, because impact analysis needs test nodes.
4. **Given** the dataset, **When** ownership is resolved, **Then** no filesystem access beyond the
   dataset itself is required.

---

### User Story 2 - Read a map that cannot drift from the tree (Priority: P1)

A maintainer opens `docs/maps/project-reference-map.md` and trusts it, because it is generated from
the same dataset as every other map rather than from its own independent scan. The dataset holds no
publish state, which is what keeps it a function of the tree and of the dependencies the exact
package versions it pins declare, which no feed lets a published version change (FR-012).

**Why this priority**: The maps are already the repository's shared mental model, and today each is
produced by its own generator pass. One dataset with projections removes the class of bug where two
maps disagree.

**Independent Test**: Regenerate, confirm every markdown map is reproducible from the dataset alone,
and confirm no generator reads `.csproj` files a second time to build a projection.

**Acceptance Scenarios**:

1. **Given** the dataset, **When** the markdown projections are generated, **Then** every fact in
   them is present in the dataset.
2. **Given** an unchanged tree, **When** generation runs twice, **Then** the dataset and every
   projection are byte-identical, with no embedded timestamp or run identifier that churns.
3. **Given** a project added, removed or renamed, **When** generation runs, **Then** the dataset and
   all projections reflect it in one pass.

---

### User Story 3 - Fail the build when the map no longer describes the tree (Priority: P2)

CI rejects a change whose committed dataset no longer matches the repository, the same way it already
guards the markdown maps.

**Why this priority**: The dataset becomes an input to publishing, so a stale dataset would mean
wrong versions rather than only stale documentation. The existing freshness mechanism extends to
cover it.

**Independent Test**: Modify a project reference without regenerating, and confirm the freshness
check fails naming the dataset.

**Acceptance Scenarios**:

1. **Given** a committed dataset matching the tree, **When** the freshness check runs, **Then** it
   passes.
2. **Given** a project reference added without regeneration, **When** the check runs, **Then** it
   fails and names the dataset.
3. **Given** a documentation-only edit that touches no project input, **When** the check runs,
   **Then** it passes.

---

### Edge Cases

- A project whose directory contains another project's directory: the deeper project owns its own
  subtree, and the outer project owns everything else beneath it.
- A file outside any project directory, such as a repository-root configuration file: no owner. Such
  paths are the caller's problem, not the dataset's.
- Two projects that share a name in different directories: nodes are keyed by path, not by name.
- Projects excluded from packing: recorded with their packable state rather than omitted, because
  impact analysis still needs them.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: A single scan of the repository MUST produce one machine-readable dataset at
  `docs/maps/dependency-map.json`.
- **FR-002**: Every markdown map that today derives from the project graph MUST be generated as a
  projection of that dataset, and MUST NOT independently scan `.csproj` files.
- **FR-003**: Each node MUST record the project name, repository-relative project path, kind
  (source or test), packable state, domain and sub-domain, and role. Each packable node MUST
  additionally record its package id, the key spec 150 joins its last-published record on.
- **FR-004**: Each node MUST record which version line it belongs to, per ADR 0067. Line A membership
  is the set of packages named there (ADR 0067, Decision); every other packable project is Line B.
- **FR-005**: Each edge MUST be typed `internal`, `external` or `pinned-transitive`, and MUST record
  the target package identity. Internal edges MUST record the target project path; external edges
  MUST record the declared version; pinned-transitive edges MUST record the pinned version (FR-012).
- **FR-006**: Ownership of a repository-relative path MUST be resolvable from the dataset alone, by
  longest matching project path, with no filesystem access.
- **FR-007**: Generation MUST be deterministic: the same tree MUST produce a byte-identical dataset,
  with stable ordering and no timestamps or run identifiers.
- **FR-008**: The existing maps freshness check MUST cover the dataset and fail when it no longer
  describes the tree.
- **FR-009**: The dataset MUST NOT enumerate individual source files. Ownership is derived from
  project paths, so that the dataset changes only when the project graph changes.
- **FR-010**: `feature-dependency-map.md` MUST remain separate, because CShells `DependsOn`
  attributes carry literal feature-id strings that no reference graph can capture.
- **FR-011**: The dataset MUST NOT carry publish state. The last-published record lives in its own
  file (spec 150); generation MUST NOT read or write that file, and the freshness check MUST NOT
  cover it.
- **FR-012**: Each packable node MUST record a `pinned-transitive` edge, with the pinned version, for
  every package it reaches only through its other dependencies, through a package or a project
  reference, whose version `Directory.Packages.props` pins: exactly the dependencies that
  `CentralPackageTransitivePinningEnabled` makes pack write into its nuspec beyond its direct ones, so
  that spec 150 advances every package whose nuspec a pin reaches. Generation MUST read them from the
  project's committed NuGet lock file, with no restore, and MUST refuse a lock file older than the
  project's pins or references rather than record it. Because pack reads another list, restore's
  `centralTransitiveDependencyGroups`, a test MUST hold the recorded edges to that list wherever a
  restore has already run.

### Key Entities

- **Project node**: one per project in `src/` and `tests/`; identity is its repository-relative path.
  A packable node also records its package id.
- **Dependency edge**: a directed relation from a node to a package identity, typed by whether the
  target resolves inside this repository and, for a package, whether the node references it or has
  it pinned transitively (FR-012).
- **Dataset**: the set of nodes and edges, versioned by a schema version so consumers can detect an
  incompatible shape. It carries no freshness fingerprint (see Decisions).

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Ownership resolves correctly for every tracked file under `src/` and `tests/`,
  verified against the project each file compiles into, including all nested-project cases.
- **SC-002**: Regenerating twice on an unchanged tree produces byte-identical output.
- **SC-003**: Every markdown map currently generated from the project graph is reproducible from the
  dataset, with no content lost relative to today's output.
- **SC-004**: The freshness check fails on a project-graph change made without regeneration, and
  passes on a documentation-only change.
- **SC-005**: No consumer of the dataset needs to reference or execute the documentation generator.
- **SC-006**: Changing the record file changes no byte of the dataset or of any projection.

## Assumptions

- `ProjectFacts` already models most node data (name, path, kind, domain, sub-domain, role,
  references), so this is largely a refactor of existing logic plus a new emission.
- `ProjectGraph.OwningProject` already implements longest-prefix resolution and is the behaviour
  FR-006 codifies.
- External package versions are available from `Directory.Packages.props` through central package
  management.
- Each project's NuGet lock file is committed beside it, and CI restores in locked mode, so a lock
  file describes the tree it is committed in (FR-012, #2122). Neither generation nor the freshness
  check restores.

## Out of Scope

- Version computation and selective publishing. That is spec 150, which consumes this dataset.
- Generating the `SharedAssemblies` list and the host compatibility manifest. Both are named in
  ADR 0067 as future consumers and neither is built here.
- Deciding Line A membership. ADR 0067's Decision names the members; this spec only records the line
  each project is on. Which assemblies each host shares is the clean host specification's concern
  (#1145).
- Merging `feature-dependency-map.md` into the dataset, per FR-010.
- The last-published record: its file, what writes it, and its pull-request guard are spec 150.

## Decisions

Recorded when #2075 implemented this spec. The first two answer the open questions it was drafted with.

- **The dataset carries external package versions.** FR-005 already requires the declared version on
  every external edge, so `package-map.md` is a projection like the other maps, and the dataset is the
  single answer to "what do we depend on". The cost is a dataset change whenever a third-party version
  moves, and that change is real: a moved version changes what its dependents ship, which is what
  spec 150's FR-003 acts on.
- **Enforcing the schema version is each consumer's concern, at read time.** The dataset carries
  `schema_version`. A consumer checks it when it reads the file, starting with spec 150's calculator.
  Generation and the freshness check do not gate on it: they compare bytes, and a version check there
  would add nothing.
- **No freshness fingerprint.** The Key Entities once named one. Freshness is the maps check's byte
  comparison, and #1278 removed input fingerprints from the maps manifest because they changed on
  every commit without describing the tree.
- **`project-reference-map.md`'s Packable column now shows the effective value (true/false), not the
  raw project-file declaration or "default".** This is a deliberate exception to SC-003's "no content
  lost": "default" hid that 73 test projects do not pack, and the raw declaration isn't a graph fact
  the dataset should carry.

Recorded when #2117 added the pinned-transitive edges (FR-012) and `schema_version` 2, for spec 150's
FR-003 as the owner decided it on 2026-09-27 (#2092).

- **Pinned-transitive edges are read from `centralTransitiveDependencyGroups` in each packable
  project's `obj/project.assets.json`.** That is the list NuGet's pack task writes into the nuspec
  beyond the project's direct dependencies, so the edges equal the nuspec's by construction. Packing all
  129 packages on 2026-09-27 matched it exactly for 128, by id and version; the one other,
  the `dotnet-elsa` tool, declares no dependencies, because it carries its dependencies' assemblies,
  and those it carries at the pinned versions are the ones recorded. The alternatives
  were weaker: the restore-graph file restore writes beside it (`obj/<project>.nuget.dgspec.json`, as
  the restore in `tools/architecture/restore-ci-project-graph.sh` leaves it) holds restore's inputs,
  not the packages it resolved; computing the closure from package metadata
  would be a second NuGet resolver that could disagree with the first; and committed NuGet lock files,
  which would keep generation a pure scan of the tree, are a repository-wide restore change of their own.
- **Only packable nodes carry them**, since only a packable project has a nuspec.
- **Generation needs a restore, and holds the restore output to the tree before reading it.** A
  missing assets file, one restored with other pins than `Directory.Packages.props` holds, or one that
  lacks a package or project reference the project file has is refused, naming the project and the
  restore to run, rather than recorded stale. The `Maps` workflow restores before its check, so the
  committed dataset is compared with restore output as new as the commit.
- **`schema_version` is 2.** A consumer written for version 1 would read "no pinned-transitive edges" as
  "no package reaches any pin", which is exactly the silent case the edges exist to end, so spec 150's
  calculator refuses version 1.

Recorded when #2122 committed NuGet lock files and moved generation onto them, as the owner decided on
2026-09-27 (#2092). It supersedes the first and third #2117 entries above; the dataset did not change by
a byte.

- **Pinned-transitive edges are read from each packable project's `packages.lock.json`.** Generation is
  a scan of the tree again, and the `Maps` workflow no longer restores. The lock file does not hold the
  list pack reads: it types `CentralTransitive` every pinned package the project reaches and does not
  reference, including one it reaches only through a `PrivateAssets="all"` reference, which NuGet
  leaves out of `centralTransitiveDependencyGroups` and so out of the nuspec. So the edges are the
  `CentralTransitive` entries reachable, over the lock file's own dependency lists, from a direct
  reference the project file does not declare private. On 2026-09-28 every `CentralTransitive` entry
  of all 131 packable projects was reached publicly, and the dataset regenerated from the lock files
  was byte-identical to the one read from restore output.
- **The Architecture suite holds the edges to NuGet's own list.** Reading the lock file is a second
  reading of NuGet's graph, the weakness #2117 named, and a reading that drifted from NuGet's would
  regenerate the same wrong dataset the freshness check compares with, and pass. So
  `NuGetLockFileTests` compares every packable node's committed edges with its restore output after
  CI's restore, and `PinnedTransitivePackTests` packs a fixture holding both lists and the nuspec to
  each other, the private case included. A direct reference the project file does not declare, such as
  the analyzer `Directory.Build.props` gives Line A, counts as public; none today reaches a pin.
- **A lock file the tree has moved past is refused**, on the rules NuGet's locked mode applies: one
  missing a package the project references, locking one at another version, pinning one at another
  version than `Directory.Packages.props` holds, leaving unpinned one that file now pins, or listing
  other projects than the project's references reach. A missing lock file is refused too.
