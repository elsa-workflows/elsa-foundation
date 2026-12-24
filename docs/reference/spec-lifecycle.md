# Spec Lifecycle

This catalog defines how specs under `specs/` are numbered, how their status moves, and when they
stop being live. It is committed reference material, not a personal preference file.

It exists because the repository had no such policy: at the time of writing, 175 spec directories
carry 175 `spec.md` files, 105 of which still say `**Status**: Draft` — including specs whose work
merged months ago — 42 carry no status line at all, and the remainder use roughly fifteen freeform
status strings. Nothing was ever wrong with any single spec; there was simply no rule saying when a
spec stops being live, so none of them ever did.

See also: [Spec status map](https://github.com/elsa-workflows/elsa-foundation/blob/generated-maps/docs/maps/spec-status-map.md) (generated, published on the `generated-maps` branch; see the [maps index](../maps/README.md)), and
[the simplification review](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/reports/simplification-review-2026-07.md) §D2 for the finding that
prompted this.

## Numbering

**One lane, monotonically increasing.** The next spec takes the highest number ever used plus one,
not per topic or per program-goal bucket. That means the highest across the `specs/` tree, any archive
that finished specs have moved to, and open pull requests that add a `specs/` folder.

The tree once held 27 duplicate numbers because a runtime lane and a groundwork lane allocated
numbers concurrently. Issue #2567 (ADR 0080 D6) gave the later folder of each collision a new number
(203 to 233; 201 and 202 are taken by open PR #2530) and repointed its path links; every spec number is now unique. Prose that cites a
renumbered spec by its old bare number (for example "spec 123") was not rewritten, so check the
folder name when such a citation looks wrong.

When two work units start at once, allocate both numbers up front rather than letting each pick.

The `initiative/*` branches count too: they hold agreed specs that are not on `main` yet. An initiative's specs take
the number its coordinator reserves on the board, counted across `main`, every
[initiative branch](../contributing/initiatives.md#the-initiative-branch) and open pull requests. A collision that
the initiative's pre-merge gate finds is renumbered before the initiative lands.

## Status vocabulary

A spec's `**Status**:` line MUST hold exactly one of these values, optionally followed by ` — ` and
free prose (a PR link, a date, a verdict summary).

| Status | Meaning | Terminal |
|---|---|---|
| `Draft` | Being written, or written and awaiting approval. | no |
| `Approved` | Approved to implement; work not finished. | no |
| `In progress` | Implementation underway. | no |
| `Implemented` | The work merged. The spec now describes shipped behaviour. | **yes** |
| `Superseded` | Replaced by another spec or ADR. MUST name the successor. | **yes** |
| `Abandoned` | Deliberately not pursued. MUST say why. | **yes** |

`Draft` is the default a new spec is born with, and it is the value that silently rots. Treat any
spec sitting in a non-terminal status after its work has merged as a bug in the record.

## Transition rule

**A spec reaches a terminal status in the same unit of work that finishes it.** Concretely: the PR
that merges the implementation is the PR that sets `**Status**: Implemented`. The PR that lands a
replacement sets the old spec to `Superseded` and names the successor.

Set the terminal status before that PR merges, in its own diff: the status becomes true the moment
the PR merges. Do not leave `In progress` until after the merge, and never open a separate PR only
to change a status line.

This is the whole policy. Everything else here is vocabulary in service of it.

Where a spec's outcome was a decision not to build — a refuted hypothesis, a kill verdict — use
`Abandoned` and record the verdict; that is a real and valuable result, not a failure state.

## Moving and deleting specs

A spec in a non-terminal status keeps its path. A spec with a terminal status (`Implemented`,
`Superseded`, `Abandoned`; a few older specs say `Complete` or `Retired`, which read as terminal too)
MAY be moved to `specs/archive/<same folder name>` by a consolidation PR that cites the git evidence
for the status and repoints every inbound link. Never move a spec whose files are read by tests or
linked from a project file: find those with `grep -rn "specs/" tests/ tools/ --include=*.cs` and
`grep -rn "specs/" --include=*.csproj .`. The current exceptions are `220-domain-owned-apis`,
`094-harden-groundwork-stores`, `139-groundwork-diagnostics-persistence`, and `141-runtime-alterations`.

Once a spec reaches a terminal status its `checklists/` folder and `requirements.md` are process
residue and are not kept; `spec.md`, `plan.md`, `tasks.md`, `research.md`, `data-model.md`,
`quickstart.md`, `contracts/`, `evidence/`, ledgers and `versions/` stay.

## Discoverability

- [`specs/README.md`](../../specs/README.md) is the hand-maintained entry point: what the tree is,
  how to read a spec, and where the generated index lives.
- [`docs/maps/spec-status-map.md`](https://github.com/elsa-workflows/elsa-foundation/blob/generated-maps/docs/maps/spec-status-map.md) is the generated index, published on the
  `generated-maps` branch or generated locally with `-- all`. It reads the
  `**Status**:` line, so the vocabulary above is what makes it useful — a map over 105 identical
  `Draft` values cannot tell anyone anything.

## Applying this to the existing tree

Bulk restatus IS allowed when each change cites a merged PR or commit, which satisfies the
evidence requirement of constitution §2.25.3; a restatus without such a citation is guesswork and
is not. Outside a consolidation pass, a spec's status is corrected when someone has real knowledge
of its outcome — while working in that area, or while reconciling a program-goal bucket.

The 42 specs with no status line at all should gain one when next touched.
