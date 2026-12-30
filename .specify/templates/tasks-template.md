---

description: "Task list template for feature implementation"
---

# Tasks: [FEATURE NAME]

**Input**: Design documents from `/specs/[###-feature-name]/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/

**Tests**: Include tests required by applicable repository policy even when the feature specification is silent. For Foundation feature classes and logic-bearing implementations in scope, include the tests required by [framework §2.23](../memory/constitution-framework.md#223-unit-tests): a feature-registration test only where a feature's wiring carries logic (conditional registration, decoration, options validation), since the §2.23.1 composition test covers every feature's plain registrations, and risk-based behaviour tests for logic-bearing implementations. Test existence and test-first cadence are separate: for greenfield work, follow the application cadence in [framework §2.21.2](../memory/constitution-framework.md#2212-greenfield-test-discipline). Use test-first ordering and require a failing run only when the application's derived constitution declares TDD. Add other test tasks when requested or warranted by the story's changed behavior, contracts, or acceptance criteria. Omit test tasks when no testing obligation applies (for example, a docs-only correction); do not invent unrelated runtime tests.

**Undeclared cadence**: For greenfield work without a cadence declared in the application's derived constitution, record the gap in the plan and tasks for the application owner to resolve. Do not infer a test-first requirement from these examples or omit applicable required tests.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story. The test-before-implementation sample ordering below illustrates TDD only; when generating tasks, reorder tests and task IDs to match the cadence declared by the application's derived constitution.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Use the exact paths in plan.md. The examples below are relative to `modules/[Module]/`.
- Adapt them to the owning area. Omit unused adapters and setup. Identify shared files and consumers before scheduling parallel edits.

<!--
  ============================================================================
  IMPORTANT: The tasks below are SAMPLE TASKS for illustration purposes only.

  The /speckit-tasks command MUST replace these with actual tasks based on:
  - User stories from spec.md (with their priorities P1, P2, P3...)
  - Feature requirements from plan.md
  - Entities from data-model.md
  - Endpoints from contracts/

  Tasks MUST be organized by user story so each story can be:
  - Implemented independently
  - Tested independently
  - Delivered as an MVP increment

  DO NOT keep these sample tasks in the generated tasks.md file.
  ============================================================================
-->

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Project initialization and basic structure

- [ ] T001 Identify affected operations, callers, test projects and existing fixtures in [paths]
- [ ] T002 Record the contracts and behaviors to preserve in [plan]
- [ ] T003 [P] Check current build and test commands for [project]

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: List only shared prerequisites that block the relevant stories. Omit this phase if none apply.

Examples for a backend change, where applicable

- [ ] T004 Agree the shared operation signature in src/Core/[Capability]/[Contract].cs
- [ ] T005 [P] Identify the risk cases and retained evidence in [test plan]
- [ ] T006 Check required authorization declarations in src/Core/[Capability]/[Contract].cs
- [ ] T007 Identify the owning assembly for any shared registrations in [path]
- [ ] T008 Confirm provider and tier requirements in [test project]
- [ ] T009 Check affected callers against the agreed contract in [paths]

**Checkpoint**: Foundation ready - user story implementation can now begin in parallel

---

## Phase 3: User Story 1 - [Title] (Priority: P1) 🎯 MVP

**Goal**: [Brief description of what this story delivers]

**Independent Test**: [How to verify this story works on its own]

### Tests for User Story 1 (when applicable)

> When the application's derived constitution declares TDD, write these tests first and verify they fail before implementation. Otherwise, place test tasks according to the application's declared cadence.

- [ ] T010 [P] [US1] Test [behavior and failure] in tests/Tests/[Capability]/[Operation]Tests.cs
- [ ] T011 [P] [US1] Verify [replacement or conditional wiring] in tests/Tests/[Capability]/[Feature]RegistrationTests.cs where wiring carries logic

### Implementation for User Story 1

- [ ] T012 [US1] Describe [operation input] in src/Core/[Capability]/[Operation]Request.cs
- [ ] T013 [US1] Implement [behavior] in src/Core/[Capability]/[Service].cs
- [ ] T014 [US1] Register the ordinary service in src/Core/[Registration].cs
- [ ] T015 [US1] Adapt the operation to HTTP if exposed in src/Api/[Capability]/[Operation]Endpoint.cs
- [ ] T016 [US1] Verify [embedded behavior] and [HTTP outcome where applicable] in [test project]
- [ ] T017 [US1] Check [affected consumer] in [path]

**Checkpoint**: At this point, User Story 1 should be fully functional and testable independently

---

## Phase 4: User Story 2 - [Title] (Priority: P2)

**Goal**: [Brief description of what this story delivers]

**Independent Test**: [How to verify this story works on its own]

### Tests for User Story 2 (when applicable)

- [ ] T018 [P] [US2] Test [scenario] in tests/Tests/[Capability]/[Story]Tests.cs
- [ ] T019 [P] [US2] Test [provider-specific risk] in tests/[project]/[Capability]/[Store]Tests.cs

### Implementation for User Story 2

- [ ] T020 [US2] Define [store operation] in src/Core/[Capability]/[Store].cs
- [ ] T021 [US2] Implement [provider behavior] in src/[Provider]/[Capability]/[Implementation].cs
- [ ] T022 [US2] Integrate the operation in src/Core/[Capability]/[Service].cs
- [ ] T023 [US2] Verify [persistence invariant] against [selected providers] in [test project]

**Checkpoint**: At this point, User Stories 1 AND 2 should both work independently

---

## Phase 5: User Story 3 - [Title] (Priority: P3)

**Goal**: [Brief description of what this story delivers]

**Independent Test**: [How to verify this story works on its own]

### Tests for User Story 3 (when applicable)

- [ ] T024 [P] [US3] Test [behavior] in tests/Tests/[Capability]/[Story]Tests.cs
- [ ] T025 [P] [US3] Test [wire contract] in tests/Tests/[Capability]/[Operation]EndpointTests.cs

### Implementation for User Story 3

- [ ] T026 [US3] Implement [query] in src/Core/[Capability]/[Service].cs
- [ ] T027 [US3] Bind and validate [query input] in src/Api/[Capability]/[Operation]Endpoint.cs
- [ ] T028 [US3] Verify [affected consumer] in [path]

**Checkpoint**: All user stories should now be independently functional

---

[Add more user story phases as needed, following the same pattern]

---

## Phase N: Polish & Cross-Cutting Concerns

**Purpose**: Improvements that affect multiple user stories

- [ ] TXXX [P] Documentation updates in docs/
- [ ] TXXX Code cleanup and refactoring
- [ ] TXXX Performance optimization across all stories
- [ ] TXXX [P] Additional scope-specific tests (when warranted) in tests/
- [ ] TXXX Security hardening
- [ ] TXXX Run quickstart.md validation
- [ ] TXXX Move lasting facts into the owning module's docs and delete this spec folder in this PR (docs/reference/spec-lifecycle.md transition rule)

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies - can start immediately
- **Foundational (Phase 2)**: Record the actual shared prerequisites after setup
- **User Stories (Phase 3+)**: Each story depends on its own prerequisites
  - User stories can then proceed in parallel (if staffed)
  - Or sequentially in priority order (P1 → P2 → P3)
- **Polish (Final Phase)**: Depends on all desired user stories being complete

### User Story Dependencies

- **User Story 1 (P1)**: Can start after Foundational (Phase 2) - No dependencies on other stories
- **User Story 2 (P2)**: Can start after Foundational (Phase 2) - May integrate with US1 but should be independently testable
- **User Story 3 (P3)**: Can start after Foundational (Phase 2) - May integrate with US1/US2 but should be independently testable

### Within Each User Story

- Place test tasks according to the application's declared cadence (§2.21.2); when the application's derived constitution declares TDD, write tests before implementation and verify they fail
- Identify contracts and distinct regression risks before changing behavior
- Keep the capability and its tests together. Separate mechanical moves from behavior or schema changes
- Verify affected consumers and shared dependencies before integration
- Story complete before moving to next priority

### Parallel Opportunities

- All Setup tasks marked [P] can run in parallel
- All Foundational tasks marked [P] can run in parallel (within Phase 2)
- Run independent tasks in parallel only where files, contracts and fixtures permit it
- Give a shared edit one owner and verify common consumers on the integrated revision

---

## Parallel Example: User Story 1 (TDD cadence only)

```bash
# Independent files and stable inputs are required.
Task: "Test [operation] behavior in tests/Tests/[Capability]/[Operation]Tests.cs"
Task: "Test [conditional wiring] in tests/Tests/[Capability]/[Feature]RegistrationTests.cs"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup
2. Complete the prerequisites for the first story
3. Complete Phase 3: User Story 1
4. **STOP and VALIDATE**: Test User Story 1 independently
5. Deploy/demo if ready

### Incremental Delivery

1. Complete Setup + Foundational → Foundation ready
2. Add User Story 1 → Test independently → Deploy/Demo (MVP!)
3. Add User Story 2 → Test independently → Deploy/Demo
4. Add User Story 3 → Test independently → Deploy/Demo
5. Each story adds value without breaking previous stories

### Parallel Team Strategy

With multiple developers:

1. Team completes Setup + Foundational together
2. Once shared interfaces are stable, assign independent changes by file and consumer.
   - Developer A: User Story 1
   - Developer B: User Story 2
   - Developer C: User Story 3
3. Stories complete and integrate independently

---

## Notes

- [P] tasks = different files, no dependencies
- [Story] label maps task to specific user story for traceability
- Each user story should be independently completable and testable
- Verify tests fail before implementation only when the application's derived constitution declares TDD
- Commit after each task or logical group
- Stop at any checkpoint to validate story independently
- Avoid: vague tasks, same file conflicts, cross-story dependencies that break independence
