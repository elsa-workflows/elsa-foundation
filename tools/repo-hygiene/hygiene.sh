#!/usr/bin/env bash
# Repository hygiene: weekly branch sweep plus a report on branch and issue health.
# Policy and thresholds: docs/contributing/repository-hygiene.md
#
# Usage: hygiene.sh [report|enforce]
#   report   (default) lists what the sweep would delete and writes the report. Changes nothing.
#   enforce  tags each swept branch tip as archive/<branch>, then deletes the branch.
#
# Needs git with the full history of origin, an authenticated gh (GH_TOKEN) and jq.
# Environment:
#   GITHUB_REPOSITORY   owner/name (set by Actions)
#   STALE_BRANCH_DAYS   idle days before a branch without an open PR is swept (default 14)
#   REPORT_FILE         where to write the Markdown report (default: a temp file)
#   POST_REPORT=true    comment the report on the open issue labelled repo-hygiene
set -euo pipefail

mode="${1:-report}"
case "$mode" in report|enforce) ;; *) echo "usage: $0 [report|enforce]" >&2; exit 2 ;; esac

repo="${GITHUB_REPOSITORY:?set GITHUB_REPOSITORY=owner/name}"
owner="${repo%%/*}"
stale_days="${STALE_BRANCH_DAYS:-14}"
report="${REPORT_FILE:-$(mktemp)}"
now=$(date -u +%s)
day=86400

# Never swept, in addition to branches GitHub marks protected.
exempt_re='^(main|publish-state|generated-maps|release/.*|rc/.*|preview-fix/.*|initiative/.*)$'

# Issue thresholds; keep in step with the policy doc.
max_programs=2
max_ready_for_agent=20
triage_days=14
ready_idle_days=30
in_progress_idle_days=14

since() { date -u -d "@$(( now - $1 * day ))" +%Y-%m-%dT%H:%M:%SZ; }

# Walks a list endpoint page by page and applies a jq filter to each item.
# (Explicit paging rather than gh --paginate, whose next links use numeric repository ids.)
list_all() { # url-with-query jq-filter
  local page=1 body
  while :; do
    body=$(gh api "$1&per_page=100&page=$page")
    [[ $(jq length <<<"$body") == 0 ]] && break
    jq -c ".[] | $2" <<<"$body"
    page=$((page + 1))
  done
}

# --- Branch sweep ---------------------------------------------------------------------------

git fetch --quiet --prune origin '+refs/heads/*:refs/remotes/origin/*'
main_tree=$(git rev-parse 'origin/main^{tree}')
protected=$(list_all "repos/$repo/branches?protected=true" '.name' | jq -r .)

swept=()
kept=()
total_branches=0
while read -r sha ts branch; do
  [[ "$branch" == HEAD ]] && continue
  total_branches=$((total_branches + 1))
  if [[ "$branch" =~ $exempt_re ]] || grep -qxF "$branch" <<<"$protected"; then continue; fi

  prs=$(list_all "repos/$repo/pulls?state=all&head=$(jq -rn --arg h "$owner:$branch" '$h|@uri')" \
    '{number, state, merged: (.merged_at != null), sha: .head.sha}' | jq -s .)
  open_pr=$(jq -r '[.[] | select(.state == "open") | .number] | first // empty' <<<"$prs")
  if [[ -n "$open_pr" ]]; then
    kept+=("\`$branch\` | open PR #$open_pr")
    continue
  fi

  merged_pr=$(jq -r --arg s "$sha" '[.[] | select(.merged and .sha == $s) | .number] | first // empty' <<<"$prs")
  age=$(( (now - ts) / day ))
  if [[ $(git rev-list --count "origin/main..$sha") == 0 ]]; then
    reason="contained in main"
  elif [[ -n "$merged_pr" ]]; then
    reason="tip merged as PR #$merged_pr"
  elif tree=$(git merge-tree --write-tree origin/main "$sha" 2>/dev/null) && [[ "${tree%%$'\n'*}" == "$main_tree" ]]; then
    # Merging it would not change main: a squash merge or cherry-pick already carried the work.
    reason="changes already in main"
  elif (( age >= stale_days )); then
    reason="no open PR, idle ${age}d"
  else
    kept+=("\`$branch\` | no open PR, idle ${age}d (sweep at ${stale_days}d)")
    continue
  fi
  swept+=("$branch"$'\t'"$sha"$'\t'"$reason")
done < <(git for-each-ref refs/remotes/origin --format='%(objectname) %(committerdate:unix) %(refname:lstrip=3)')

deleted=0
declare -A archived=() # branch -> archive tag, for branches actually deleted
if [[ "$mode" == enforce ]]; then
  for row in "${swept[@]}"; do
    IFS=$'\t' read -r branch sha _ <<<"$row"
    tag="archive/$branch"
    existing=$(git ls-remote origin "refs/tags/$tag" | cut -f1)
    if [[ -n "$existing" && "$existing" != "$sha" ]]; then tag="$tag-${sha:0:12}"; fi
    if ! git push --quiet origin "$sha:refs/tags/$tag"; then
      echo "::warning::kept $branch: could not push archive tag $tag"
      continue
    fi
    # The lease refuses the delete if someone pushed to the branch after it was inspected.
    if git push --quiet --force-with-lease="refs/heads/$branch:$sha" origin ":refs/heads/$branch"; then
      deleted=$((deleted + 1))
      archived[$branch]=$tag
    else
      echo "::warning::kept $branch: it moved after inspection"
    fi
  done
fi

# --- Issue health ---------------------------------------------------------------------------

open_issues=$(list_all "repos/$repo/issues?state=open" \
  'select(.pull_request == null) | {number, title, created_at, updated_at, labels: [.labels[].name]}' | jq -s .)
recent=$(list_all "repos/$repo/issues?state=all&since=$(since 7)" \
  'select(.pull_request == null) | {created_at, closed_at}' | jq -s .)
open_prs=$(list_all "repos/$repo/pulls?state=open" '.number' | wc -l)

week_ago=$(since 7)
created_7d=$(jq --arg t "$week_ago" '[.[] | select(.created_at >= $t)] | length' <<<"$recent")
closed_7d=$(jq --arg t "$week_ago" '[.[] | select(.closed_at != null and .closed_at >= $t)] | length' <<<"$recent")

# Selects open issues matching a jq filter; prints "count<TAB>bullet list (first 25)".
select_issues() {
  jq -r "[.[] | select($1)] | \"\(length)\t\" + ([.[:25][] | \"- #\(.number) \(.title)\"] | join(\"\n\"))" <<<"$open_issues"
}
has() { printf '(.labels | index("%s"))' "$1"; }
structural="($(has type:program) or $(has type:epic) or $(has repo-hygiene))"
triage_labels="($(has needs-triage) or $(has needs-info) or $(has ready-for-agent) or $(has ready-for-human) or any(.labels[]; startswith(\"status:\")))"

# Parked programs (status:parked) are open but do not count against the active-program cap.
IFS=$'\t' read -r -d '' n_programs l_programs < <(select_issues "$(has type:program) and ($(has status:parked) | not)"; printf '\0') || true
n_parked=$(jq "[.[] | select($(has type:program) and $(has status:parked))] | length" <<<"$open_issues")
IFS=$'\t' read -r -d '' n_ready l_ready < <(select_issues "$(has ready-for-agent)"; printf '\0') || true
IFS=$'\t' read -r -d '' n_untriaged l_untriaged < <(select_issues "$(has needs-triage) and .created_at < \"$(since $triage_days)\""; printf '\0') || true
IFS=$'\t' read -r -d '' n_ready_idle l_ready_idle < <(select_issues "$(has ready-for-agent) and .updated_at < \"$(since $ready_idle_days)\""; printf '\0') || true
IFS=$'\t' read -r -d '' n_wip_idle l_wip_idle < <(select_issues "$(has status:in-progress) and .updated_at < \"$(since $in_progress_idle_days)\""; printf '\0') || true
IFS=$'\t' read -r -d '' n_unlabelled l_unlabelled < <(select_issues "($triage_labels | not) and ($structural | not)"; printf '\0') || true

# An issue whose work landed but was never closed looks stale by every signal above. Flag open issues
# that a commit on main mentions as #N (newest commit wins; owner/repo#N references are skipped).
landed=$(mktemp)
git log origin/main --format='%x1e%h%x09%ct%x09%s%n%b' |
  perl -e '$/ = "\x1e"; while (<>) { chomp; my ($sha, $ts, $subj) = split /\t/, (split /\n/)[0] // "", 3; next unless $sha;
    while (/(?:^|[^\w\/.-])#(\d+)\b/g) { print "$1\t$sha\t$ts\t$subj\n" unless $seen{$1}++ } }' |
  jq -Rn '[inputs | split("\t") | {key: .[0], value: {sha: .[1], ts: (.[2] | tonumber), subject: .[3]}}] | from_entries' >"$landed"
IFS=$'\t' read -r -d '' n_landed l_landed < <(jq -r --slurpfile landed "$landed" "
  [.[] | select(($structural | not) and \$landed[0][\"\(.number)\"] != null) | . + {ref: \$landed[0][\"\(.number)\"]}
       | select(.ref.ts > (.created_at | fromdateiso8601))]
  | \"\(length)\t\" + ([.[:25][] | \"- #\(.number) \(.title) — \`\(.ref.sha)\` \(.ref.subject)\"] | join(\"\n\"))" <<<"$open_issues"; printf '\0') || true

mark() { if (( $1 > $2 )); then echo "⚠️"; else echo "✅"; fi; }
section() { # title count list
  (( $2 == 0 )) && return
  printf '\n<details><summary>%s (%s)</summary>\n\n%s\n\n</details>\n' "$1" "$2" "$3"
}

{
  echo "## Repository hygiene — $(date -u +%Y-%m-%d) ($mode)"
  echo
  echo "| Signal | Value | Target |"
  echo "|---|---|---|"
  echo "| Open issues | $(jq length <<<"$open_issues") | < 100 |"
  echo "| Issues opened / closed, last 7 days | $created_7d / $closed_7d | closed ≥ opened |"
  echo "| Active programs (excluding $n_parked parked) | $n_programs $(mark "$n_programs" $max_programs) | ≤ $max_programs |"
  echo "| \`ready-for-agent\` buffer | $n_ready $(mark "$n_ready" $max_ready_for_agent) | ≤ $max_ready_for_agent |"
  echo "| \`needs-triage\` older than ${triage_days}d | $n_untriaged $(mark "$n_untriaged" 0) | 0 |"
  echo "| \`ready-for-agent\` idle ≥ ${ready_idle_days}d | $n_ready_idle $(mark "$n_ready_idle" 0) | 0 |"
  echo "| \`status:in-progress\` idle ≥ ${in_progress_idle_days}d | $n_wip_idle $(mark "$n_wip_idle" 0) | 0 |"
  echo "| Issues without a triage label | $n_unlabelled $(mark "$n_unlabelled" 0) | 0 |"
  echo "| Open issues referenced by a commit on main | $n_landed | check before closing as not planned |"
  # Counted after the sweep, so an enforce run reports what is left rather than what it started with.
  echo "| Branches / open PRs | $((total_branches - deleted)) / $open_prs | branches ≈ open PRs + exempt |"
  if [[ "$mode" == enforce ]]; then
    echo "| Branches archived and deleted | $deleted of ${#swept[@]} | |"
  else
    echo "| Branches the sweep would delete | ${#swept[@]} | |"
  fi

  section "Active programs" "$n_programs" "$l_programs"
  section "Needs triage for more than ${triage_days} days" "$n_untriaged" "$l_untriaged"
  section "Ready for an agent but idle for ${ready_idle_days}+ days: re-triage or close" "$n_ready_idle" "$l_ready_idle"
  section "In progress but idle for ${in_progress_idle_days}+ days" "$n_wip_idle" "$l_wip_idle"
  section "Without a triage label" "$n_unlabelled" "$l_unlabelled"
  section "Referenced by a commit on main since filed: close as completed if the work landed" "$n_landed" "$l_landed"
  if (( ${#swept[@]} > 0 )); then
    printf '\n<details><summary>Swept branches (%s)</summary>\n\n| Branch | Tip | Reason | Archive tag |\n|---|---|---|---|\n' "${#swept[@]}"
    for row in "${swept[@]}"; do
      IFS=$'\t' read -r b s r <<<"$row"
      if [[ "$mode" == enforce ]]; then t="${archived[$b]:+\`${archived[$b]}\`}"; t="${t:-not deleted}"; else t="(report only)"; fi
      echo "| \`${b//|/\\|}\` | \`${s:0:10}\` | $r | $t |"
    done
    printf '\n</details>\n'
  fi
  if (( ${#kept[@]} > 0 )); then
    printf '\n<details><summary>Retained branches (%s)</summary>\n\n| Branch | Why |\n|---|---|\n' "${#kept[@]}"
    for row in "${kept[@]}"; do echo "| $row |"; done
    printf '\n</details>\n'
  fi
  echo
  echo "Policy: [repository hygiene](${GITHUB_SERVER_URL:-https://github.com}/$repo/blob/main/docs/contributing/repository-hygiene.md). Restore a swept branch with \`git push origin <archive-tag>:refs/heads/<branch>\`, using the tag listed above."
} > "$report"

# Simplification metrics (ADR 0080 D7). A metrics failure must not cost the hygiene report.
{ echo; bash "$(dirname "$0")/../quality-metrics/quality-metrics.sh" || echo "_Simplification metrics failed to compute._"; } >> "$report"

[[ -n "${GITHUB_STEP_SUMMARY:-}" ]] && cat "$report" >> "$GITHUB_STEP_SUMMARY"

if [[ "${POST_REPORT:-}" == true ]]; then
  # The lookup below filters on this label, so make sure it exists before the first report.
  gh api "repos/$repo/labels/repo-hygiene" >/dev/null 2>&1 ||
    gh api "repos/$repo/labels" -f name=repo-hygiene -f color=0e8a16 -f description="Weekly repository hygiene report" >/dev/null
  issue=$(gh api "repos/$repo/issues?state=open&labels=repo-hygiene&per_page=1" --jq '.[0].number // empty')
  if [[ -z "$issue" ]]; then
    issue=$(gh api "repos/$repo/issues" -f title="Repository hygiene report" -f 'labels[]=repo-hygiene' \
      -f body="Weekly branch and issue hygiene report, posted by the Repository hygiene workflow. Policy: docs/contributing/repository-hygiene.md. Keep this issue open and pinned." \
      --jq .number)
  fi
  gh api "repos/$repo/issues/$issue/comments" -F body=@"$report" --jq .html_url
else
  cat "$report"
fi
