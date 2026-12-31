# Architecture decision records

Index of every ADR in this folder. Generated from each file's H1 and status line; the ADR files are the source of truth.
A new ADR takes the highest number in the main series plus one. Two open branches can still pick the same number, so check open pull requests that add a file under `docs/adr/`, and the `initiative/*` branches, before choosing. An initiative's ADRs take the number its coordinator reserves on the board, across `main`, every [initiative branch](../contributing/initiatives.md#the-initiative-branch) and open PRs; their PRs do not edit this index, which the coordinator updates when merging them into the initiative branch.

An ADR proposed from an [initiative](../contributing/initiatives.md) follows its [agreement rule](../contributing/initiatives.md#how-work-flows): the author prepares the acceptance status, the required humans agree the final commit, and the coordinator records that commit on the board. A status line or bot approval alone is not agreement. Other ADRs keep their existing practice.

| Number | Title | Status |
|---|---|---|
| 0026 | [Activity Availability Uses A Layered Policy Stack](0026-activity-availability-policy-stack.md) | (none) |
| 0027 | [Scoped Variable References Include Declaring Scope](0027-scoped-variable-references-include-declaring-scope.md) | Proposed |
| 0028 | [Loop Body Runs In A Per-Iteration Variable Scope](0028-loop-body-runs-in-a-per-iteration-variable-scope.md) | Accepted |
| 0034 | [Workflow Definitions Reconcile From And Export To Git](0034-workflow-definitions-reconcile-from-and-export-to-git.md) | Proposed |
| 0035 | [Serialization Unifies On The Alias Registry And Retires Open-Object Polymorphism](0035-serialization-unifies-on-the-alias-registry-and-retires-open-object-polymorphism.md) | Accepted |
| 0036 | [Dynamic (`Any`) Expression Values Materialize As `JsonNode` With Per-Engine Adapters](0036-dynamic-any-expression-values-materialize-as-jsonnode-with-per-engine-adapters.md) | Accepted |
| 0037 | [Studio Management Bridge Keeps Host Management Keys Server-Side](0037-studio-management-bridge-keeps-host-management-key-server-side.md) | Accepted |
| 0038 | [Artifact Hash Is Purely Behavioral and Executables Are Content-Addressed](0038-artifact-hash-is-purely-behavioral-and-executables-are-content-addressed.md) | Accepted |
| 0039 | [Layout Sidecar Lives on the Source Reference](0039-layout-sidecar-lives-on-the-source-reference.md) | Accepted |
| 0040 | [One Artifact Store with Reference-Derived Lifetime](0040-one-artifact-store-with-reference-derived-lifetime.md) | Accepted |
| 0043 | [Publication Slots Define Start Authority](0043-publication-slots-define-start-authority.md) | Accepted |
| 0044 | [`sourceKind` is canonical on executable inspection contracts](0044-source-kind-is-canonical-on-executable-inspection.md) | Accepted |
| 0045 | [Workflow Value Flow Uses Role-Owned Bindings And Immutable Invocation Records](0045-workflow-value-flow-uses-role-owned-bindings-and-immutable-invocation-records.md) | Accepted |
| 0046 | [Output Binding Coercion Uses Pinned Value Representations](0046-output-binding-coercion-uses-pinned-value-representations.md) | Proposed |
| 0048 | [Container Output Captures Resolve Through Producer-Visible Variable Frames](0048-container-output-captures-resolve-through-producer-visible-variable-frames.md) | Accepted |
| 0050 | [Author-requested forward workflow versions preserve automatic assignment](0050-author-requested-forward-workflow-versions.md) | Proposed |
| 0051 | [Interactive design commands recover from authoritative state](0051-interactive-design-commands-recover-from-authoritative-state.md) | Accepted |
| 0063 | [BPMN moves to a host-agnostic library](0063-bpmn-moves-to-a-host-agnostic-library.md) | Accepted |
| 0064 | [Flowchart Infers Joins From Propagated Dead Paths](0064-flowchart-infers-joins-from-propagated-dead-paths.md) | Proposed |
| 0066 | [Reusable-Activity Publication Orders Its Writes Instead of Requiring One Transaction](0066-reusable-activity-publication-orders-writes-instead-of-one-transaction.md) | Accepted |
| 0067 | [Package versioning uses two version lines with a computed patch digit](0067-package-versioning-uses-two-lines-with-computed-patch.md) | Proposed |
| 0068 | [First-party REST APIs use ASP.NET Core Minimal APIs through endpoint classes](0068-first-party-rest-apis-use-aspnet-core-minimal-apis.md) (absorbs 0070, 0071) | Accepted |
| 0073 | [EF Core is the only first-party persistence family](0073-ef-core-is-the-only-first-party-persistence-family.md) | Accepted |
| 0074 | [First-party EF stores retry in bounded application loops, not EF's retrying execution strategy](0074-first-party-ef-stores-retry-in-bounded-application-loops.md) | Accepted |
| 0075 | [Oracle is not a supported first-party EF Core engine](0075-oracle-is-not-a-supported-ef-core-engine.md) | Accepted |
| 0076 | [Persistence tooling runs inside the host's closure](0076-persistence-tooling-runs-inside-the-host-closure.md) | Accepted |
| 0077 | [A module upgrades in place only when its persisted schema is unchanged](0077-a-module-upgrades-in-place-only-when-its-persisted-schema-is-unchanged.md) | Accepted |
| 0078 | [Workflow executions are virtual actors, and cluster membership is a foundation contract](0078-workflow-executions-are-virtual-actors-and-cluster-membership-is-a-foundation-contract.md) | Accepted |
| 0079 | [Foundation.Host package sets are declared by a manifest, with a policy per package](0079-foundation-host-package-sets-are-declared-by-a-manifest-with-a-policy-per-package.md) | Accepted |
| 0080 | [Elsa 4 simplification decisions](0080-elsa-4-simplification-decisions.md) | Accepted |
| 0081 | [Agent integration: Elsa owns tools, risk, identity and context](0081-mediate-agent-harness-capabilities.md) | (none) |
| 0082 | [Activity Presentation Is Source-Owned Metadata](0082-activity-presentation-is-source-owned-metadata.md) | Accepted |
| 0083 | [JavaScript Binding Grammar Is Selected by Host Policy and Pinned at Publish](0083-javascript-binding-grammar-is-pinned-at-publish.md) | Proposed; amendment accepted 2026-11-12 |
| 0085 | [Elsa 3.8/3.9 Parity: Identity Administration and Scope](0085-elsa-3-parity-identity-administration-and-scope.md) | Accepted |
| 0086 | [Native And BPMN Compensation Stay Separate Semantics Over Shared Runtime Identity](0086-native-and-bpmn-compensation-stay-separate.md) | Accepted |
| 0089 | [Scripts Read Variables By Name And Publish Pins Them As Declared Parameters](0089-scripts-read-variables-by-name-and-publish-pins-them-as-declared-parameters.md) | Accepted |
| 0090 | [Activities Change Variables As A Unit Of Work Committed With The Step](0090-activities-change-variables-as-a-unit-of-work-committed-with-the-step.md) | Accepted |
| 0091 | [JSON Data Passes Through Unchanged And Every Serializer Derives From One Baseline](0091-json-data-passes-through-unchanged-and-every-serializer-derives-from-one-baseline.md) | Accepted (hash-input amendment 2026-11-20) |
| 0092 | [Variable Reads And Writes Share One Versioned Lifecycle](0092-variable-reads-and-writes-share-one-versioned-lifecycle.md) | Accepted (decision 8 amended 2026-11-16; decisions 6 and 9 amended 2026-11-18, #4791) |
| 0093 | [Background Execution Eligibility Is One Set Of Criteria](0093-background-execution-eligibility-is-one-set-of-criteria.md) | Accepted |
| 0094 | [Agent-owned content uses shared revisions and provider-derived activities](0094-agent-definitions-own-authored-content-and-providers-publish-activities.md) | Accepted |
| 0095 | [Decisions owns business-decision semantics](0095-decisions-owns-business-decision-semantics.md) | Accepted |
| 0097 | [Elsa 4 multi-tenancy: contract-level scope and shared-store isolation](0097-elsa-4-multi-tenancy-contract-level-scope.md) | Accepted |
| 0099 | [Clean-slate execution kernel: actor runtime, durable actors, execution models](0099-clean-slate-execution-kernel.md) | Accepted with conditions |
| 0100 | [A run records the values of its steps when asked](0100-a-run-records-the-values-of-its-steps-when-asked.md) | Accepted (widened 2026-12-24) |
| 0101 | [Unobtrusive activities on the kernel: one class per activity, one registration contract, module-owned waits](0101-unobtrusive-activities-on-the-kernel.md) | Proposed |
| 0102 | [The engine uses standard EF persistence behind one storage contract](0102-the-engine-uses-standard-ef-persistence-behind-one-storage-contract.md) | Accepted |
| 0103 | [Modules use vertical slices and the engine uses ports and adapters](0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md) | Accepted |
| 0104 | [The constitution states the activity catalog and draft rules the code follows](0104-the-constitution-states-the-activity-catalog-and-draft-rules-the-code-follows.md) | Accepted |
| 0105 | [Actor Foundation is independent of the Workflow Engine](0105-actor-foundation-is-independent-of-the-workflow-engine.md) | Accepted |
| 0106 | [Backend capabilities work without an HTTP host](0106-backend-capabilities-work-without-an-http-host.md) | Accepted |
| 0107 | [An activity version fixes its contract, not its wording](0107-an-activity-version-fixes-its-contract-not-its-wording.md) | Accepted |
| 0108 | [Record feature decisions and evidence on the issue](0108-record-feature-decisions-and-evidence-on-the-issue.md) | Accepted |
