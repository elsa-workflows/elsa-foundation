#!/usr/bin/env bash
# Regenerates the Initial migration of every first-party EF module context, per provider.
#
# Usage:
#   bash tools/ef/generate-module-migrations.sh [context-regex]
#   bash tools/ef/generate-module-migrations.sh --add MigrationName context-regex
#
# Until 4.0 ships as a stable release, a model change regenerates Initial: every module keeps one
# migration per provider, and databases of earlier builds are created again. A regenerated Initial gets
# a new migration id, which breaks every database that applied the old one, so from the stable release on
# each Initial is frozen (ADR 0078, issue #1976) and a model change adds a migration with --add.
#
# Migrations compile into the module assembly, which stays provider-free: the post-processing
# step below rewrites the few provider-package calls EF emits.
set -euo pipefail

usage() {
  echo "Usage: $0 [context-regex] | --add MigrationName context-regex (a new, non-Initial identifier)" >&2
  exit 2
}

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
cd "$root"
mode="regenerate"
migration_name="Initial"
if [[ "${1:-}" == "--add" ]]; then
  [[ $# -eq 3 && "$2" =~ ^[A-Za-z][A-Za-z0-9_]*$ && "$2" != "Initial" ]] || usage
  mode="add"
  migration_name="$2"
  shift 2
fi
filter="${1:-.*}"
[[ "$filter" != --* && $# -le 1 ]] || usage
tooling="tools/ef/Elsa.EntityFrameworkCore.Tooling/Elsa.EntityFrameworkCore.Tooling.csproj"
factories="tools/ef/Elsa.EntityFrameworkCore.Tooling/ModuleDesignTimeFactories.cs"
configuration="${ELSA_EF_CONFIGURATION:-Release}"
module_roots=(engine/src foundation/*/src modules/*/src)

# A schema belongs to a deployment, not to a migration: scaffolding with one bakes it into the model
# snapshot and no host could choose another. Applying and scripting still honour ELSA_EF_SCHEMA.
unset ELSA_EF_SCHEMA

module_project() {
  local assembly="$1"
  # Cover backend modules without admitting colocated Studio or extension tests.
  find "${module_roots[@]}" -name "$assembly.csproj" -not -path '*/obj/*' | head -n 1
}

output_dir() {
  local context="$1" provider="$2"
  echo "Migrations/${context%"$provider"DbContext}/$provider"
}

# Runs a command silently, and shows everything it wrote when it fails: dotnet ef reports errors on stdout.
quietly() {
  local log
  log="$(mktemp)"
  if ! "$@" >"$log" 2>&1; then
    cat "$log" >&2
    rm -f "$log"
    exit 1
  fi
  rm -f "$log"
}

# Old migrations can stop the tooling from building, so find the matching sets by snapshot name
# and delete them before the first build. A context without a design-time factory can't be regenerated, so it stays.
if [[ "$mode" == "regenerate" ]]; then
  while IFS= read -r snapshot; do
    context="$(basename "$snapshot" ModelSnapshot.cs)"
    if [[ "$context" =~ ^($filter)$ ]] && grep -q "\.$context>" "$factories"; then rm -rf "$(dirname "$snapshot")"; fi
  done < <(find "${module_roots[@]}" -name '*ModelSnapshot.cs' -path '*/EntityFrameworkCore/Migrations/*' -not -path '*/obj/*')
fi

quietly dotnet tool restore
echo "Building the tooling. If this fails on a half-generated migration set, delete that set first."
quietly dotnet build "$tooling" -c "$configuration" -v q -nologo -clp:ErrorsOnly
rows=()
while IFS= read -r line; do rows+=("$line"); done < <(dotnet run --project "$tooling" -c "$configuration" --no-build -- list | grep -E "^($filter)[|]" || true)
if [[ ${#rows[@]} -eq 0 ]]; then
  echo "No module context matches '$filter'." >&2
  exit 2
fi

for row in "${rows[@]}"; do
  IFS='|' read -r context provider assembly namespace <<<"$row"
  project="$(module_project "$assembly")"
  dir="$(output_dir "$context" "$provider")"
  echo "migrations add $migration_name --context $context"
  quietly dotnet ef migrations add "$migration_name" \
    --context "$context" \
    --project "$project" \
    --startup-project "$tooling" \
    --output-dir "$dir" \
    --namespace "$namespace.${dir//\//.}" \
    --configuration "$configuration" \
    --no-build
  module_dir="$(dirname "$project")"
  # dotnet ef places a first snapshot by namespace rather than beside the migration; keep them together.
  snapshot="$(find "$module_dir" -name "${context}ModelSnapshot.cs" -not -path '*/obj/*' -not -path '*/bin/*' | head -n 1)"
  if [[ -n "$snapshot" && "$(dirname "$snapshot")" != "$module_dir/$dir" ]]; then
    stray_root="$module_dir/$(echo "${snapshot#"$module_dir"/}" | cut -d/ -f1)"
    mv "$snapshot" "$module_dir/$dir/"
    find "$stray_root" -type d -empty -delete 2>/dev/null || true
  fi
  bash "$root/tools/ef/strip-provider-calls.sh" "$module_dir/$dir"
done

echo "Updated ${#rows[@]} migration set(s) ($mode). Build the modules and run the EF migration tests before committing."
