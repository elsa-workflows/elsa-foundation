# Contributing to Elsa Foundation

Elsa Foundation is the transitional Elsa 4 foundation workspace. Contributions are welcome, and you can work with any editor; AI tools and subscriptions are optional.

## Choose a starting point

- To run the backend from source, use the [backend source quickstart](docs/contributing/backend-source-quickstart.md). To pair that Workbench with Studio from this repository's `studio/` tree, use the [Studio source quickstart](studio/docs/contributing/studio-source-quickstart.md). For a prebuilt Workbench and Studio stack, follow the [Docker quickstart](docker/compose/README.md#quick-start--published-images-no-clone-or-build); those published images are not built from current `main`.
- To report a suspected security vulnerability, use the [private security reporting guidance](SECURITY.md).
- For conduct expectations and reporting, see the [Code of Conduct](CODE_OF_CONDUCT.md).
- For a contributor question, use [Foundation Discussions Q&A](https://github.com/elsa-workflows/elsa-foundation/discussions/categories/q-a).
- To report an actionable bug or propose a feature, open a [Foundation issue](https://github.com/elsa-workflows/elsa-foundation/issues). Small fixes may arrive directly as pull requests; substantial feature requests should start with an issue so the scope can be aligned before implementation.

If you are unsure where to start, ask in Q&A and check open issues and pull requests for work without an existing claim. For issue-backed or split work, coordinate overlapping scope before editing; the [issue tracker guide](docs/agents/issue-tracker.md) explains how to check and record a claim.

## Create a topic branch

If you do not have write access to the Elsa organization, fork this repository on GitHub. The backend source quickstart clones the upstream repository, so `origin` points at Elsa. Keep it unchanged and check your remotes with `git remote -v`. Replace `YOUR-ACCOUNT` below with your GitHub username. Run the first command only if your fork is not already configured as a remote:

```bash
git remote add fork https://github.com/YOUR-ACCOUNT/elsa-foundation.git
git fetch origin
git switch -c contributing/my-fix origin/main
```

If your fork remote has another name, use that name when pushing later. If you cloned your fork instead of following the quickstart, create your topic branch from an up-to-date copy of Elsa Foundation's `main` and push it to your fork's remote.

Maintainers, including Sipke, always publish feature/work-unit branches in the organization repository and open PRs from those branches. Maintainer work never uses fork PRs. Contributors without organization write access use the fork workflow above. Agents also follow the [agent entrypoint](AGENTS.md) and its local workflow instructions. Follow [the repository's claim guidance](AGENTS.md#concurrent-work-claims) for issue-backed or split work.

## Plan feature work

Before implementing a substantial feature, agree on the scope in a GitHub issue. Keep the following in the issue or in documents it links.

1. Describe the user scenarios, acceptance criteria and how to verify each one. Read any existing specification. If you need a separate spec, follow the [spec lifecycle](docs/reference/spec-lifecycle.md).
2. Check the [framework](.specify/memory/constitution-framework.md) and [Elsa](.specify/memory/constitution.md) gate indexes and the [review checklist](docs/contributing/review-checklist.md) before research and again after design. Record decisions, required approvals and any exceptions. Resolve findings before implementation.
3. Break the work into independently testable changes. Identify affected paths, tests and verification steps. Review the requirements and plan together before starting.
4. Link the issue from the pull request. Record results for each acceptance criterion, including failures and checks that did not run. Follow [Studio UX acceptance](docs/contributing/studio-ux-acceptance.md) for user-facing work.

For [backend work](docs/contributing/backend-conventions.md#verify-a-backend-change), identify affected callers, contracts and shared paths. Where supported, verify the same operation through direct calls and HTTP. For protected operations, prove that denial precedes mutation. Cover tenant isolation, cancellation, stale writes, replay and provider differences where they are at risk.

Small fixes still follow the applicable requirements, tests and review gates. [Initiatives](docs/contributing/initiatives.md) retain their proposal and approval process.

## Validate and record the change

Use the narrowest build and test suites that cover your change while iterating. A feature's `specs/<feature>/quickstart.md`, the [developer solution filters](docs/reference/developer-solution-filters.md), and the [backend E2E guide](e2e-tests/README.md) point to task-specific validation. Record what you ran; if a check is unavailable, say it was not run.

For a change-by-change view of focused checks and evidence, see the [contributor validation matrix](docs/contributing/validation-matrix.md).

Focused checks do not replace the repository's merge gate. See the [Merge Gate](docs/skills/catalog.md#merge-gate) for the required build, affected suites, architecture and maps checks, diff review, and hosted-check evidence; behavioral changes also need the bite-proof described there. For orientation beyond the task at hand, see the [architecture tour](docs/architecture-tour.md).

## Open a pull request

After making and validating the change, review your diff and commit the intended files. For contributor fork work, push the topic branch with `git push -u fork contributing/my-fix`, substituting your fork remote and branch names if they differ. For maintainer work, push the topic branch to the organization remote instead. Open a draft pull request from that branch against Elsa Foundation's `main`. Link the related issue when there is one, describe the user-visible change, and list the checks you ran and any relevant checks you could not run.

The repository is [MIT licensed](LICENSE). Pull requests may show the existing `license/cla` check from [Microsoft GitHub Policy Service](https://github.com/apps/microsoft-github-policy-service); follow the check's status and any instructions it provides. This guide does not add a separate signing process or infer an exemption.

When the change is ready for review, mark the draft PR ready. Respond to review requests, update the branch, and rerun and report checks affected by the changes. Keep the PR in draft while it is still in progress. A maintainer can merge only after the required review and gates pass; do not merge past a red or missing required check.

Keep a PR open for work you have pushed. The [repository hygiene policy](docs/contributing/repository-hygiene.md) describes branch retention, inactivity windows, exemptions, and the distinction between report-only and enforced cleanup.
