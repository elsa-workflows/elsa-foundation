# Artifact reviews

## Specification — 1 November 2026

Author review, not an independent/full PR round. Checked user journeys, existing #2907 acceptance, scope boundaries and specification quality.

- Corrected an ordering problem: P1/SC-001 originally required the P3 explicit-claim flow. P1 now proves existing exact completion first, with human claim contention retained in FR-006/SC-003.
- Kept task claim, external work, profile and supported operational contract obligations visible. Existing completion APIs and native BpmnProcess Studio compatibility do not establish those remaining obligations.
- Kept first-class discovery after a fresh browser/host restart mandatory; a script-supplied ID or browser-local list is insufficient.
- Confirmed #3597 owns optional bpmn-js feasibility, #2736 remains the existing import-meaning safeguard, and this feature neither chooses that editor nor silently drops executable meaning.
- Existing identity/resource policies, qualified host profile and native/ETL work are the default boundaries. No team assignment, remote-worker protocol, neutral-contract ratification or general task-runner selection is inferred.

All16 quality checks pass; no clarification marker remains. Specification is ready for planning under the standing program authorization. Status remains Draft until planning/constitution and task review complete.

## Plan and contracts — 1 November 2026

Author artifact review, not an independent/full PR round. Applied both constitution gate indexes and the contributor checklist to the source-grounded plan, research, data model, three contracts and validation guide.

- Chose the existing Design-bearing BPMN Interchange package for a separately composed authored-publishing feature rather than pre-creating another project. Runtime-only discovery/recovery retains no Design reference.
- Corrected FR006 to distinguish claim-required work from legacy unclaimed completion. An optional claim field on old state would be ignored by old readers; explicit new material/state versions and unchanged legacy input fingerprints are mandatory.
- Preserved existing source/material admission checks. ETL creates/selects an ordinary published closed service workflow through the existing selector/lifecycle, avoiding a hidden compilation/retention path or manual artifact-ID authoring.
- Required explicit owned XML retention after the actual old-host probe lost candidate binding metadata. The real pre-claim writer stores are archived and downloaded/member-verified before implementation.
- Bounded catalogs permit empty filtered pages and preserve the original live-source clock in protected continuations. No unbounded fill loop or speculative new index/store.
- Selected existing completion permission plus per-resource authorization for claim ownership; no team assignment, publisher-only access or lease policy is introduced.
- Kept public API/magnitude, actual host/browser, both frozen Studio families and resulting-main gates as required future checks, not inferred passes. No PR3410 version exception is reused.

All research questions are resolved sufficiently for executable task generation; no known constitutional exception is required. Optional Spec Kit git hooks are disabled in git-config.yml; agent-context hook is disabled. Plan is ready for tasks under standing authorization. No production change or full-PR review round is claimed.

## Tasks and cross-artifact review — 1 November 2026

Author artifact review before implementation, not a full PR review. All39 ordered tasks have explicit paths; US1 has11, US4 has3, US2 has7 and US3 has8; setup/foundation has5 and final delivery5. Only actual setup/capture T001–002 is complete. P1 is the next product checkpoint; it cannot close the whole feature.

| Requirements/outcomes | Tasks |
|---|---|
| FR001–003, FR009; supported authored publication | T003–009, T013, T020–021, T035 |
| FR004–005, FR007, FR013–014; scoped discovery/inspection/replay | T010–016, T023–025, T030–034 |
| FR006; exact claims/old-reader refusal | T027–033 |
| FR008, FR010–012; external work/retry/settlement | T011, T020–026, T031–034 |
| FR015–017; runtime-only/compatibility/released semantics | T017–019, T027–033, T036 |
| FR018–019; actual product and physical evidence | T013–018, T026, T032–034 |
| FR020–021; honest status and operational boundaries | T035–039 |
| SC001; human Studio restart journey | T006–016 |
| SC002; actual ETL recovery | T020–026 |
| SC003; claims/interruption/replay | T027–034 |
| SC004; both frozen families/native compatibility | T017–019 |
| SC005; capability/scope/runtime-only | T009–014, T019, T023–025, T030–034 |
| SC006; reproducible delivery evidence/checkpoints | T002, T016–019, T026–027, T033–039 |

No uncovered buildable requirement or constitutional contradiction found. Corrected T017 to name shared normalized traces explicitly; retained actual pre-writer capture before claims. Optional task git hooks are disabled by repository configuration. Specification moves to Approved; final API/version/host/browser checks and the independent full-PR loop remain future gates. No merge or runtime acceptance is implied by artifact review.

## Capability dependency correction — 1 November 2026

During T009 implementation, the existing capability declaration/registration was found in its implementation assembly. Adding that dependency would contradict the contract boundary in framework §§2.1/2.5/2.18. The amended plan/task lifts the existing declarations and thin registration into that domain's Core, with forwarding for old API binaries and focused compatibility/registration checks. The actual publisher needs this boundary to advertise its optional route. This is an implementation decision under standing authorization, not a constitutional exception, new capability framework or full PR review round. A new BPMN publishing project remains unnecessary.

## Backend publication checkpoint — 1 November 2026

T006–008 implemented and checked. Optional publisher/capability wiring is implemented with positive/absent route controls and old binary compatibility; T009 remains pending its remaining runtime-only validation. The real-host source48259 attempt exposed a valid catalog reader shape with an unloaded parent Definition. Source9d3fd45f0 fixes the lookup through the visible parent query and adds the corresponding regression;167 interchange tests and the actual host journey pass. [Source-bound receipt](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/specs/1184-direct-bpmn-studio/evidence/publication/README.md) retains that failed attempt and the successful two-restart control.

Author inspection also preserved raw publication identity and post-material timestamps; no model-frame writer or legacy completion fingerprint changed. The read-only storage observer uses the provider reader for model material/receipts, respecting the different storage encoding of typed fields and opaque JSON. No new Studio, runtime-only host, frozen-family or full feature acceptance is inferred from backend controls. Full PR review rounds remain0.

## Durable catalog checkpoint — 1 November 2026

T010 implemented and verified with bounded provider pages and the existing protected continuation codec. Catalog DTOs remain internal transport projections; source authorization precedes material access, execution authorization precedes retained result disclosure. No private adapter document is returned. Actual source1e608cb8a discovers the immutable publication and retained run after a real host restart, then completes/replays successfully. [Evidence](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/specs/1184-direct-bpmn-studio/evidence/catalog/README.md) preserves failing controls and the corrected registration assertion. Full server locked restore also corrected the genuinely stale transitive capability-Core lock files revealed by CI, with unchanged external package entries. This is an implementation checkpoint, not a full PR review round or Studio acceptance.

## Inspection and typed-client checkpoint — 1 November 2026

T009/T011/T012/T015 verified at source5cf3ef441, containing maine589. Inspection uses model-owned projection and explicit HTTP mapping, authorizing the exact returned revision. Client commands retain request content/identity and connection scope across uncertainty. No execution/claim writer or legacy request fingerprint changed. The full architecture suite exposed the capability implementation's required sibling-project placement, missing optional reader and unqualified publisher failure mapping; all were corrected with608passing architecture cases. The raw-copy Runtime-only fixture failed; consistent SQLite backup now proves accepted work with Design absent/admission off. [Source-bound evidence](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/specs/1184-direct-bpmn-studio/evidence/inspection/README.md) preserves559current BPMN cases,30client controls/mutation, actual six-store proof, failed controls and remaining acceptance. No full PR review round or browser acceptance is inferred.
