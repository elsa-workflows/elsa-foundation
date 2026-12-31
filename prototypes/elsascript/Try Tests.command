#!/bin/zsh
set -euo pipefail
umask 077
root="$(cd "$(dirname "$0")" && pwd)"
export PATH="/usr/local/share/dotnet:/opt/homebrew/bin:/usr/local/bin:$PATH"
if ! command -v dotnet >/dev/null || [[ ! -f "$root/packages/ElsaScript.Cli.0.15.0-innovation.nupkg" ]]; then
  echo "Install the .NET 10 SDK and launch this from the extracted ElsaScript 0.15 kit." >&2
  exit 1
fi
demo="$HOME/Library/Application Support/ElsaScript Innovation/0.15/Tests"
mkdir -p "$demo"
export DOTNET_CLI_HOME="$demo" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
cd "$demo"
if [[ ! -x "$demo/bin/elsascript" ]]; then
  NUGET_PACKAGES="$demo/cache" dotnet tool install ElsaScript.Cli --version 0.15.0-innovation \
    --tool-path "$demo/bin" --configfile "$root/offline.config" --add-source "$root/packages"
fi
work="$(mktemp -d "$demo/Order.XXXXXXXX")"
cp "$root/RemotePlant/Finance.elsa" "$root/RemotePlant/Finance.tests.json" "$work/"
cd "$work"
echo "ElsaScript 0.15 · Finance scenarios"
echo "This example loads the three bundled manufacturer packages and simulates all external calls."
echo "Your working copy is in $work"
cli="$demo/bin/elsascript"
"$cli" restore Finance.elsa --source "$root/packages" --trust
"$cli" test Finance.elsa
echo
echo "One day for finance and three seconds for a retry, on a virtual clock"
"$cli" test Finance.elsa --case retry --trace
if [[ -t 0 ]]; then
  printf '\nPause at the first supplier call? [y/N] '
  read -r answer || exit 0
  if [[ "$answer" == [Yy] ]]; then
    "$cli" test Finance.elsa --case retry --break placeOrder
  fi
fi
