#!/bin/zsh
set -eu
cd -- "${0:A:h}"
export PATH="/usr/local/share/dotnet:$HOME/.dotnet:$PATH"
exec python3 invoice.py --studio
