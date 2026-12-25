# Feature Specification: Event correlation, match deadline and local events on the kernel host

**Feature Branch**: `agent/claude/kernel-event-inputs`

**Created**: 2026-12-11

**Status**: Implemented — 2026-12-11, [#6864](https://github.com/elsa-workflows/elsa-foundation/pull/6864).

**Input**: The generated activity reference (branch `agent/claude/6804-reference`) lists inputs that Studio offers and the
default (kernel) host refuses at publication. The owner decided on 2026-12-11 that the kernel is the source of truth and
that inputs Studio offers must work on the default host. This spec covers the four event inputs.

## Problem

The kernel host refuses four inputs of Event and Publish Event when a workflow is published
(`NativeActivityShapes`, `@event.Rules` and `publish.Rules`):

| Activity | Input | Refusal today |
|---|---|---|
| Event | Correlation ID (`CorrelationId`) | "this host matches events by name only" |
| Event | Match deadline (`ExpiresAt`) | "this host has no match deadline for an event wait" |
| Publish Event | Correlation ID (`CorrelationId`) | "this host publishes events by name only" |
| Publish Event | Local event (`IsLocalEvent`) | "this host has no local events" |

Example. An order workflow waits with Event `payment-received` and Correlation ID `order-42`. A payment workflow
publishes `payment-received` with Correlation ID `order-42`. Studio offers both inputs, but the default host refuses to
publish either workflow.

## What the designer activities say

From `Elsa.Activities.Primitives` (`Event`, `PublishEvent`) and the old core's router
(`GlobalBookmarkStimulusLookupResult.CorrelationMatches`, `StimulusDeliverySnapshot`):

- **Event correlation.** A nonblank value scopes a mid-flow wait: it resumes only on a published event with the same
  correlation id. A null or blank value keeps the wait unscoped: any event of that name resumes it. The value is
  trimmed. It does not filter starts.
- **Publish correlation.** A nonblank value scopes resume fan-in to waits that hold the same value. Waits without a
  correlation id do not resume. A null or blank value is a broadcast: every wait of that name resumes, with or without
  a correlation id.
- **Match deadline.** An optional deadline for a mid-flow wait. An event that arrives at or after the deadline does not
  match. Expiry does not wake, time out or cancel the activity: it keeps waiting.
- **Local event.** The event reaches only same-name Event waits inside the publishing workflow instance. It starts no
  workflow and resumes no wait in another instance. Correlation applies as for any publish.

## Clarifications

### Session 2026-12-11

- Q: Does a published event with a correlation id start new runs on the kernel host? → A: Yes, each with that correlation
  id, as Elsa 3 did (the owner, on 2026-12-24, replacing the answer of 2026-12-11). The kernel matches events by exact
  key, and a publish on the event's own key would also wake the waits without a correlation id. So every Event start
  listens on a second key, which only correlated publishes use.

## User Scenarios & Testing

### User Story 1 — Correlated wait and publish (Priority: P1)

An author sets Correlation ID on an Event and on a Publish Event. Both workflows publish on the default host. The wait
resumes only on the publish with its correlation id.

**Acceptance Scenarios**:

1. **Given** a wait for `paid` with correlation `order-1`, **When** `paid` is published with correlation `order-1`,
   **Then** the wait resumes with the payload.
2. **Given** the same wait, **When** `paid` is published with correlation `order-2`, **Then** it keeps waiting.
3. **Given** the same wait, **When** `paid` is published with no correlation id, **Then** it resumes (broadcast).
4. **Given** a wait for `paid` with no correlation id, **When** `paid` is published with correlation `order-1`,
   **Then** it keeps waiting.
5. **Given** a workflow that starts on `paid`, **When** `paid` is published with correlation `order-1`, **Then** one run
   starts, with the payload and correlation id `order-1`.
6. **Given** a correlated wait, **When** the host restarts before the event, **Then** the wait still resumes on the
   matching publish.

### User Story 2 — Match deadline (Priority: P2)

**Acceptance Scenarios**:

1. **Given** a wait with a deadline in the future, **When** the event arrives before it, **Then** the wait resumes.
2. **Given** a wait whose deadline has passed, **When** the event arrives, **Then** it does not resume and the activity
   keeps waiting; it is neither faulted nor cancelled.
3. **Given** a wait with a deadline, **When** the host restarts, **Then** the deadline still applies.

### User Story 3 — Local event (Priority: P2)

**Acceptance Scenarios**:

1. **Given** an instance with a wait for `step-done` and a local publish of `step-done` in another branch, **When** the
   publish runs, **Then** the wait in that instance resumes.
2. **Given** the same, **Then** no kernel publish is made: no other instance resumes and no run starts.
3. **Given** a local publish with a correlation id, **Then** only same-instance waits with that correlation id resume,
   following the publish correlation rule.

### Edge Cases

- A blank or whitespace correlation id is treated as none, on both activities.
- A correlated wait holds two kernel subscriptions; resume or cancel removes both.
- A deadline that cannot be read as a date and time faults the activity when it runs (`event.deadline-invalid`).
- The deadline is rounded up to the whole millisecond of the kernel's clock, so an event before the exact deadline
  still matches.
- Several same-name waits in one instance all resume on one local publish.

## Requirements

- **FR-001**: The kernel host publishes workflows that set Event `CorrelationId` or `ExpiresAt`, or Publish Event
  `CorrelationId` or `IsLocalEvent`, to any value or expression.
- **FR-002**: An Event wait with a correlation id resumes on a publish of its name with the same correlation id or with
  none, and on nothing else of its name.
- **FR-003**: An Event wait without a correlation id resumes on a publish of its name without a correlation id, and not
  on one with a correlation id.
- **FR-004**: A publish with a correlation id starts a run of every workflow that starts on the event's name. The run
  gets that correlation id and the event's payload. A publish without a correlation id behaves as today, and its runs
  have no correlation id. A correlation id over 1,024 bytes faults the publishing step.
- **FR-005**: An event delivered to a wait at or after its match deadline does not resume it; the wait stays. This holds
  for kernel deliveries, local publishes, the operator resume stimulus and test-run deliveries, so a test run answers as
  production does: a test run does not list a wait past its deadline as one it can deliver to.
  The deadline is judged when the instance processes the delivery, not when the event was published: the kernel's
  delivery carries no publish time. An event published just before the deadline but processed after it does not match.
- **FR-006**: A local publish resumes the matching waits of the publishing instance only, after the publishing turn
  commits, and makes no kernel publish.
- **FR-007**: Correlation and deadline of a wait are part of the instance's saved state and survive a restart,
  including the restored subscriptions.

## Success Criteria

- **SC-001**: Unit tests (xunit) cover matching, non-matching, broadcast, deadline before and after, local delivery and
  restart, on the Native model through the kernel host test turn.
- **SC-002**: The four refusals are gone from `NativeActivityShapes`; the mapper tests that relied on them are updated.

## Out of scope

- Starts of standalone Event triggers from a correlated publish. The converter creates none.
- Correlation on external ingress (`Target.Event`) and on the operator resume stimulus: they carry no correlation id
  and act as an uncorrelated publish.
- Event name trimming. The designer's Publish Event trims the name; the Native one does not, before or after this spec.
