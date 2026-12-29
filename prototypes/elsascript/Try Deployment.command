#!/bin/zsh
set -eu
cd -- "${0:A:h}"
export PATH="/usr/local/share/dotnet:$HOME/.dotnet:$PATH"
workspace="$HOME/Library/Application Support/ElsaScript Innovation/0.10/Deployment"
proof="./evidence/deployment"
if [[ ! -f "$proof/release.elsabundle" || ! -f ./ElsaScript.Studio.dll ]]; then
    echo "Use the runnable 0.9 kit, or follow the source instructions in Upgrades.md."
    exit 1
fi
mkdir -p "$workspace"
digest=$(<"$proof/sha256.txt")
if [[ ! -d "$workspace/.elsa-runtime" ]]; then
    dotnet ./ElsaScript.InvoiceHost.dll deploy "$workspace/.elsa-runtime" "$proof/release.elsabundle" "$digest"
fi
echo "Open Publications, select a release and choose Run published. Approve the local checks."
echo "This workspace contains installed workflows and no source files. Press Control+C to stop."
exec dotnet ./ElsaScript.Studio.dll --host "$workspace" --open
