# Specification Quality Checklist: Verify embedded operations and protected calls

**Purpose** Verify [the provisional specification](../spec.md) before implementation planning. Reviewed 29 December 2026.

## Content Quality

- [x] Describes the contributor or consumer outcome in plain language.
- [x] Keeps implementation mechanics in the plan.
- [x] Includes scenarios, requirements, outcomes, assumptions and exclusions.

## Requirement Completeness

- [x] Each story has an independent test and explicit acceptance cases.
- [x] Requirements have observable results and measurable success criteria.
- [x] Covers edge cases, dependencies and limits without unresolved placeholders.

## Feature Readiness

- [x] Story 1 specifies how to verify this outcome. A clean consumer completes evaluation with zero forbidden dependencies. Every planted dependency has a reproducible path and no new path is accepted.
- [x] Story 2 specifies how to verify this outcome. Every forbidden call leaves the mutation count at zero, even after replacement. Every allowed rotation has exactly one mutation and the expected response.
- [x] Story 3 specifies how to verify this outcome. A preview followed by a call checks twice. Every optional attempt checks once. None of the four non-authorization failure cases becomes a denial.

These checks assess whether the scenarios specify verifiable outcomes. They do not report an implementation result or approval.
