#!/bin/zsh
set -eu
root="$(cd "$(dirname "$0")" && pwd)"
export ELSA_FEED="$root/packages"
home="$HOME/Library/Application Support/ElsaScript Innovation/0.11"
export PATH="$home/bin:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
if ! command -v dotnet >/dev/null || [[ ! -f "$root/offline.config" || ! -d "$ELSA_FEED" ]]; then
  echo "Install the .NET 10 SDK and open this launcher from the extracted 0.11 kit." >&2
  exit 1
fi
mkdir -p "$home"
cd "$home"
if [[ ! -x "$home/bin/elsascript" ]]; then
  NUGET_PACKAGES="$home/cache" dotnet tool install ElsaScript.Cli --version 0.11.0-innovation \
    --tool-path "$home/bin" --configfile "$root/offline.config" --add-source "$ELSA_FEED"
fi
if [[ ! -e "$home/Samples" ]]; then
  mkdir "$home/Samples"
  cp "$root"/CliSamples/*.elsa "$home/Samples/"
  mkdir "$home/Samples/Plant"
  cp "$root"/CliSamples/Plant/*.json "$home/Samples/Plant/"
  cp -R "$root/CliSamples/Plant/Workflows" "$home/Samples/Plant/"
fi
cd "$home/Samples"
echo "ElsaScript 0.11 · $PWD"
elsascript hello.elsa --input '{"name":"Sipke"}'
cat <<'HELP'

Try a human task or open the editor here
  elsascript approval.elsa --interactive
  elsascript studio --open --write

To try the manufacturer, review Plant/elsascript.json and its lock first.
Restore runs trusted .NET packages with your permissions.
  cd Plant
  elsascript restore --source "$ELSA_FEED" --trust
  elsascript FulfilOrder.elsa --input '{"order":"po-1042","units":6}'
  elsascript studio --open

Open Runs in Studio to approve the order. Ctrl+C stops Studio.
The tool is on PATH in this terminal only. Type exit to leave.
HELP
if [[ -t 0 ]]; then exec /bin/zsh -f -i; fi
