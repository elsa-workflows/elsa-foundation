#!/usr/bin/env bash
# Refuse a preview-fix/* branch that holds more of main than the preview it fixes. The branch's name says which preview
# that is, and the preview's image names the commit it was built from.
set -euo pipefail
fix="${GITHUB_REF_NAME#preview-fix/}"
preview="elsaworkflows/elsa-foundation-host:4.0.0-preview.${fix%.*}"
built=$(docker buildx imagetools inspect "$preview" --format '{{json .Image}}' |
  jq -er '.["linux/amd64"].config.Labels["org.opencontainers.image.revision"]')
start=$(git merge-base origin/main HEAD)
if [[ "$start" != "$built" ]]; then
  echo "::error::$preview was built from $built, but this branch leaves main at $start. Create it at the preview's commit and cherry-pick the fix."
  exit 1
fi
