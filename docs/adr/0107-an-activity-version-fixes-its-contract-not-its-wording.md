---
status: accepted
date: 2026-12-30
amends: Elsa constitution §E2.8, ADR 0101 section 1, ADR 0104
---

# An activity version fixes its contract, not its wording

## Context

When a host starts, it compares its activities with the stored activity catalog. An activity version that is stored with
other content is refused: the host never becomes ready. This protects workflows, which refer to an activity version, from
an activity that changed without a new version number.

ADR 0104 lets a corrected label pass, but it never worked for activities in C#. Their whole description is stored as one
document and hashed, with every label, editor, option and even the commit of a local build. So a new help text stopped a
host from starting after an upgrade, in two cases that happen with published packages:

- An activity with its own `[Version]`, such as Write HTTP Response, got another label or option.
- Elsa.Activities.Core, which reads the activity classes, described them differently. The packages of those activities did
  not change, and therefore kept their version.

## Decision

An activity version consists of a contract and a presentation.

- **The contract** is what a workflow depends on: the keys, types and defaults of inputs and outputs, whether they are
  required or secret, outcomes, child slots, side effects and how it runs. The hash of a version covers the contract only.
  Another contract under a stored version number is refused, as before.
- **The presentation** is what Studio shows: labels, help texts, categories, order, tier, editor, options, icon and palette
  hints. When it differs, the host stores its own in place and starts, also in the published copy that Studio's version
  pages read.

A reusable activity from a file names the versions of the activities it uses. Another version there is the same contract when
the host moves both to the same installed version (ADR 0101 section 1) and the stored one is not older than the file asks.

The names that a map input refuses as credentials when a workflow is saved or published, such as `Authorization`, are kept
with the presentation. No run depends on them, and a name can be added without a new version number. A workflow that uses an
older version of the activity keeps the names of that version.

An editor hint of `password` also makes the value of an input a secret. That fact is part of the contract.

### Hosts of two builds on one database

The newest build wins. The catalog records which builds a presentation comes from: the version of the package with the
activity, then those of Elsa.Activities.Core and Elsa.Activities.Design.Reconciliation.Clr, which read it. A host stores
its presentation unless the stored one comes from a newer build.

- **While hosts are upgraded one by one,** an old host that restarts leaves the new wording alone.
- **When two hosts add the same C# activity at the same moment,** one of them stores it. The other then compares its own
  version with the stored one, like any host that starts later.
- **After going back to an older build,** Studio keeps the newer wording. The contract is the same, so everything the older
  host shows still works. Studio falls back to the editor for the type of the input when it doesn't know an editor hint, and
  an option that the older class doesn't know is refused when the workflow is published or run.
- **Two builds with the same version,** such as local builds, have no order: the host that started last wins. The same goes
  for sources that record no build, such as JSON files.

### A new contract needs a new version number

`tools/ci/stored_data.py` fails a pull request that changes the contract of an activity with its own `[Version]` and keeps
the number. It also catches a new member of the activity description that ends up in the hash of activities that don't use
it: such a member is left out of the JSON at its default.

## Consequences

- Stored activity versions get other hashes, and compiled workflows no longer hold labels. Databases of earlier previews
  must be created again. After 4.0, a change to what the hash covers needs a migration.
- The catalog no longer shows build metadata: `4.0.0-dev+<commit>` is stored as `4.0.0-dev`.
- The name, category and description of the activity itself belong to the activity and not to one version. They are still
  set when the activity is first stored.

## Alternatives considered

- **Require a new version number for every label.** Simple, but one forgotten number stops a customer's upgrade, and
  workflows would keep the old wording until someone moves them to the new version.
- **Let the host that started last win.** Needs no recorded build. During an upgrade the labels would change back and forth
  with every restart.
- **Take the wording from the running host instead of the database.** Every host would show its own, but each reader of the
  catalog has to combine two sources, and JSON files and other sources would need the same in memory.
