#!/bin/zsh
set -eu
cd -- "${0:A:h}"
export PATH="/usr/local/share/dotnet:$HOME/.dotnet:$PATH"
if [[ -f ElsaScript.Studio.dll ]]; then
    exec dotnet ./ElsaScript.Studio.dll --folder ./Demo/Workflows --write --open
fi
exec dotnet ./Studio/bin/Release/net10.0/ElsaScript.Studio.dll --folder ./Demo/Workflows --write --open
