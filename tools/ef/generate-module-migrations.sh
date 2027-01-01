#!/usr/bin/env bash
# Regenerates the Initial migration of every first-party EF module context, per provider.
#
# Usage:
#   bash tools/ef/generate-module-migrations.sh [context-regex]
#   bash tools/ef/generate-module-migrations.sh --add MigrationName context-regex
#
# Before the 4.0 cutoff, regenerate only affected providers and document the reset in the PR
# as described in tools/ef/README.md. After the stable release, use --add for model changes.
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
filter="${1-.*}"
[[ -n "$filter" && "$filter" != --* && $# -le 1 ]] || usage

matches_context() {
  # Wrapping the filter in parentheses can turn an invalid expression into a valid one.
  [[ "$1" =~ $filter ]] && [[ "${BASH_REMATCH[0]}" == "$1" ]]
}

# Bash returns 1 for no match and 2 for an invalid expression.
matches_context "" || [[ $? == 1 ]] || usage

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

# Only accept the context attribute written by EF. Never guess the owner of a custom designer.
migration_owner() {
  sed -En 's/^[[:space:]]*\[DbContext\(typeof\(([[:alnum:]_]+)\)\)\][[:space:]]*$/\1/p' "$1"
}

select_initial() {
  local snapshot="$1" context="$2" directory="${1%/*}"
  local migrations=("$directory"/*_Initial.cs)
  local initial="${migrations[0]}"
  local designer="${initial%.cs}.Designer.cs"
  local source_count other_designers candidate owner
  source_count="$(find "$directory" -name '*.cs' | wc -l)"
  if (( source_count != 3 )) || [[ ! ${initial##*/} =~ ^[0-9]{14}_Initial\.cs$ || ! -f "$initial" || ! -f "$designer" ||
                                  "$(migration_owner "$snapshot")" != "$context" || "$(migration_owner "$designer")" != "$context" ]]; then
    echo "Cannot regenerate $context. Expected one Initial migration, its designer and its snapshot in $directory." >&2
    exit 1
  fi

  # EF can put a later migration in a different folder of the same project.
  local project="${directory%%/EntityFrameworkCore/Migrations/*}/EntityFrameworkCore"
  other_designers="$(find "$project" -name '*.Designer.cs' \
    -not -path "$designer" -not -path '*/obj/*' -not -path '*/bin/*')"
  while IFS= read -r candidate; do
    [[ -n "$candidate" ]] || continue
    owner="$(migration_owner "$candidate")"
    if [[ ! "$owner" =~ ^[[:alnum:]_]+$ || "$owner" == "$context" ]]; then
      echo "Cannot regenerate $context. Check the migration in $candidate." >&2
      exit 1
    fi
  done <<< "$other_designers"
  selected+=("$snapshot" "$initial" "$designer")
}

# Old migrations can prevent the tooling from building. Check all selected sets before removing any files.
selected=()
if [[ "$mode" == "regenerate" ]]; then
  snapshots="$(find "${module_roots[@]}" -type f -name '*ModelSnapshot.cs' \
    -path '*/EntityFrameworkCore/Migrations/*' -not -path '*/obj/*')"
  while IFS= read -r snapshot; do
    [[ -n "$snapshot" ]] || continue
    context="$(basename "$snapshot" ModelSnapshot.cs)"
    matches_context "$context" || continue
    grep -Fq ".$context>" "$factories" || continue
    select_initial "$snapshot" "$context"
  done <<< "$snapshots"
fi

quietly dotnet tool restore
if (( ${#selected[@]} )); then rm -- "${selected[@]}"; fi
echo "Building the tooling. If this fails on a half-generated migration set, delete that set first."
quietly dotnet build "$tooling" -c "$configuration" -v q -nologo -clp:ErrorsOnly
rows=()
contexts="$(dotnet run --project "$tooling" -c "$configuration" --no-build -- list)"
while IFS= read -r row; do
  if [[ "$row" == *'|'* ]] && matches_context "${row%%|*}"; then rows+=("$row"); fi
done <<< "$contexts"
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
