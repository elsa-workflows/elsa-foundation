#!/bin/zsh
set -euo pipefail
umask 077
root="$(cd "$(dirname "$0")" && pwd)"
export PATH="/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
if ! command -v dotnet >/dev/null || [[ ! -f "$root/server/RemotePlant.dll" ]]; then
  echo "Install the .NET 10 SDK and launch this from the extracted ElsaScript 0.14 kit." >&2
  exit 1
fi

demo="$HOME/Library/Application Support/ElsaScript Innovation/0.14/Connected"
mkdir -p "$demo"
work="$(mktemp -d "$demo/Order.XXXXXXXX")"
echo "ElsaScript 0.14 · connected manufacturer"
echo "This example runs the bundled .NET application on loopback with temporary identities."
echo "It simulates a supplier. State and logs stay in $work"
export HOME="$demo" DOTNET_CLI_HOME="$demo" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_USE_POLLING_FILE_WATCHER=1 NO_PROXY=127.0.0.1 no_proxy=127.0.0.1
if [[ ! -x "$demo/bin/elsascript" ]]; then
  NUGET_PACKAGES="$demo/cache" dotnet tool install ElsaScript.Cli --version 0.14.0-innovation \
    --tool-path "$demo/bin" --configfile "$root/offline.config" --add-source "$root/packages"
fi
export PATH="$demo/bin:$PATH"
cd "$work"
submitter="$(openssl rand -hex 32)"
manager="$(openssl rand -hex 32)"
author="$(openssl rand -hex 32)"
publisher="$(openssl rand -hex 32)"
finance="$(openssl rand -hex 32)"
PLANT_DRAFTS=1 PLANT_OWNERSHIP=server PLANT_AUTHOR_TOKEN="$author" PLANT_PUBLISHER_TOKEN="$publisher" PLANT_FINANCE_TOKEN="$finance" \
PLANT_OPERATOR_TOKEN="$submitter" PLANT_MANAGER_TOKEN="$manager" \
  dotnet "$root/server/RemotePlant.dll" "$work/state" 0 >address.json 2>server.log &
pid=$!
function stop_remote_plant() {
  kill -TERM "$pid" 2>/dev/null || true
  wait "$pid" 2>/dev/null || true
}
trap stop_remote_plant EXIT
trap 'exit 130' INT TERM
for i in {1..600}; do
  if [[ -s address.json ]] || ! kill -0 "$pid" 2>/dev/null; then break; fi
  sleep 0.1
done
url="$(sed -n 's/^{"url":"\(http:\/\/127\.0\.0\.1:[0-9]*\)"}$/\1/p' address.json)"
if [[ -z "$url" ]]; then
  echo "Could not start the manufacturer. See $work/server.log" >&2
  exit 1
fi
# Scope the profiles to this launch and pass only one identity to each CLI process.
export HOME="$work" DOTNET_CLI_HOME="$work" ELSASCRIPT_TOKEN="$submitter"
elsascript connect "$url" --name plant
if [[ "${1:-}" == "--authoring" ]]; then
  export ELSASCRIPT_TOKEN="$author"
  elsascript pull plant.fulfil --target plant --output Original.elsa
  cp "$root/RemotePlant/Finance.elsa" Proposed.elsa
  echo "The author adds a second approval for orders over EUR 10,000."
  elsascript preview Proposed.elsa --target plant --json >preview.json
  proposal="$(sed -n 's/^{"proposal":"\([a-f0-9]*\)".*/\1/p' preview.json)"
  elsascript proposal "$proposal" --target plant
  echo "Testing six units at EUR 2,000 each against the draft supplier."
  elsascript run --draft --proposal "$proposal" --input '{"order":"trial","units":6}' --target plant --json >draft.json
  trial="$(sed -n 's/^{"run":"\([A-Fa-f0-9]*\)".*/\1/p' draft.json)"
  export ELSASCRIPT_TOKEN="$manager"
  elsascript wait "$trial" --draft --target plant
  elsascript approve "$trial" --draft --target plant
  export ELSASCRIPT_TOKEN="$finance"
  elsascript wait "$trial" --draft --target plant
  elsascript approve "$trial" --draft --target plant
  elsascript wait "$trial" --draft --target plant
  elsascript inspect "$trial" --draft --target plant --json >draft-result.json
  printf 'Publish this tested proposal to the isolated demo plant? [y/N] '
  answer=""
  read -r answer || true
  case "$answer" in
    y|Y|yes|Yes)
      export ELSASCRIPT_TOKEN="$publisher"
      elsascript publish --proposal "$proposal" --target plant
      elsascript audit --target plant
      elsascript pull plant.fulfil --output Published.elsa --target plant
      cmp Published.elsa Proposed.elsa
      echo "The published source matches the tested file." ;;
    *) echo "No publication. Version 1 remains active." ;;
  esac
  echo "Review the files in $work"
  exit 0
fi
elsascript catalog --target plant
elsascript check "$root/Standalone/FulfilOrder.elsa" --target plant
echo
echo 'Submitting six units for PO-1301 as the operator.'
elsascript run plant.fulfil --target plant --input '{"order":"po-1301","units":6}' --key plant-po-1301 --json >start.json
run="$(sed -n 's/.*"run":"\([A-Fa-f0-9]*\)".*/\1/p' start.json)"
elsascript wait "$run" --target plant
echo
echo 'Switching to the manager account for this demonstration.'
export ELSASCRIPT_TOKEN="$manager"
printf 'Approve this simulated order? [y/N] '
answer=""
read -r answer || true
case "$answer" in
  y|Y|yes|Yes) elsascript approve "$run" --target plant ;;
  *) elsascript reject "$run" --target plant ;;
esac
elsascript wait "$run" --target plant
elsascript inspect "$run" --target plant --json >result.json
echo "Full report saved to $work/result.json"
