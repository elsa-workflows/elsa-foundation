# Issue tracker: GitHub

Issues and PRDs for this repo live as GitHub issues. Use the `gh` CLI for all operations.

## Conventions

- **Create an issue**: `gh issue create --title "..." --body "..."`. Use a heredoc for multi-line bodies.
- **Read an issue**: `gh issue view <number> --comments`, filtering comments by `jq` and also fetching labels.
- **List issues**: `gh issue list --state open --json number,title,body,labels,comments --jq '[.[] | {number, title, body, labels: [.labels[].name], comments: [.comments[].body]}]'` with appropriate `--label` and `--state` filters.
- **Comment on an issue**: `gh issue comment <number> --body "..."`
- **Apply / remove labels**: `gh issue edit <number> --add-label "..."` / `--remove-label "..."`
- **Close**: `gh issue close <number> --comment "..."`

Infer the repo from `git remote -v` - `gh` does this automatically when run inside a clone.

## Claiming a unit before working on it

Claims follow [Issue Bus Lite][org-agents-claim]. See "Concurrent work claims" in [AGENTS.md](../../AGENTS.md#concurrent-work-claims) and [Claims](../contributing/repository-hygiene.md#claims) for the steps.

- **Check for an existing claim**: read all paginated issue comments and check open PRs that cover the issue, including PRs whose branch name identifies the issue even when the body omits its link. An open PR, existing assignment or unresolved ownership is a pickup guard. If the proposed branch already exists, stop and inspect; do not force it. Branch names alone do not establish valid claims.
- **Post a claim** using the authenticated authorized App and canonical exact event/attribution format; retain the returned comment ID and URL, never infer author identity from text.
- **Re-read and settle it**: replay active valid claims and explicit releases, using creation time then comment ID. If yours did not win, comment `claim-abandoned: <your-claim-url>` and stop. If it won, remove `ready-for-agent` and verify the specific winning claim, no human assignment and no covering open PR. Do not add an assignee.
- **Give it up**: follow the canonical blocked and exact-reference release procedure; remove only your own existing user assignment, if any. Preserve the branch and draft PR.
- **Preflight**: stop under an owner stand-down; the new attribution/heartbeat and handoff receipts require owner-authorized activation. Scheduled tasks never use personal-account fallback.


## Keeping an issue current

An issue in a program is the record of progress, so comment at each transition rather than only at the end. See [Program bookkeeping](../contributing/merging.md#program-bookkeeping).

- Implementation started: the claim comment.
- PR opened: `pr: <url>`, then request review on the PR using the [review-request receipt and router command](../contributing/merging.md#review-and-merge).
- Each review round: what was raised and how it resolved.
- Merged or closed: the outcome, and the gate evidence if it is not already on the PR.

## Pull requests as a triage surface

**PRs as a request surface: no.** This flag tells `/triage` whether to treat an external PR itself as a feature request and apply issue-triage conventions to it; set it to `yes` to do that. It does not mean fixes are unwelcome as PRs: small fixes may come directly by PR, while substantial feature requests should start in Issues for scope alignment. See [CONTRIBUTING.md](../../CONTRIBUTING.md).

When set to `yes`, PRs run through the same labels and states as issues, using the `gh pr` equivalents:

- **Read a PR**: `gh pr view <number> --comments` and `gh pr diff <number>` for the diff.
- **List external PRs for triage**: `gh pr list --state open --json number,title,body,labels,author,authorAssociation,comments` then keep only `authorAssociation` of `CONTRIBUTOR`, `FIRST_TIME_CONTRIBUTOR`, or `NONE` (drop `OWNER`/`MEMBER`/`COLLABORATOR`).
- **Comment / label / close**: `gh pr comment`, `gh pr edit --add-label`/`--remove-label`, `gh pr close`.

GitHub shares one number space across issues and PRs, so a bare `#42` may be either - resolve with `gh pr view 42` and fall back to `gh issue view 42`.

## When a skill says "publish to the issue tracker"

Create a GitHub issue.

## When a skill says "fetch the relevant ticket"

Run `gh issue view <number> --comments`.

[org-agents-claim]: https://github.com/elsa-workflows/.github/blob/main/AGENTS.md#claim
