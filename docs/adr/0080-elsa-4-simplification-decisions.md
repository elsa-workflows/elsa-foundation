---
status: accepted
date: 2026-10-10
decision_context: Whole-product quality review of 2026-10-10 (code quality, architecture, public API, domain language, runtime persistence, structure, tests, docs, process); decided by Sipke Schoorstra.
---

# Elsa 4 simplification decisions

Status: accepted (owner decisions 2026-10-10). Sipke Schoorstra decided every topic below after a whole-product
review. This ADR records those decisions; it does not reopen them. The program that delivers them cites them by
number (for example "ADR 0080 D3").

> [Proposed amendment in ADR 0106](0106-backend-capabilities-work-without-an-http-host.md). The accepted decision remains in force until the amendment is agreed and lands.

## Context

Elsa 4 is an unreleased preview. The review measured where its complexity budget goes:

- **Runtime persistence.** Under the default `Immediate` checkpoint mode a four-activity HTTP workflow costs 635 EF
  commands and 22 checkpoints (`docs/reports/runtime-db-access/delivery-response.md`, Q1). Each leaf activity
  passes through about six queued hops and about five checkpoint commits. `Coalesced` exists but is host-wide,
  off by default, and still commits once per CLR activity that is not marked `ReplaySafe`. `CommitStrategyType`
  on `WorkflowStrategyOptions` is declared and never read.
- **Public surface.** About 4,855 public types in `src/essentials`, 84% of all types there (`tools/quality-metrics`). 66% of public interfaces have exactly
  one implementation. Two constitution rules produce this: framework §2.23.3 makes every logic-bearing
  implementation `public sealed`, and framework §2.5 requires every collaborator to be registered and consumed
  through an interface.
- **Developer experience.** No `AddElsa()` entry point; the Workbench `Program.cs` is 497 lines. A waiting
  activity needs about 18 concepts, a composite activity about 25. No guide for writing a first activity.
- **Language.** 202 glossary terms. Internal jargon leaks into public type names (Stimulus, Attention,
  Contributor, Pump, Burst, Incarnation, Passivation, Upcaster, Withheld, Stamp). Retired terms (Capability,
  Envelope) remain in 45 public types.
- **Structure.** 141 production projects, 30 of them under 300 LOC. About 157k LOC of EF migrations. Two version
  lines and about 700 lines of versioning MSBuild before any release. 26 `[Obsolete]` members guard
  compatibility with releases that never shipped.
- **Tests.** About 11.2k test methods and 407k LOC, excluding generated migrations. Framework §2.23.1 requires a registration test per feature and
  §2.23.2 requires every branch covered. An estimated 12–18% of test LOC is low value, including about 98 files
  that assert on markdown or source text. §2.21.1 and §2.23.4 make every test deletion an architect decision,
  which freezes simplification.
- **Process.** About 42% of tracked bytes in `docs`, `specs`, `src` and `tests` are meta (specs, docs, reports). About 4,500 spec/FR/ADR citations sit in
  code comments. 15 program goals were active against a cap of 2.

## Decisions

### D0 — Focus

**Owner amendment, 4 December 2026:** [multi-tenancy #4131](../program-goals/multi-tenancy.md) and
[fixed-tenant embedding #4132](../program-goals/embedding.md) are active programs, authorized on 11 November
2026 and confirmed as GA requirements in the owner's December 3 decisions for
[multi-tenancy](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7362914883) and
[embedding](https://github.com/elsa-workflows/elsa-foundation/issues/4132#issuecomment-7379245975).
The [four design answers](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7423741697)
and [integrated handoff](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7424819207)
record their agreed direction and dependencies. Sipke is the architectural decision owner for this track;
the usual design, review, CI and branch protection requirements remain.

Sequencing: run beside the active programs, preserve consolidation's priority one and coordinate shared
implementation with existing owners. Bring tenant-aware identity, request resolution and store isolation
forward alongside parity #2771; qualify the default kernel #4229 on SQLite, PostgreSQL, SQL Server and MySQL,
using #6252 for SQLite/PostgreSQL receipt mapping and #6253 for SQL Server/MySQL qualification. Embedding
consumes the same fixed-tenant scope and authorization contracts and simplification program #2559's single
`AddElsa` entry point #2570. The two programs
reuse the existing draft ADR #4156 and embedding design #4157, and coordinate package composition through
the existing GA composition work #5800. The earlier #2892 execution program was superseded by #4229.
This amendment authorizes only the recorded GA scope; detailed design and implementation remain subject to
their respective owning records and acceptance gates. No other program changes status, and no releases,
deployments or production credentials are authorized here.

**Owner amendment, 17 November 2026:** the [clean-slate execution kernel #4229](../program-goals/clean-slate-kernel.md)
is an active program, under the owner's goal of 12 November 2026 and his instruction of 17 November to record it now,
with the proposal. Its scope is the goal's: build the kernel, prove it in the prototype, get the design approved
([ADR 0099](0099-clean-slate-execution-kernel.md), proposed), ship release 1 on it, switch Elsa's default and delete the
old core, in small PRs. Product code waits for design approval at gate 2. It runs beside the active programs. It reactivates no parked work. [Unified Execution #2892](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/unified-execution.md)
was closed on 14 November, superseded by the kernel. Azure or multi-machine spend,
releases, deployments and production credentials are outside it without the owner's approval.

**Owner amendment, 9 November 2026 (triage review):** the owner recorded eight end-to-end delivery
authorizations that were given in issue comments between 4 and 6 November and had not reached this ADR or the
[registry](../program-goals/README.md): [external authentication and OIDC #3579](https://github.com/elsa-workflows/elsa-foundation/issues/3579#issuecomment-6627537005)
(4 November, under parity Program #2771), [standalone triggers #3582](https://github.com/elsa-workflows/elsa-foundation/issues/3582#issuecomment-6671646417),
[durable messaging #3583](https://github.com/elsa-workflows/elsa-foundation/issues/3583#issuecomment-6671359620),
[standalone background jobs #3586](https://github.com/elsa-workflows/elsa-foundation/issues/3586#issuecomment-6671631992)
with its [scoped `Elsa.Jobs` domain adoption](https://github.com/elsa-workflows/elsa-foundation/issues/3586#issuecomment-6672110215),
[workflow releases and promotion #3590](https://github.com/elsa-workflows/elsa-foundation/issues/3590#issuecomment-6671598586),
[optional bpmn-js editor #3597](https://github.com/elsa-workflows/elsa-foundation/issues/3597#issuecomment-6671704533)
(all 5 November), [AI-authored dashboards #3604](https://github.com/elsa-workflows/elsa-foundation/issues/3604#issuecomment-6672688295)
(6 November) and [Timeline workspace #3849](https://github.com/elsa-workflows/elsa-foundation/issues/3849) (5 November).
Each covers research, necessary design and specification, scoped implementation, verification, review/merge
under current rules and resulting-main qualification, as its comment states; none reactivates other parked work,
and none includes releases, deployments or production credentials. Sequencing: they run beside the active
programs with consolidation keeping priority one, one implementation leaf each, and their whole-feature draft PRs
are resubmitted as reviewable slices of roughly three thousand lines. The same review confirmed that
[Elsa Agents #3519](../program-goals/elsa-agents.md) is paused since 6 November and that
[Native Compensation #3035](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/native-compensation.md) is delivered. Regression testing #3901
holds no owner authorization and stays in the backlog. The registry row is the record of an active program; an
authorization that exists only in a comment is recorded here within the week.

**Owner amendment, 6 November 2026:** [Entity-aware integrations #3608](../program-goals/entity-aware-integrations.md)
is authorized for research, necessary product/architecture design and specification, scoped implementation,
verification, applicable review/merge and resulting-main qualification. The [owner receipt](https://github.com/elsa-workflows/elsa-foundation/issues/3608#issuecomment-6671902429)
supersedes its intake-only delivery state. Entity-aware integrations come first, with external applications
retaining record authority. The owner selected service connections first and, after the bounded assessment,
the optional business-record backend as an explicit [follow-on #3916](https://github.com/elsa-workflows/elsa-foundation/issues/3916).
The current production scope is external entity-aware integration; no record store is claimed. Domain
applications remain separate compositions. Follow the [staged critical path](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/entity-aware-integrations.md):
assessment/source proof and applicable design/spec agreement precede production implementation. Run beside
active programs, preserve consolidation's priority one, coordinate shared ownership and keep one active
implementation leaf. This authorization reactivates no unrelated paused/parked work and approves no unresolved
architecture. Production/shared-system deployment, production credentials, package release, mandatory CRM,
wholesale mirroring, arbitrary database access and an unbounded application platform are outside scope.

**Owner amendment, 5 November 2026:** [Activity Data Selection #3882](../program-goals/activity-data-selection.md)
is authorized for scoped program establishment, a bounded real-Studio customer proof, reviewed production
contracts/specification and delivery through the normal implementation and acceptance gates. After reviewing
the research, interaction direction and [delivery plan](https://github.com/elsa-workflows/elsa-foundation/blob/78ada525487368fbbedbf25f1e3fa4016330ea29/docs/plans/activity-data-selection.md), the owner instructed:
"Proceed as proposed". Authors select available whole outputs or nested fields at eligible consuming inputs,
with readable references and optional explicit expression composition, without intermediate variable ceremony.
Sequencing: M0 establishment #3883, M1 Flowchart/Sequence proof #3884, M2 reviewed contracts/specification #3885,
then small picker/binding, expression/editing and integrated qualification slices. Reuse feature #3094 and
preserve its compensation relationship and independently deliverable whole-output scope; #2310 retains text
expression-authoring ownership. Run beside active programs, preserve consolidation's priority one, coordinate
shared studio/runtime paths and reactivate no unrelated work. Keep one integration lane; parallel workers use
separate leaves/worktrees only after their shared contracts are committed. Basic data selection is language-neutral;
authorized test-run examples follow the metadata-first core journey as a separately scheduled increment.
Accepted ADR 0045 causal semantics remain; this does not settle draft activity-reference/coercion proposals or
approve unresolved architecture. Establishment and the research proof are not product acceptance. Releases,
deployment, credentials, provider purchases and publisher activation are excluded. The remaining decisions apply.

**Owner amendment, 4 November 2026:** [Elsa 4 StateMachine #3815](../program-goals/state-machine.md)
is authorized for interactive design, program establishment and delivery once the applicable design/spec
agreement gates allow it. The owner explicitly selected both hierarchical states and parallel regions for
the first release, delivered hierarchy first, with root/nested composition and integrated Studio authoring
and inspection. [The program's owner decision register](https://github.com/elsa-workflows/elsa-foundation/issues/3815#accepted-owner-decisions-4-november-2026)
records the accepted direction separately from unresolved semantics and architectural placement.
Sequencing: run beside the active programs, preserve Foundation/Studio consolidation's priority one,
coordinate shared runtime/Studio paths and keep one active implementation leaf. M0 design agreement precedes
production implementation; establishment is not specification approval or product acceptance. This scoped
revisit supersedes ADR 0085 D10's StateMachine deferral only; it reactivates no other parity or parked work.
Saga/compensation semantics remain with their existing program; releases and deployments are not included.

**Owner continuation, 1 November 2026:** the already active [Runtime Efficiency #2531](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/runtime-efficiency.md)
collects the remaining improvements from the native performance assessment and PR #3545, and is authorized for
end-to-end delivery by the [owner instruction recorded on the program](https://github.com/elsa-workflows/elsa-foundation/issues/2531#issuecomment-6554699791).
Reuse this program and its matching leaves, reconcile older outstanding acceptance and deliver the M0–M5
continuation. It runs beside the active programs, with one implementation leaf at a time; model/hosting feature
delivery stays with Unified Execution #2892. Bounded owner-requested performance qualification is included;
wall-clock CI gates, the low-priority proposed commit journal, releases and production deployments are not added.

Two programs stay active: **Elsa 4 Simplification** (this ADR) and **Runtime Efficiency**, which merges the
Runtime Database Access and Runtime Throughput goals. Every other program, including all delivery programs, is
parked for six weeks from this ADR's date and reviewed at the end of that window. Goals whose remaining work
already belongs to one of the two active programs are folded into it instead of parked (Code Reality And Test
Maturity and Architecture Review Remediation fold into Elsa 4 Simplification).

**Owner amendment, 11 October 2026:** [Foundation/Studio consolidation #2501](https://github.com/elsa-workflows/elsa-foundation/issues/2501#issuecomment-6111314461)
is the first priority now, without waiting until 21 November or for whole peer programs to finish.
[Website and documentation #2495](https://github.com/elsa-workflows/elsa-foundation/issues/2495#issuecomment-6111314757)
is reactivated in parallel, with Elsa 4 source in Foundation at `website/docs/` and native GitBook sync.
These are named exceptions to D0's parking and the two-program cap; the remaining decisions in this ADR
continue to apply. The consolidation target is `essentials/` (src/tests/apps),
`Extensions/<capability>/` (src/optional studio/tests) and `studio/` (shell/shared UI/tests/tooling),
with shared docs/tools/workflows at the root. This direction does not rename package or API identities.
The [11 October preservation checkpoint](https://github.com/elsa-workflows/elsa-foundation/issues/2510#issuecomment-6113334884)
admits isolated source moves, imports and consolidation validation against captured copies under #2510.
Fresh source capture and live cutover require delta reconciliation and renewed coordination. No global
freeze, cleanup or publisher activation is enacted by this amendment.

**Owner amendment, 14 October 2026:** the [BPMN Engine](../program-goals/bpmn-engine.md) program is reactivated
now instead of on 21 November. It is a named exception to D0's parking and the two-program cap, like the
11 October exceptions. Its first units are moving Elsa 4's BPMN runtime onto the `Bpmn.Semantics` package
([#2735](https://github.com/elsa-workflows/elsa-foundation/issues/2735), finishing ADR 0063) and refusing BPMN
models whose meaning changed on import ([#2736](https://github.com/elsa-workflows/elsa-foundation/issues/2736)).
The remaining decisions in this ADR apply to that work as to any other, including D3's public-surface rules
and D7's human merge for runtime and persistence PRs.

**Owner amendment, 15 October 2026:** the [Elsa 3.8/3.9 Parity](../program-goals/elsa3-parity.md) program
(#2771) is created as a named exception to D0's parking and the two-program cap, like the 11 and 14 October
exceptions, by [owner decision on valence-works/strategy#8](https://github.com/valence-works/strategy/issues/8#issuecomment-6183509892)
(maintainers only). Its decisions are recorded in [ADR 0085](0085-elsa-3-parity-identity-administration-and-scope.md);
its first units are Phase 1, users and roles. The remaining decisions in this ADR apply to that work as to any other.

**Owner amendment, 18 October 2026:** [Unified Execution #2892](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/unified-execution.md)
is authorized for end-to-end implementation as a named exception to D0's parking and two-program cap.
The [approved continuation](https://github.com/elsa-workflows/elsa-foundation/issues/2892#issuecomment-6249319967)
and [BPMN authority amendment](https://github.com/elsa-workflows/elsa-foundation/issues/2892#issuecomment-6249325156)
record the scope: native/BPMN lifecycle integration, extensible hosting, ETL, agent collaboration and shared tooling,
including necessary BPMN-library changes and releases. Reuse the existing #2892 hierarchy and #2735 adoption work;
keep one active implementation leaf and do not reactivate unrelated parked objectives. The remaining decisions
in this ADR continue to apply within the current owner-authorized scope.

**Owner amendment, 19 October 2026:** [Native Compensation and Saga Recovery #3035](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/native-compensation.md)
is authorized for program establishment and planning as a named exception to D0's parking and two-program cap.
The owner approved the proposed program with "This sounds great. Let's proceed and create a program."
Its [PRD #3036](https://github.com/elsa-workflows/elsa-foundation/issues/3036) includes native compensation and
integrated Elsa Studio visual authoring and recovery inspection from the first durable slice. BPMN is semantic
inspiration only, with no implementation reuse, shared compensation abstraction or dependency. Elsa 3
implementation follows separately. This amendment authorizes the program records and prepared design work;
the establishment task does not authorize production implementation, releases, deployment or reactivation of
other parked programs. The remaining decisions in this ADR continue to apply.

**Owner amendment, 19 October 2026 (later that day): the two-program cap is replaced.** Five named exceptions
in nine days show that the cap no longer describes how programs are approved. The owner retired it instead of
adding another exception. From this amendment on:

- The active programs are exactly the rows of the Active table in the
  [program-goal registry](../program-goals/README.md#registry). There is no numeric cap.
- A program becomes active only through an owner amendment to this section that names it and states its
  sequencing against the active programs: what it waits on, what it displaces, or why it can run beside them.
- Parking of every unlisted program and the 2026-11-21 parked-work review remain. The cap of 20
  `ready-for-agent` issues remains.

The same amendment widens #3035 from establishment to **end-to-end delivery of its M0–M5 milestones** ("Yes
clean it up, then deliver the program end to end"). Sequencing: it runs beside #2892 and consumes existing
runtime contracts instead of waiting on #2892; see
[its relationship to other programs](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/native-compensation.md#relationship-to-other-programs).
Releases and deployment are not included. Merging follows D7 as amended on 15 October: the Code Review app
merges once a review round leaves nothing actionable and CI is green, runtime and persistence PRs included.
The separate Elsa 3 compensation program (elsa-workflows/elsa-core#8884) is paused until the Elsa 4 design
packet #3043 is reviewed.

**Owner amendment, 3 November 2026:** [Named Embedded Blocks #3610](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/named-embedded-blocks.md)
is authorized for end-to-end delivery. After approving the Block name, bounded native extraction,
BPMN extraction, safe promotion analysis and review → publish → replace lifecycle, the owner instructed:
“Update the plan to include that durable breakdown, then go ahead and deliver the program end to end
as your stated goal.” The program uses a native Program/Epic/Feature/Task hierarchy and
[Project 67](https://github.com/orgs/elsa-workflows/projects/67), with one implementation leaf at a time.
Sequencing: establish the durable plan and prove a composed-host prototype, then deliver equivalent
authoring, BPMN extraction, reusable promotion and integrated qualification. Run beside active programs,
displace none, preserve consolidation's priority one, coordinate shared studio/runtime paths and
reactivate no parked backlog. Reuse existing activity-owned composite semantics; this is not a new
execution-model program. The authorization includes scoped implementation, normal PR/review/merge
delivery and resulting-main verification; releases and deployment are excluded. Establishment or
prototype completion does not complete the product. Remaining decisions in this ADR still apply.

**Owner amendment, 23 October 2026:** [Studio Expression Developer Experience #2310](../program-goals/studio-expression-developer-experience.md)
is active again, by the owner's decision of 23 October to salvage its plan and start the program. Sequencing: the
first two units are the program records (#2367) and the expression-tooling permission-hash fix ported from #2373,
which runs as its own small PR on `main`. Milestones 2 and 3 (#2378 and #2380) are rebuilt only after the
[#3204](https://github.com/elsa-workflows/elsa-foundation/issues/3204) ADR settles how scripts read variables
(declared parameters or ambient variables, and the future of `get<Name>()`). That decision is now
[ADR 0089](0089-scripts-read-variables-by-name-and-publish-pins-them-as-declared-parameters.md), so the rebuild waits
for ADR 0089 to be accepted. The program runs beside the
other active programs, displaces none of them, and reactivates no other parked work. Releases and deployment
are not included. The remaining decisions in this ADR apply to this work as to any other.

**Owner amendment, 25 October 2026:** [Studio Hosting and Package Reuse #3340](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/studio-hosting-package-reuse.md)
is authorized as an active program. The owner instructed: "Run it alongside the other active programs. Go ahead
and create the Program, issue hierarchy and dedicated Kanban Project board on GitHub." Sequencing: run beside
the active programs, displace none, and coordinate changes to shared Studio paths with their current owners.
The program consolidates reusable Studio hosting into NuGet-consumable capabilities, reuses qualified existing
CShells/Nuplane and Elsa contracts, and proves independent package consumption. It does not reactivate the parked
Runtime Composition & Configuration or Modular Hosting Upstream Delivery backlogs. Establishment creates the
planning records and board; package implementation proceeds through scoped, claimed and triaged issues, with one
implementation leaf at a time. Later in the same session the owner set the goal to "deliver this board end to end",
authorizing implementation and integrated qualification of this named program's M0–M3 outcomes, including reviewed
PR delivery and verification on resulting main and candidate packages. This supersedes the establishment-only
session boundary; the sequencing and parked-work boundaries above remain. Releases, deployments and publisher
activation are not included. The remaining decisions in this ADR apply.

**Owner amendment, 27 October 2026:** [Unified Workflow Authoring and Execution #3392](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/unified-workflow-workspace.md)
is authorized as an active program. The owner approved the investigated single-workspace concept,
instructed planning and implementation, and requested a durable program with epics, features and tasks
where useful, without unnecessary overhead or SpecKit unless needed. Sequencing: attach existing draft
Test Runs to the editor, share exact activity inspection, integrate following and existing wait/stop
commands, then add evidence-supported motion and qualify the complete experience. Run beside the active
programs, displace none, coordinate shared Studio paths and reactivate no parked backlog. Feature issues
own acceptance criteria and task checklists; this program uses that lightweight plan instead of a
SpecKit artifact tree. Consequential new runtime observation contracts still require an explicit design
decision. Execution ownership, persistence policy, model semantics, capture policy and authorization are
preserved. Releases, deployments and publisher activation are not included. The remaining decisions apply.

**Owner amendment, 29 October 2026:** [Weaver across Studio #3428](../program-goals/weaver-across-studio.md)
is authorized as an active program. After source analysis and the M0–M5 proposal, the owner instructed:
"Approved. Additionally, create a Project with a Kanban board view to track WIP." The program establishes
module-owned context, tools, guidance, review UI and supported effects across current Studio contexts,
with an independent future-module extension requiring no changes to Weaver core, the Studio host or
provider adapters. Sequencing: M0 baseline and activation, M1 candidate contract plus independent module
witness before contract freeze, M2 shared lifecycle, M3 workflow and M4 current-module journeys, then
M5 integrated qualification. Run beside the active programs, displace none, coordinate shared Studio
paths with their owners and reactivate no parked backlog. Runtime agent composition remains under
#2892; reuse the delivered Hosting #3340 and Unified Workspace #3392 seams. The native issue hierarchy
and [Project #65](https://github.com/orgs/elsa-workflows/projects/65/views/1) track the approved roadmap,
with one implementation leaf at a time. Establishment does not constitute product delivery; scoped
issues retain normal triage, contract decisions and review gates. Releases, deployments, provider
purchases and publisher activation are not included. The remaining decisions apply.

**Owner continuation, 29 October 2026:** the owner authorizes autonomous end-to-end delivery of
Weaver across Studio's full M0–M5 roadmap, including implementation, tests, documentation, scoped PRs,
review, merges through the authorized repository process and verification on resulting main. The
[delivery authorization on #3428](https://github.com/elsa-workflows/elsa-foundation/issues/3428#issuecomment-6509190533)
supersedes the establishment-only session boundary. Within this Program, the agent may triage,
refine and promote sufficiently clear issues, respecting dependencies, existing claims and the
repository readiness cap. Keep one implementation leaf active with one integration/review lane;
independent subagents may support investigation and review. Routine decisions and milestone
transitions proceed without renewed permission. The module ownership, independent-package witness
before contract freeze, sequencing and existing scope/credential/release boundaries remain.

**Owner amendment, 31 October 2026:** [Workflow Library Organization #3499](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/workflow-library-organization.md)
is authorized for program establishment and end-to-end delivery. After the folders/tags/saved-views proposal,
the owner instructed: "Turn this into a Program, then deliver it end to end. Use a separate work tree."
Sequencing: establish the reviewed requirements, restore folders and bounded browsing in the current EF host,
deliver classification and private/shared views with Studio journeys, then qualify providers, packages and the
normal composed host through review, required CI and resulting main. Run beside the active programs, displace
none, preserve consolidation's first priority and coordinate shared Studio paths. This activates only the
organization scope adopted from historical #790 and parked #792; other parked objectives remain parked.
Timing benchmarks remain retired; deterministic bounded query work is the scale gate under D2. Releases and
production deployment are not included. The remaining decisions in this ADR apply.

**Owner amendment, 31 October 2026:** [Elsa Agents #3519](../program-goals/elsa-agents.md)
is authorized for program establishment and end-to-end delivery. The owner selected reusable specialists
with explicit inputs/outputs and optional conversation continuity, Microsoft Agent Framework reuse and
Foundry-inspired authoring, then instructed: "make a complete end to end plan, including research spikes,
designs, architecture and implementation, then turn that into a Program, then deliver that end to end".
Sequencing: M0 executable research, M1 reviewed product/architecture design, M2 catalog/publication,
M3 specialist execution, M4 native/BPMN integration, M5 studio/evaluations, M6 tools/knowledge/bounded teams,
then M7 integrated qualification. Run beside the active programs, displace none, preserve consolidation's
first priority and reactivate no parked backlog. Existing #2892/#2912 retains production collaboration
and recovery ownership; consume or deliver shared work through that owning hierarchy and its claims.
Weaver #3428 retains Studio-assistant ownership and its provider defaults. One active implementation leaf
for this Program; routine decisions, milestone transitions, tests, documentation, scoped PRs, authorized
review/merge and resulting-main qualification proceed under this instruction. Releases, deployments,
provider purchases and publisher activation are not included. The remaining decisions apply.

**Owner amendment, 2 November 2026:** [User Tasks #3688](https://github.com/elsa-workflows/elsa-foundation/blob/4efe0661c6b85501f6f714c310576dcdca0a5eb6/docs/program-goals/user-tasks.md)
is authorized for establishment, design, planning and end-to-end delivery of feature #3577. The owner
instructed: “Design and plan the delivery of https://github.com/elsa-workflows/elsa-foundation/issues/3577.
Create a Program issue for a durable plan, then deliver the program end to end”. Sequence research and
reviewed design before durable lifecycle/recovery, workflow/forms/API integration, Studio and integrated
qualification, review/merge and resulting-main acceptance. Run beside active programs, displace none,
preserve Foundation/Studio consolidation as priority one and coordinate shared runtime/Studio paths.
This activates only the User Tasks scope linked from parity #2771, not its remaining phases or any parked
backlog. Routine decisions, milestone transitions, tests, docs and scoped PRs proceed under this authority;
release and production deployment remain separate.

### D1 — Risk-based testing

- Test observable behaviour at the cheapest level that proves it; unit-test logic that carries real risk.
- One generated composition test proves that every feature's registrations resolve in a built shell. It replaces
  the per-feature registration tests.
- No coverage quota. Branch coverage is a reviewer's judgement, not a gate.
- Tests MUST NOT assert on markdown, documentation or source text. Mechanical rules are enforced by analyzers or
  architecture tests over compiled code.
- A refactor may rewrite or delete a test when the code it covers was removed, or when the behaviour is still
  proven elsewhere. The PR states which. No separate architect approval is needed.

Framework §2.21.1, §2.23.1, §2.23.2 and §2.23.4 are amended accordingly.

### D2 — Persistence modes, Balanced by default

The runtime offers three persistence modes, settable per host and per workflow (the workflow wins) and shown in
Studio:

| Mode | Commits | After a crash |
|---|---|---|
| `Durable` | After every activity | Resumes at the last completed activity |
| `Balanced` (default) | On suspend, fault, completion, end of burst, and every N activities | Activities since the last commit run again (at-least-once) |
| `Ephemeral` | On fault, and once the run starts a background activity or a child, sends or waits for an event, or waits longer than a short time (ADR 0099 section 6) | A run without a commit is lost; it is not started again |

`Immediate`/`Coalesced` and `CommitStrategyType` are removed. Suspend, bookmark and fault checkpoints are flushed
in every mode (ADR 0032). The completion checkpoint is flushed in every mode, with one exception: under `Ephemeral`,
a run that completes without ever having been persisted writes no record at all. A run that already has a record
always gets its completion flushed, so no stored run is left looking suspended.

ADR 0073 D7 is amended: **deterministic** budgets on EF command counts per reference workflow are correctness
gates, not performance measurement, and run in CI. Wall-clock timing stays retired. The Runtime Throughput
constraint against a default cadence flip is lifted.

**Owner amendment, 12 October 2026:** three decisions taken while delivering D2
([#2585](https://github.com/elsa-workflows/elsa-foundation/issues/2585)). `Durable` commits once per activity, not
once per checkpoint: the checkpoints an activity produces are committed together, so the table's "after every
activity" holds and the per-checkpoint drain is gone. `Ephemeral` keeps the attempt-claim commit before an activity
that is not ReplaySafe (ADR 0032). The target of under 40 EF commands for ten WriteLine activities under `Balanced`
moved to epic [#2564](https://github.com/elsa-workflows/elsa-foundation/issues/2564); the budgets in CI hold the
measured counts. Not a decision, but a description of the result: as implemented, `Ephemeral` commits at more points
than the table's row lists. Besides a suspension, a fault and completion, it commits a cancellation, a recorded or
resolved incident and an alteration (as every mode does), that attempt claim before an activity that is not ReplaySafe,
a child workflow dispatch, and the end of a pass that does not complete the run.
"No trace" therefore applies only to a run that completes in one pass with none of those earlier commits: all its
activities are ReplaySafe, it dispatches no child, and it is not cancelled, altered or given an incident.

### D3 — Internal by default

- Implementations are `internal sealed`. Tests reach them through `InternalsVisibleTo` to their own domain's
  test assemblies. Framework §2.23.3 is amended.
- Public types are: contracts users implement or call, models crossing a package boundary, activities, feature
  classes, options and entry points.
- Whether a type is public depends on what it means to someone building on Elsa: a host author, an activity author, a
  module author or a persistence-provider author. The categories above are the
  parts of a package those people work with. Two arguments do not count: "another project in the solution uses it,
  so it stays public", and "nothing outside its project uses it, so it goes internal".
- When a sibling Elsa production project needs a type, the sibling test decides: would a third party writing the
  same kind of package need it too? If yes, the type is an extension point and is public. If no, it stays internal
  and the owning project grants `InternalsVisibleTo` to that sibling, within the same domain only (a domain is the path key
  framework §2.23.3 defines, not a #2591 delivery batch). A need from a project in another domain means the type is an extension point or is in the wrong place; it never gets a
  cross-domain grant.
- Introduce an interface for a meaningful substitution, an explicit integration or extension
  contract, a demonstrated testing boundary or protected application-service dispatch
  ([ADR 0106](0106-backend-capabilities-work-without-an-http-host.md)). For protected services
  require the declared operations, generated decorator and diagnostics. A partial declaration
  alone is insufficient. Neither an interface per class nor two implementations are required.
- PublicApiAnalyzers runs on every packable project; a change to the public surface is a reviewed diff.

**Owner amendment, 14 October 2026:** decisions taken while delivering D3
([#2591](https://github.com/elsa-workflows/elsa-foundation/issues/2591#issuecomment-6163682967)). There is no numeric
target. The original "fewer than 1,500 public types" is withdrawn: the public-type count stays a reported metric
(`tools/quality-metrics`), never a goal. The rule above on what makes a type public, and the sibling test, were added
by the same decision. Framework §2.23.3 is amended again (constitution 6.1.0): a production project may now grant
`InternalsVisibleTo` to a production project of its own domain, which 6.0.1 refused, and never to one in another
domain. #2591 tracks auditing domains 1 and 2, already realigned, again under this rule. The same change brought two older
lines up to date: D3's first bullet now names the domain's test assemblies, as framework 6.0.1 decided on 13 October,
and the Consequences no longer say Elsa 3 users lose "stimulus", which the owner kept the same day.

### D4 — Pre-GA cleanup

- Delete every `[Obsolete]` member and v1-compatibility surface now.
- One version line until GA; Line A (ADR 0067) and its MSBuild machinery are retired. Elsa constitution §E5's
  two-line gate is suspended until GA (Elsa constitution 5.0.0).
- EF migrations are squashed to one initial migration per context, once, in an announced freeze window just
  before the release candidate. Preview databases are recreated at that point.
- After GA the normal deprecation policy applies.

### D5 — Plain language, renamed now

Jargon in public and internal type names is renamed before GA, one term per batch in a freeze window, paired
with each domain's D3 internalization so no type is renamed twice. Old names are banned by an analyzer. The suffix rules in framework §2.6.1 and Elsa §E6 R4 follow the rename:
`…Extension` replaces `…Contributor`, domain by domain; both suffixes are accepted until the rename completes.

| Today | Becomes |
|---|---|
| Stimulus | Stimulus (kept; see the owner amendment below) |
| Contributor (`I*Contributor`) | Extension (`I*Extension`) |
| Attention | Alert |
| Pump | Worker |
| Burst | ExecutionPass |
| Incarnation | ProcessRunId |
| Passivation | Unload |
| Upcaster | SchemaMigrator |
| Withheld | Redacted |
| Stamp | SchemaVersion |
| Capability, Envelope (retired) | Feature / Module, or the domain word that fits |

Use concrete operation names in type names and search results. `RotateSecretEndpoint` and
`RotateSecretRequest` remain distinct outside their namespace. Use `Store` for persistence and
distinguish record storage from payload storage. A capability describes cohesive code within a
module. Use the actual domain word in names and retain `Feature` for activation and `Module`
for the owning unit. This does not reintroduce the retired package or type labels.

The glossary splits into a user glossary of about 40 terms and a contributor glossary. Process vocabulary (work
unit, ratification, phase-owned) does not appear in product docs or type names.

**Owner amendment, 13 October 2026:** decisions taken while delivering D3 and D5
([#2591](https://github.com/elsa-workflows/elsa-foundation/issues/2591)). The old names are banned by a real Roslyn
analyzer, not an architecture test. Every production project references it, and the lock-file churn that brings is
accepted. A term is banned domain by domain, as each domain is realigned, not across the repository at once. Not a
decision, but a description of the result: the analyzer is `Elsa.Architecture.Analyzers`, kept in `essentials/build/`
outside the module roots because it is build tooling, not a domain. It reports a retired term in a type name, public or
internal (`ELSANAME001`), and in a namespace (`ELSANAME002`), naming the replacement, and a term list it cannot parse
is itself an error (`ELSANAME003`). A domain activates its terms with a section for its folder in the root
`.editorconfig` (key `elsa_naming.retired_terms`, for example `Pump|Pumps=Worker`). The analyzer reference is
analyzer-only, which NuGet leaves out of the consumers' restore graphs, so no existing lock file changed.

**Owner amendment, 13 October 2026 (later the same day):** two adjustments from a BPMN review
([#2591](https://github.com/elsa-workflows/elsa-foundation/issues/2591#issuecomment-6147212044)).

- Stimulus is not renamed. Signal collides with BPMN's Signal, the broadcast throw and catch event, which Elsa's BPMN
  engine exposes in the API and in Studio next to the runtime concept. Trigger is taken too: Elsa uses it for start
  triggers. "Stimulus" stays and is not a retired term.
- `extensions/Bpmn/src` is left out of the Activities domain's D3 and D5 work. ADR 0063 is being finished:
  Elsa 4's BPMN token engine is replaced by the `Bpmn.Semantics` package, which Elsa 3 already ships on (3.9.0).
  The BPMN program is parked until 21 November 2026, and whatever survives the switch is made internal and renamed then.

### D6 — Meta diet

- `docs/reports` and closed specs move to an archive outside `main`. Only live reports stay.
- Code comments do not cite specs, FRs or ADRs; traceability lives in commits and PRs.
- The two constitutions are compacted to enforceable gates, under 400 lines in total. `AGENTS.md` stays under 120
  lines.
- ADR and spec numbering collisions are fixed; finished specs are marked as such.
- Findings go into issues, not new report files.

### D7 — Recurring review and fix routines

- A **reviewer** routine runs twice a week. Each run applies one rotating lens (performance, API, naming,
  simplification, tests, docs, structure) and files at most three issues, labelled `needs-triage`,
  `auto-review`, `kind:*` and `size:*`, after checking for duplicates. It skips filing while 15 or more
  `auto-review` issues wait for triage.
- A **fixer** routine runs on weekdays. It takes one ready issue, claims it, and opens one PR, keeping at most
  three open.
- Auto-merge applies from day one to `size:S` PRs of kind simplify, docs or tests, through the
  `elsa-auto-review-merge` gate on a fully green CI. Runtime and persistence code and public renames always get a
  human merge. One reverted auto-merge pauses auto-merge until a maintainer re-enables it.
- A **UX QA** routine runs twice a week. It builds the Workbench and Studio from `main`, walks the golden path,
  and explores one rotating area through one user lens in a real browser. It files at most three defects and two
  proposals, labelled `auto-qa`. A defect that a second agent reproduced and whose fix needs no
  design choice goes straight to `ready-for-agent`. Proposals to simplify, replace or remove UI stay
  `needs-triage`. Every run appends what worked and what it filed to the `ux-qa-ledger` issue. The fixer routine
  takes the `ready-for-agent` ones, Studio's included, and their PRs always get a human merge.
- A **product scout** routine runs weekly. It mines feature requests, discussions and workarounds in
  elsa-core, elsa-studio and elsa-foundation, the UX QA ledger, deferred specs and Elsa 3 parity gaps, using other
  engines' public docs only as prior art. It files at most two evidence-backed proposals, labelled
  `needs-triage` and `auto-product` and never `ready-for-agent`. Deciding what gets built stays a maintainer
  decision. Each run records its candidates and near misses on the `product-scout-ledger` issue.
- Program metrics (public types, projects, test LOC, EF commands per reference workflow, glossary size,
  `[Obsolete]` count, code citations) are reported weekly. The public-type count is reported, not targeted (D3), so it does not count toward the pause trigger below.
  If fewer than half of the filed issues are promoted after four weeks, or the metrics do not move, the routines are
  paused and their prompts revised.

**Owner amendment, 15 October 2026:** merging under D7 follows the review loop of the org-wide
[Issue Bus Lite][org-agents-review] protocol, by
[owner decision quoted on #2766](https://github.com/elsa-workflows/elsa-foundation/pull/2766#issuecomment-6183395119)
and recorded for the org in [elsa-workflows/.github#6](https://github.com/elsa-workflows/.github/pull/6). The Code
Review app (`elsa-workflows-review-bot[bot]`) merges every PR, including the runtime, persistence and public-rename
PRs and the UX QA fix PRs that D7 sent to a human merge, once a review round leaves nothing actionable and CI is
green on the exact head commit. Actionable findings are fixed in new commits and reviewed again, for at most 6
rounds; if blocking findings remain after the sixth, the PR is escalated to the maintainer with
`blocked: review loop exhausted` and `needs:decision`. D7's human-merge cases are dropped, and so is the 14 October
note's reference to D7's human merge. D7's pause after a reverted auto-merge is kept for now, pending owner confirmation (see
[this comment](https://github.com/elsa-workflows/elsa-foundation/pull/2766#issuecomment-6199163408)): while #2559
carries `auto-merge-paused`, routine PRs request no Code Review. The fixer routine never merges
its own PRs and no longer merges through `elsa-auto-review-merge`; it requests review and stops. Routine PRs carry
the `auto-fix` label, which replaces the `claude/auto-fix-*` branch prefix as the way the routine finds its own PRs
and their reverts.
D7's routines, caps and labels are otherwise unchanged.

## Consequences

- Framework constitution 4.0.1 → 5.0.0 (MAJOR: §2.5, §2.21.1 and §2.23 rules removed or redefined). Elsa
  constitution 4.2.0 → 5.0.0 (MAJOR: §E5's two-line gate suspended until GA, §E6 R4 suffix follows D5, §2.21.1
  summary updated).
- Breaking changes (renames, internalization, migration squash, mode names) are accepted because nothing has
  shipped. They become far more expensive after GA, so they come first.
- Existing tests that assert on documentation or source text are deleted, not migrated.

[org-agents-review]: https://github.com/elsa-workflows/.github/blob/main/AGENTS.md#review-and-merge-rules
