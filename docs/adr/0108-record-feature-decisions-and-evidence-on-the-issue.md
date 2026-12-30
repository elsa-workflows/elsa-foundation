---
status: accepted
date: 2026-12-30
amends: Framework governance, Elsa governance and Studio delivery and governance
---

# Record feature decisions and evidence on the issue

## Ratification

Sipke Schoorstra ratified this decision on 30 December 2026 on his authority alone, open to dissent from Joey Barten and Frans van Ek.

## Context

Foundation and Studio have two ways to start a feature. Contributors agree on scope in a
GitHub issue, while the repository also supplies a generator, templates, agent commands
and a checkout-local selection of the active feature. An issue can already link the design,
approvals and evidence for the work.

## Decision

Retire the repository-managed Spec Kit workflow and tooling. For substantial work, agree
on the user scenarios and acceptance criteria in the issue. Record the design decisions,
approvals, testable work and verification plan there or in documents it links. Track actual
results, failures and unrun checks on the issue or linked pull request. A contributor can
write a separate specification when it helps. Existing specification lifecycle rules and
initiative proposal, numbering and approval rules continue to apply.

Amend the [framework](../../.specify/memory/constitution-framework.md) and
[Elsa](../../.specify/memory/constitution.md) governance sections together. Apply both gate
indexes and the [review checklist](../contributing/review-checklist.md) before research and
again after design, including when the plan lives in the issue. Propagate amendments to
affected contributor guidance and checks in the same change. The architects retain their
current authority over amendments.

In the separate [Studio](../../studio/.specify/memory/constitution.md) change, require the same
planning evidence for substantial UI work. Keep the module contract, user stories, stakeholder
notes, design and migration decisions, testing strategy, visual verification and explicit
justification for temporary exceptions. [Studio UX acceptance](../contributing/studio-ux-acceptance.md)
still requires inspection of the composed experience.

## Alternatives considered

Keeping the templates as optional starting points would give contributors a familiar outline.
It would also require maintaining a second copy of the planning and review rules in each tree,
so a template could omit a new gate or keep asking for a retired one.

## Consequences

The repository retains its constitutions, ADRs, existing specifications, supporting evidence
and Elsa skills. Keep the wrapper inventory and its hash and catalog checks under
`tools/skills/`. CI checks the maintained feature guide for test guidance and treats only the
governance directories under `.specify/` as documentation. Existing review, merge, release
and schema rules remain in force. No replacement generator or change to user-installed tools
is required.
