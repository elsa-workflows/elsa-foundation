#!/bin/zsh
set -eu
cd -- "${0:A:h}"
export PATH="/usr/local/share/dotnet:$HOME/.dotnet:$PATH"
workspace="$HOME/Library/Application Support/ElsaScript Innovation/0.10/Workflows"
if [[ ! -d "$workspace" ]]; then
    mkdir -p "${workspace:h}"
    cp -R ./Demo/Connected "$workspace"
    cp ./Demo/Upgrades/*.elsa "$workspace/"
    cp ./Demo/Versioned/CheckPlatforms.elsa "$workspace/"
    cp ./Demo/Versioned/Release.elsa "$workspace/VersionedRelease.elsa"
fi
echo "Local scripts and Elsa state are in $workspace"
echo "Use Control+C to stop the host. Open this launcher again to resume."
app=./ElsaScript.Studio.dll
[[ -f "$app" ]] || app=./Studio/bin/Release/net10.0/ElsaScript.Studio.dll
exec dotnet "$app" --host "$workspace" --write --open
