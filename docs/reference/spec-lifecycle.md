# Spec Lifecycle

This page defines how specs under `specs/` are numbered, how their status moves, and when they are deleted.

See also: [Spec status map](https://github.com/elsa-workflows/elsa-foundation/blob/generated-maps/docs/maps/spec-status-map.md) (generated, published on the `generated-maps` branch; see the [maps index](../maps/README.md)).

## Numbering

**One lane, monotonically increasing.** The next spec takes the highest number ever used plus one,
not per topic or per program-goal bucket. That means the highest across the `specs/` tree, deleted specs in git history (`git log --name-only -- specs/`) and open pull requests that add a `specs/` folder.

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

**A spec reaches its end in the same unit of work that finishes it.** The PR that merges the implementation deletes the
folder. A spec that is replaced or dropped is deleted by the PR that lands the replacement or records the decision.

This is the whole policy. Everything else here is vocabulary in service of it.

Where a spec's outcome was a decision not to build — a refuted hypothesis, a kill verdict — use
`Abandoned` and record the verdict; that is a real and valuable result, not a failure state.

## Deleting specs

A spec is a working document. It stays while its issue is open, and **the PR that finishes it deletes its folder**.
Before deleting it, move what stays true (contracts, behaviour, operating instructions) into the documentation of the
module that owns it. Git history keeps the rest.

Keep a folder while a test, script or living document still reads or links a file in it, and move that file first.

## Discoverability

- [`specs/README.md`](../../specs/README.md) is the hand-maintained entry point: what the tree is,
  how to read a spec, and where the generated index lives.
- [`docs/maps/spec-status-map.md`](https://github.com/elsa-workflows/elsa-foundation/blob/generated-maps/docs/maps/spec-status-map.md) is the generated index, published on the
  `generated-maps` branch or generated locally with `-- all`. It reads the
  `**Status**:` line.

