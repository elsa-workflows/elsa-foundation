# Feature Specification: Verify embedded operations and protected calls

**Feature Branch**: `agent/codex/7679-1268-verify-embedded-operations`

**Created**: 2026-12-29

**Status**: Draft — provisional pending agreement and integration of the applicable decisions.

**Input**: An embedded caller can use a protected operation with the same permissions as an HTTP caller. A maintainer can prove that installing Core alone does not require the web host, a database framework or a shell.

## User Scenarios & Testing

### User Story 1 - Install just the capability (Priority: P1)

**Why this priority**: An application author can install and run an ordinary operation without a web host.

**Independent Test**: Install an isolated sample, run a pure evaluation and compare it with direct and indirect dependency failures.

**Acceptance Scenarios**

1. A clean published consumer resolves the default through ordinary registration and evaluates supplied data without a user, shell or web stack.
2. A forbidden framework, package, helper or indirect dependency gives the complete path. A newly affected project fails even if another project was fixed.

### User Story 2 - Protect calls and replacements (Priority: P2)

**Why this priority**: A host can replace rotation behavior without bypassing the permission check or tenant boundary.

**Independent Test**: Use a synthetic rotation with a counted policy and a mutation log. Compare default and replacement through both entry points.

**Acceptance Scenarios**

1. Missing identity and insufficient permission produce distinct failures and zero writes. A wrong tenant cannot read or mutate. A permitted call has the expected result and exactly one mutation.
2. A missing or conflicting declaration prevents activation of the invalid contract at build time. An intentional anonymous declaration is valid. Competing explicit selections fail in both orders. A replacement cannot be resolved as an alternative public unprotected operation.

### User Story 3 - Make outcomes predictable (Priority: P3)

**Why this priority**: A developer can choose between a normal call, a preview and an optional authorization result.

**Independent Test**: Count authorizations and invocations on success, revocation, conflict, cancellation and store failure.

**Acceptance Scenarios**

1. A preview makes no write. Revoking permission before the real call prevents mutation. The optional attempt checks authorization once and invokes at most once.
2. Cancellation, stale revisions, domain errors and storage failures retain their ordinary behavior. The optional result represents only authorization and successful values. Sensitive values never appear in failures, logs or output.

### Edge Cases

Cover a framework reference hidden by a helper, conflicting shell and direct selections, absent and anonymous identities, caller-supplied grants, missing declarations on one overload, unsupported replacements, an unavailable API feature and a revoked grant between preview and use. An unavailable dependency graph is incomplete evidence.

## Requirements

### Functional Requirements

- **FR-001** Check source and installed dependencies independently. Show direct and transitive paths to forbidden frameworks and implementation packages. Exclude test-only dependencies from the consumer graph.
- **FR-002** Ratchet known web dependencies by project identity and offending path. Reject extra projects, extra paths and reintroduction after removal. Keep each remaining exception visible until the set is empty.
- **FR-003** Require an explicit permission or intentional anonymous declaration on every protected operation. Missing or contradictory declarations fail the build. Pure evaluation stays unprotected.
- **FR-004** Use the same protected application operation for direct and HTTP calls. Assert exact granted response status and body, distinct unauthenticated and denied outcomes, tenant isolation, redaction and zero unauthorized writes.
- **FR-005** Allow one explicit choice in place of a default. Reject conflicting choices independently of registration order. Preserve the protection boundary for every supported replacement.
- **FR-006** Provide an advisory preview by default. Generate an authorization-only attempt only when requested. Preserve normal cancellation, concurrency, domain and infrastructure failures on both invocation paths.
- **FR-007** Report dependency proof, negative compilation, actual behavior and simulated evidence separately. A test double alone cannot certify generated production code.

## Success Criteria

### Measurable Outcomes

- **SC-001** A clean consumer completes evaluation with zero forbidden dependencies. Every planted dependency has a reproducible path and no new path is accepted.
- **SC-002** Every forbidden call leaves the mutation count at zero, even after replacement. Every allowed rotation has exactly one mutation and the expected response.
- **SC-003** A preview followed by a call checks twice. Every optional attempt checks once. None of the four non-authorization failure cases becomes a denial.

## Assumptions

D-1 through D-3 and ADRs 0068, 0080, 0095, 0103 and 0106. Coordinate the protected-interface evidence with the layout checks. The production Identity separation and full Secrets migration are separate delivery work.

Use a bounded example with synthetic secrets and identities. This proposal defines verification and the feasibility experiment. It does not deliver a production generator, publish packages, change a real module, introduce a new UI or approve a production migration.
