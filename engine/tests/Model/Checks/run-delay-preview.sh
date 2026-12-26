#!/usr/bin/env bash
set -euo pipefail
: "${ENGINE_PREVIEW_SERVER:?Supply a fresh, dedicated PostgreSQL database}"
cd "$(dirname "$0")"
fence=${1:-checked}
[[ "$fence" == checked || "$fence" == in-batch ]] || { echo "Usage: $0 [checked|in-batch] [balanced|durable|recall]" >&2; exit 2; }
dotnet restore --locked-mode
dotnet build -c Release --no-restore
case "${2:-balanced}" in
  balanced|fire) preview=server-delay-preview ;;
  durable) preview=server-durable-delay-preview ;;
  recall) preview=server-delay-recall-preview ;;
  *) echo "Use balanced, durable, or recall for the Delay preview." >&2; exit 2 ;;
esac
run=(dotnet bin/Release/net10.0/Elsa.Workflows.Engine.Model.Checks.dll "$preview" owned "$fence")
waiting="$("${run[@]}" birth)"
printf '%s\n' "$waiting"
read -r phase pid actor epoch due issued handle cursor <<<"$waiting"
[[ "$phase" == waiting && "$pid" =~ ^[1-9][0-9]*$ && "$epoch" =~ ^[1-9][0-9]*$ && -n "$cursor" ]]
finished="$("${run[@]}" restart "$actor" "$epoch" "$due" "$handle" "$cursor")"
printf '%s\n' "$finished"
read -r phase next_pid next_actor _ <<<"$finished"
[[ "$phase" == finished && "$next_pid" =~ ^[1-9][0-9]*$ && "$next_pid" != "$pid" && "$next_actor" == "$actor" ]]
