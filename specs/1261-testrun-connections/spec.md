# Feature Specification: Test Runs use the host's connections

**Feature Branch**: `agent/claude/1261-testrun-connections`

**Created**: 2026-12-11

**Status**: Implemented — 2026-12-11, [#6868](https://github.com/elsa-workflows/elsa-foundation/pull/6868).

**Input**: Follow-up to #6396 (PR #6861). The owner decided on 2026-12-11 that a direct Test Run on the default (kernel)
host uses the same connections as a published run of that host.

## Problem

An author builds a workflow whose step calls a partner API through the connection `partner-api`: a Send HTTP Request
with Connection `partner-api`, or an installed activity with a connection input bound to it. They press Test Run in
Studio. The step fails:

| Step | Result in a Test Run today |
|---|---|
| Installed activity with a bound connection input | faults `hosted.connection-unavailable` before it runs |
| Send HTTP Request with a Connection | faults `http.connection.unavailable` |

A published run of the same workflow on the same host gets the connection. The author cannot try the step they most
want to try before publishing.

Why. A direct Test Run keeps its actors in a private actor namespace of the shell (`elsa-private-…`), so that real
events, schedules and inbound HTTP never reach a Test Run and its actors expire apart from production runs. #6396
compared that namespace with the shell's tenant, read the mismatch as "another tenant", and applied no connection. The
namespace is not a tenant: the Test Run belongs to the shell's tenant, the same people who may start a Test Run may
publish and run the workflow, and the connection lookup already reads the shell tenant's connections for every run.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Test a step that calls a partner API (Priority: P1)

An author Test Runs a draft whose Send HTTP Request or installed connector activity uses a connection of the host. The
step runs with that connection's credentials, as it would in a published run.

**Why this priority**: it is the whole feature.

**Independent Test**: start a Test Run on the default host whose step uses a connection; the step reaches the API with
the connection applied.

**Acceptance Scenarios**:

1. **Given** a host with connection `partner-api`, **When** a Test Run runs an installed activity whose connection input
   is bound to `partner-api`, **Then** the activity runs and the connection is applied to its request.
2. **Given** the same host, **When** a Test Run runs Send HTTP Request with Connection `partner-api`, **Then** the request
   is sent with the connection applied and the response is masked as in a published run.
3. **Given** a Test Run that dispatches a child workflow under test, **When** the child uses a connection, **Then** it
   gets it as the parent does.

### User Story 2 - No other tenant gets the host's connections (Priority: P1)

A run admitted under any scope other than the shell's tenant or the shell's own Test Run namespace still gets no
connection of the shell's tenant.

**Why this priority**: tenant isolation (ADR 0097) must not weaken.

**Independent Test**: a run admitted under another tenant, another shell's Test Run namespace, or no tenant gets no
connection.

**Acceptance Scenarios**:

1. **Given** a run admitted under another tenant, **When** it uses a connection, **Then** it is refused as today.
2. **Given** a run admitted under another shell's Test Run namespace, **When** it uses a connection, **Then** it is refused.
3. **Given** a shell that takes no direct Test Runs, **When** a run admitted under any other scope uses a connection,
   **Then** it is refused.

### Edge Cases

- A tenant id that differs from the shell's only in case is another tenant and is refused (ordinal comparison).
- A missing admitted tenant is refused.
- The Test Run namespace exists only when the shell takes direct Test Runs; without it only the shell's tenant applies.
- Masking of revealed credentials, host policy and redirect handling stay as they are for a published run.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The default host MUST apply its tenant's connections to a run admitted under the shell's tenant or under
  the shell's own Test Run namespace.
- **FR-002**: The host MUST apply no connection to a run admitted under any other scope, including another shell's Test
  Run namespace, a case variant of the tenant, or no tenant.
- **FR-003**: FR-001 and FR-002 MUST hold for both paths: an installed activity that resolves a connection itself, and
  the native Send HTTP Request job.
- **FR-004**: A Test Run MUST keep its private actor namespace: ingress isolation, expiry and storage of Test Runs do not
  change.
- **FR-005**: Documentation and code comments that say a Test Run gets no connection MUST be corrected.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A Test Run of a workflow that uses a host connection gives the same step result as a published run of it.
- **SC-002**: Every scope other than the two in FR-001 is refused, each covered by a unit test that fails when its guard
  is removed.

## Assumptions

- Starting a Test Run and publishing need the same permission (`workflows/publishing:manage`), so a Test Run gains no
  reach an author lacks today.
- A Test Run already makes outbound HTTP calls without a connection; the connection adds credentials only.
- No ADR change: the Test Run namespace is part of the shell's tenant, so ADR 0097's "a run resolves connections within
  the executing tenant only" holds.
- No Studio change: Studio starts Test Runs as before.
- Out of scope: hosts other than the default kernel host; connection management.
