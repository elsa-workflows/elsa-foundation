#!/bin/zsh
set -eu
root="$(cd "$(dirname "$0")" && pwd)"
export ELSA_FEED="$root/packages"
export ELSASCRIPT_SOURCE="$ELSA_FEED"
home="$HOME/Library/Application Support/ElsaScript Innovation/0.12"
export PATH="$home/bin:/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
if ! command -v dotnet >/dev/null || [[ ! -f "$root/offline.config" || ! -d "$ELSA_FEED" ]]; then
  echo "Install the .NET 10 SDK and open this launcher from the extracted 0.12 kit." >&2
  exit 1
fi
mkdir -p "$home"
cd "$home"
if [[ ! -x "$home/bin/elsascript" ]]; then
  NUGET_PACKAGES="$home/cache" dotnet tool install ElsaScript.Cli --version 0.12.0-innovation \
    --tool-path "$home/bin" --configfile "$root/offline.config" --add-source "$ELSA_FEED"
fi
if [[ ! -e "$home/Samples" ]]; then
  mkdir "$home/Samples"
  cp "$root"/CliSamples/*.elsa "$home/Samples/"
  mkdir "$home/Samples/Plant" "$home/Samples/Standalone"
  cp "$root"/Standalone/*.elsa "$home/Samples/Standalone/"
  cp "$root"/CliSamples/Plant/*.json "$home/Samples/Plant/"
  cp -R "$root/CliSamples/Plant/Workflows" "$home/Samples/Plant/"
fi
cd "$home/Samples/Standalone"
echo "ElsaScript 0.12 · $PWD"
elsascript requirements FulfilOrder.elsa
cat <<'HELP'

Start a production order. Review the local feed and trust prompt first.
Packages run with your permissions. The supplier is simulated.
  elsascript FulfilOrder.elsa --input '{"order":"po-1201","units":6}'
  elsascript studio FulfilOrder.elsa --open --write

Choose Runs in Studio to approve the order. Ctrl+C stops Studio.
To authorize automatic installation of this exact configuration in fresh folders
  elsascript restore FulfilOrder.elsa --trust --remember --lock
To revoke automatic installation
  elsascript forget FulfilOrder.elsa

For an independent shipping quote
  elsascript Shipping.elsa

Run management accepts --file FulfilOrder.elsa when both files have been used.
For the earlier examples, cd .. and run elsascript hello.elsa --input '{"name":"Sipke"}'
The tool is on PATH in this terminal only. Type exit to leave.
HELP
if [[ -t 0 ]]; then exec /bin/zsh -f -i; fi
