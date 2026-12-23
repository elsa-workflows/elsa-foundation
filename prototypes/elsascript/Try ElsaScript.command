#!/bin/zsh
set -eu
cd -- "${0:A:h}"
if ! command -v dotnet >/dev/null 2>&1; then
    export PATH="/usr/local/share/dotnet:$HOME/.dotnet:$PATH"
fi
if [[ -f elsascript-cli.dll ]]; then
    exec dotnet ./elsascript-cli.dll try "$@"
fi
exec dotnet run --project Runner -- try "$@"
