---
status: accepted
date: 2026-12-06
---

# Kernel execution variable value capture

Status: accepted (6 December 2026).

## Context

An operator diagnosing an execution needs to see each value assigned to a selected variable. The live variable
holds the most recent value. A bounded diagnostic snapshot can identify an assignment but can lose the original
JSON shape or value. A declared final workflow output answers a separate question about what the workflow returned.

The [kernel proof](https://github.com/elsa-workflows/elsa-foundation/pull/6264) demonstrated ordered assignment
capture and JSON read-back on a shipped SQLite store with synthetic values and trusted kernel reads. The
production contract also needs persisted opt-in, authorization and audit, and independent payload expiry and
erasure. The proof's journal payload and fixed budget were experiment choices.

## Decision

### Policy and scope

Historical value capture defaults to off. A published definition can opt in one root variable by declaration.
The choice is part of the published version and survives restart. Capture applies only to a data shape positively
approved by the host and within the host's capture budget. A published choice cannot broaden host policy. The
slice respects the existing checkpoint cap. A variable that names another storage than `elsa.json` cannot opt in: its
history would keep the value in the place its author moved it out of.

The runtime applies the policy at the assignment boundary, after resolving the destination declaration. An explicit
variable write and an activity result bound to that variable both count. Initialization and edits to in-memory
objects without an assignment produce no assignment occurrence. A write to a shadowing declaration belongs to
that declaration.

### Ordered, durable records

For a selected declaration, each committed assignment produces an occurrence that identifies the run, published
declaration, responsible activity execution, and position in the run's committed sequence. Within one commit,
order follows the assignments the kernel observed. Changes from an uncommitted attempt are never visible as
history. Retrying a commit does not duplicate its occurrences.

The checkpoint makes the assignment metadata and its initial payload availability visible together. The payload
is an immutable JSON value for that occurrence, with a lifetime independent from the assignment metadata.
Keep the payload in an independently erasable record. Keep payload bytes out of the assignment record and
structural timeline. Reads return the available payload with its original JSON shape and types.

If an assignment would exceed the host's capture budget, the workflow proceeds with the actual assignment.
Its occurrence records a budget omission without payload bytes. Budget accounting cannot raise the checkpoint
cap. A captured JSON `null` is a present payload. Omitted, expired, and erased occurrences have an explicit
status and no available payload.

### Access and lifetime

Use the application's existing tenant and payload-access controls. The ordinary history read exposes assignment
metadata under its existing authorization. Reading the payload uses the authorized payload path and is audited
for the caller and occurrence without storing the value in the audit record. A read without the required
authorization or audit assurance does not disclose the payload. This decision grants no new access or tenancy
authority.

Expiry and authorized whole-payload erasure remove the historical payload and leave the assignment record
readable with its corresponding status. The historical copy has its own lifecycle. Erasing that copy has no
effect on live workflow state or declared final outputs. The terminal-output path remains independently readable
under its existing rules when history capture is off.

## Consequences

The kernel can retain ordered history for one explicitly selected declaration without widening ordinary diagnostics.
Implementations must qualify committed-write ordering, restart, permission enforcement and audit, and payload
retirement with metadata preserved. The first slice leaves activity input and output capture, the 6 MB S-15 case,
masking, strip-before-capture, and host-registered drivers to separate work.

## Alternatives considered

- **Keep bounded snapshots alone.** They keep diagnostic storage small and are suitable for routine inspection.
  They cannot guarantee the original JSON for an opted-in assignment.
- **Use session-scoped QA evidence for production history.** A session fits a deliberately opened test witness.
  A production operator needs an assignment selected by published policy to remain readable across restarts
  under production authorization and retention.
- **Store the original JSON inside the structural journal, as in the controlled proof.** This makes a simple
  commit witness, but retiring individual payloads would require rewriting or discarding operational history.
  Independently erasable payload records preserve the ordered assignment evidence.
- **Retain only the latest value or reuse the terminal-output read.** This gives a final result but loses the
  intermediate writes and the activity execution responsible for each.

## Related decisions

- [ADR 0056 — Execution evidence value capture is explicit and lean](0056-execution-evidence-value-capture-is-explicit-and-lean.md) describes session-scoped QA evidence.
- [ADR 0099 — Clean-slate execution kernel](0099-clean-slate-execution-kernel.md) describes the runtime and checkpoint boundaries.
- [Spec 1266](../../specs/1266-kernel-run-variables/spec.md) (architect-confirmed on
  [#6876](https://github.com/elsa-workflows/elsa-foundation/pull/6876)) decides *current*-value inspection, which this
  ADR leaves out. D1: a run's current variable values are shown under the sensitive-inspect permission, the rule for
  workflow outputs, with no audit record per read; the audited payload path above stays for history. D2: a variable
  whose declared policy hides its value (`ValueProtectionPolicy.HidesValue`) is redacted for every reader. A variable
  captured as history is therefore readable unaudited as its last value, and its history only through the audited path.
