# Specs

Feature and work-unit specifications have one directory per unit. Follow the
[contributor guide](../CONTRIBUTING.md#plan-feature-work) when planning new work.
If an older plan calls for a retired generator, record the same tasks and evidence on the
linked issue. Its design decisions, review prerequisites and acceptance criteria still apply.

A spec is a working document for work that is still open. It is not the architecture: enforceable rules live in the
constitutions under `.specify/memory/` and meanings live in [`docs/glossary/`](../docs/glossary/). The PR that finishes
the work deletes the spec. See [AGENTS.md](../AGENTS.md) for the full source-of-truth table.

## Finding a spec

- **[Spec status map](https://github.com/elsa-workflows/elsa-foundation/blob/generated-maps/docs/maps/spec-status-map.md)** — generated index of every spec with its
  status and task counts, published on the `generated-maps` branch after every merge (or generate it locally; see the [maps index](../docs/maps/README.md)). Start here.
- Directory names are `NNN-kebab-case-title`. The number is allocation order, not priority.

## Reading a spec

Typical contents, though not every unit produces all of them:

| File | What it holds |
|---|---|
| `spec.md` | The specification: user scenarios, requirements, acceptance criteria. Carries the `**Status**:` line. |
| `plan.md` | Implementation plan and technical context. |
| `tasks.md` | Dependency-ordered task list with checkboxes. |
| `research.md` | Investigation results, measurements, refuted hypotheses. |
| `data-model.md`, `contracts/` | Data shapes and contract definitions. |
| `quickstart.md` | Verification walkthrough — how to prove the unit works. |
| `checklists/` | Per-unit review checklists. |

## Lifecycle

Numbering, the status vocabulary, and when a spec is deleted are defined in
**[docs/reference/spec-lifecycle.md](../docs/reference/spec-lifecycle.md)**.
