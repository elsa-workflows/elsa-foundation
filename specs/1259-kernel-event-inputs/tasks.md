# Tasks: Event correlation, match deadline and local events on the kernel host

Spec: [spec.md](spec.md) · Plan: [plan.md](plan.md)

## Phase 1: Native activities and model

- [x] T001 Native `Event`: `CorrelationId`, `ExpiresAt` inputs; `EventTrigger` carries them (FR-002, FR-005)
- [x] T002 Native `PublishEvent`: `CorrelationId`, `IsLocalEvent` inputs; `PublishEffect` carries them (FR-004, FR-006)
- [x] T003 `WaitEntry.CorrelationKey` and `WaitEntry.Expires`; register, unregister and restore the correlation
      subscription (FR-002, FR-003, FR-007)
- [x] T004 Deadline check on kernel deliveries, the resume stimulus and local events (FR-005)
- [x] T005 Local publish as a `native.local-event` message to self; its receipt resumes matching waits (FR-006)

## Phase 2: kernel host

- [x] T006 Remove the four refusals from `NativeActivityShapes`; state the correlated-publish limit (FR-001, FR-008)

## Phase 3: tests and wrap-up

- [x] T007 `NativeTurn` records subscriptions and publications
- [x] T008 Tests: correlated match, mismatch, broadcast, uncorrelated wait vs correlated publish, restart, deadline
      before and after (and after restart), local delivery with and without correlation, no kernel publish for a
      local event, mapper accepts the four inputs (SC-001, SC-002)
- [x] T009 Build and run the KernelHost unit tests; review rounds until clean; set the status
