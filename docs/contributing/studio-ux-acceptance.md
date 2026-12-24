# Studio UX acceptance

A visible feature is complete when its user journey and rendered experience have been inspected on the actual composed Studio host. Unit tests, isolated browser fixtures and a green build are supporting evidence. They do not establish product acceptance.

## Before implementation

Put a short acceptance record in the issue or spec. Design for the user’s job rather than reproducing the domain schema, API endpoints, CRUD operations or feature boundaries as screens:

- **User goal:** who is using the feature, what they are trying to accomplish, their starting context and observable successful outcome.
- **Task journey:** the shortest coherent path through decisions and actions; identify the primary action, decision-critical information, what must remain visible, and which details belong behind progressive disclosure. Choose the interaction pattern from the task, not an assumed preference for tabs, wizards, cards or tables. Avoid combining unrelated tasks in one form or requiring users to understand backend relationships. Preserve technical precision and advanced controls where needed. Sketch meaningful new or redesigned interactions and seek owner review for consequential product choices under the existing process. Do not change domain contracts merely to fit a screen.
- **Reference:** an existing good screen or shared component. Use Workflow Definitions or Connections for collection structure; link [module UI guidance](../../studio/docs/module-ui.md) for the shared controls. Prefer those components over new local styling.
- **Observable states:** the normal path and the states the change introduces or can break. Consider empty/populated, no matches, validation/recovery, denied/read-only, loading, cancellation, draft/selection preservation and narrow layouts. Keep consequential actions explicit. Name exclusions with a reason; do not silently omit them.
- **Coverage:** the smallest journeys that can disprove those expectations. New create/edit flows earn persistence, cancellation/focus and keyboard checks. A small icon correction earns rendered composition and an accessible name check; it does not require every permutation of the entire app.

Acceptance criteria describe outcomes such as “Create returns to the updated list with focus restored,” rather than “the component renders.”

## Composed proof

From the repository root, after installing Studio dependencies and Playwright Chromium:

```bash
pnpm --dir studio install --frozen-lockfile
pnpm --dir studio exec playwright install chromium
python3 tools/ux-acceptance/run.py --output /tmp/studio-ux-<unique-run>
```

The output directory must be new. The runner builds Workbench and Studio from this checkout, copies their outputs into owned temporary content roots, allocates local ports, signs in using the committed development seed and calls real APIs through the UI. It changes local origin configuration, writes the reduced feature list of the runtime-only subset composition, and seeds and narrows one reader account in its owned disposable identity store; it uses only disposable stores and terminates only its child process groups. It never attaches to an existing listener. Do not point this proof at a personal or shared data store. External models are not called.

The stock journeys run in six projects (1440, 360 and 390 widths, each in light and dark). They cover grouped navigation, templates, feature filtering and settings, collections and connections, Agent authoring, and Choose data for whole activity outputs in Sequence and Flowchart. The current inventory is in `run.py`. The [classic composed runner](workbench-compatibility-tests.md#classic-composed-studio-and-decision-runtime) retains the earlier workflow Decisions, User Tasks, compensation, and executable BPMN witnesses. Supplementary journeys in `supplements.spec.ts` each run once in their own project: grouped navigation under real touch emulation (coarse pointer, taps, 44px targets) at 360, 390 and 1440 in both themes; a real reader account holding only `api-capabilities:read`, `workflows/execution-evidence:read` and `workflows/runtime:read` (seeded on a first boot of the owned store by the real seeder, then narrowed before the acceptance boot) with denied Features bookmarks, read-only runtime settings and no data writes (the empty POST for console SignalR transport negotiation is recorded separately); activity availability through held, aborted and client-fulfilled HTTP 500 loads with keyboard Retry to real 200s; and a runtime-only Workbench composition with its own owned hosts, plus the return to the combined host. A design-only composition waits on [#4160](https://github.com/elsa-workflows/elsa-foundation/issues/4160): without the runtime API the Workbench does not boot today. Extend it when a new interaction needs composed coverage; it is not evidence for an unrelated screen merely because it passed. Add a feature-specific journey for uncovered acceptance criteria. Relevant states may also use existing `tests/live` journeys against an owned host; fixture responses must be explicitly identified as isolated component evidence.

The archived User Tasks authoring/result journey creates and publishes a form and workflow through Studio, checks output autosave and draft name recovery, pins the selected form version, completes a task after a newer form version is published, and inspects the captured result and deliberate configuration faults. It adds one journey in each of the six viewport/theme projects. The total execution and artifact counts follow the complete current journey inventory. Graph wiring uses the desktop authoring viewport; narrow evidence covers forms, selectors, task response, results, incidents and read-only runtime canvas controls. It does not qualify narrow graph wiring.

`report.json` identifies the source commit, PR head, dirty state and failing stage. CI tests the merge commit and records the PR head separately. The runner refuses a dirty checkout before starting hosts; final review requires the committed revision. `playwright.json`, the HTML report, screenshots, accessibility snapshots and traces describe the actual executions. Every intended project/journey must execute successfully once and retain required artifacts; omissions, skips, retries and expected failures cannot produce acceptance success. Failures retain artifacts and stop the gate.

The composed CI suite runs nightly and on a manual Studio or composed UX run. Six jobs run disjoint groups of whole journeys, with at most five running concurrently. Each job builds and starts its own hosts and stores. The isolated field gallery runs once for the full suite. Local `--journey` runs select only the named composed journeys. In CI, the managed external sign-in profiles run independently against their own source-bound Studio build. The aggregate reconciles the observed project and journey identities against the current runner inventory, requires one successful execution per case, and checks that every shard retained its evidence. A failed shard keeps the nightly UX acceptance incident red while its siblings finish.

CI uploads `studio-ux-<tested SHA>-<attempt>-shard-<id>` with browser evidence, a separate `studio-ux-command-…` timing log, and `studio-ux-result-…` with actual identities, attempts and durations. Download the evidence from the exact Actions run and open the HTML report, screenshots or traces. Actions artifacts expire after 14 days.

The [timing inventory](../../tools/ux-acceptance/nightly-timings.json) uses the Playwright test-runner start and final hook timestamps from the completed traces in [run 47431988140](https://github.com/elsa-workflows/elsa-foundation/actions/runs/47431988140), [run 47253738914](https://github.com/elsa-workflows/elsa-foundation/actions/runs/47253738914) and [run 47023208622](https://github.com/elsa-workflows/elsa-foundation/actions/runs/47023208622). They retained 131, 136 and 133 completed traces respectively. These samples include product failures. With the later samples named below, the 352-case inventory of 24 December 2026 has trace timings for 196 cases and none for 156. Fourteen of its 62 journeys have no samples at all, so record a timing when you add a journey: the plan has little room for more two-minute estimates.

The measured time from producer start to the first trace ranged from 6m48s to 8m41s. The plan reserves ten minutes per job for setup and cleanup. It weights measured cases by the longest trace for their journey with a margin, gives additional headroom to unobserved projects, and uses two minutes per case when an entire journey has no samples. The collection defaults journey also has six local samples from the [composed acceptance receipt for PR #3933](https://github.com/elsa-workflows/elsa-foundation/pull/3933#issuecomment-7482266772). The variable rename and nested folder journeys have six samples each from [run 51540469481](https://github.com/elsa-workflows/elsa-foundation/actions/runs/51540469481), and the activity version change journey has six from [run 51549146194](https://github.com/elsa-workflows/elsa-foundation/actions/runs/51549146194). The Home run counts journey has six from [run 51588693775](https://github.com/elsa-workflows/elsa-foundation/actions/runs/51588693775). The six groups fit within the 80-minute owned deadline under the timing inventory. These are allocation estimates. The gate uses actual results.

For an ordinary PR, share source-bound evidence for the affected journeys in the PR. Use **Studio UX focused evidence** from the default branch and enter the PR's full commit SHA and exact journey title. To select up to three journeys, enter a JSON array of exact titles. The workflow tests the supplied commit across the projects required by each named journey. The review download includes `index.json`, the source report, screenshots, accessibility snapshots and structured JSON files attached to the cases. The separate diagnostics download holds traces and logs. Reviewers should use the archive for the current PR head.

```bash
gh workflow run studio-ux-focused.yml --ref main \
  -f source_sha='<full-commit-sha>' \
  -f journeys='disable BPMN block commands without an available process version'
```

Use `gh workflow run ci.yml --ref <PR-branch> -f suite=studio-ux` for the full composed suite or `suite=studio` for the broader Studio checks. You can also share an archive of task-specific local proof with the source report, screenshots, accessibility snapshots and traces.

The existing required **Build & test** aggregates selected Studio frontend, isolated browser, .NET and composed UX checks. A failed or skipped selected check fails that aggregate before the documentation-only fast path. Unrelated PRs retain the existing fast path. This uses the existing required context and read-only CI token, with no administrator ruleset or credential change.

## Independent UX acceptance review

The existing acceptance/spec reviewer also owns this lens for a UI change. Give that reviewer the user goal, reference screen, acceptance record, exact head, running owned app where available, and downloadable source-run evidence. Have them inspect the complete affected experience, not only changed lines. They must open the screenshots; DOM assertions and an author's screenshots summary are insufficient.

Inspect whether the journey actually achieves the stated user goal, whether the interaction is organized around tasks rather than backend objects, and whether the necessary information and primary action are clear at each decision. Inspect hierarchy, spacing, alignment, borders, labels, redundant information, primary/secondary actions, focus, keyboard operation and recovery. Compare empty and populated states with the reference. Check that create/edit/list transitions are coherent and that saved values survive reopening. Inspect narrow and theme captures for changed surfaces. Test additional risky interactions in the running app where the recorded proof does not answer the acceptance criteria. Log a specific state and visible/user-facing consequence for each finding.

The review receipt, in the existing PR evidence/review comment, contains:

```text
UX acceptance: passed | failed | incomplete
Reviewed PR head: <full SHA>
Tested source/merge SHA: <full SHA>
Goal and reference: <links>
Observed journeys/states: <what was actually inspected>
Actions run/artifact: <downloadable links, plus named screenshots/traces>
Independent reviewer: <reviewer/lens; distinguish an author's subagent from final app review>
Findings and retest: <open findings, fixes, exact run after fixes>
Not verified: <states and reasons, or none>
```

A machine report's `passed` means its assertions passed. It never means independent visual approval. An author-written receipt is not an independent review. Missing, stale, inaccessible or uninspected evidence makes UX acceptance **incomplete**. Unresolved usability defects make it **failed**. Keep that status visible in the PR and completion response; do not report the feature accepted. An independent agent review can satisfy the author's review loop; the org's separate final review/merge rules still apply. Do not self-merge an incomplete UX acceptance under the standing exception.

After a fix, rerun the affected whole suites and composed journey, refresh the screenshots and review the new exact head. Do not bless a new screenshot baseline to turn a failure green. After the existing review cap, escalate the unresolved finding as the normal protocol requires, preserving failed/incomplete acceptance rather than converting it to a pass.

## Learn from escaped defects

The periodic [UX QA routine](../skills/catalog.md#ux-qa-routine) remains an exploratory complement. For a reproduced escape, add its failing journey/regression to the issue and the normal fix/retest path. When multiple escapes share a cause, fix the shared UI primitive and add a representative regression there, then inspect affected screens. Record the cause and prevention in the existing issue/PR; do not create a separate receipt issue or a new governance layer.

The historical seven-appearance standalone-trigger browser harness starts a classic Workbench and configures its classic EF checkpoint fixtures and direct BPMN host. Run the pinned source and matching Studio steps in [Classic Workbench compatibility tests](workbench-compatibility-tests.md#standalone-trigger-browser-journeys). The composed Studio nightly exercises the current stock host. The [classic composed runner](workbench-compatibility-tests.md#classic-composed-studio-and-decision-runtime) retains the old approvals, run-health, playback and restart witnesses. Actor runtime qualification covers Native and Flowchart source HTTP, Event and schedule execution on the supported stores. Each historical browser artifact records its tested source, business outputs, captured states and uncovered states. A functional pass still requires independent review of the images before UX acceptance.

The standalone producer defaults to an independent SDK-consumer host with one explicitly enrolled owned package-store client, so optional editor assets use normal protected reads. The classic replay guide identifies which composition the former access and ordinary trigger witnesses used. `--studio-shape application` selects that host locally. These are source-consumer proofs; they do not establish published-package binary compatibility.

Actor workflow acceptance runs Studio against stock Workbench with its default Actor hosting shell. The harness uses the ordinary readiness and workflow routes. Run `python3 tools/ux-acceptance/core_preview.py --output /tmp/studio-core-preview-<unique-run>` for PostgreSQL or add `--provider sqlite` for SQLite. Workbench installs the shipped format in an empty owned store. PostgreSQL uses a loopback `postgres:17` container, labelled `elsa.ux-acceptance=core-preview` and removed at the end. The runner sweeps prior containers whose runs have ended and reports any concurrent containers it keeps. SQLite uses a disposable local file and verifies that the installed markers match the revision’s shipped profile. The report records both. Both use an owned HTTP stub for workflow outbound requests.

Add `--installed-foundation-host /path/to/staged-host` to run the same browser journeys against a staged `Elsa.Foundation.Host.dll` and its Nuplane package feed. Configure `WorkflowsRuntimeKernelHosting`, development admin sign-in, and the OpenIddict token exchange in the stage. The runner starts a private copy with empty stores, discards any earlier package installation, and records hashes of the Foundation host and newly installed kernel assemblies. Studio is built from the runner's source revision.

The suite covers stack readiness, a committed activity timeline, and an authored draft published in Studio, followed by an HTTP response and a link to the committed run. The timeline journey pauses live updates over an authored HTTP wait, reopens the committed stream from its exact catch-up bookmark, and verifies that another commit arrives on the same stream before Studio reveals the events. Each journey runs once in `desktop-light`. `--journey` certifies only the selected journey. This is local and opt-in. Use `--history-authority` on the source-built Workbench to include the active-stream revocation witness with its private IAM controls. UX acceptance still requires independent inspection of its captures.
