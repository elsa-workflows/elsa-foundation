#!/bin/zsh
set -eu
cd -- "${0:A:h}"
export PATH="/usr/local/share/dotnet:$HOME/.dotnet:$PATH"
base="$HOME/Library/Application Support/ElsaScript Innovation/0.10"
state="$base/Plant"
if [[ ! -f v1/Manufacturer.dll || ! -f v2/Manufacturer.dll ]]; then
    echo "Use the extracted 0.10 kit or follow Embedding.md to build both application versions."
    exit 1
fi
mkdir -p "$base"
if [[ ! -d "$state" ]]; then
    if ! mkdir "$base/.preparing" 2>/dev/null; then
        echo "Another first launch may still be preparing the plant. See Embedding.md for recovery."
        exit 1
    fi
    trap 'rmdir "$base/.preparing"' EXIT
    stage=$(mktemp -d "$base/Preparing.XXXXXXXX")
    echo "Installing the original production workflow..."
    dotnet v1/Manufacturer.dll deploy "$stage" >/dev/null
    echo "Leaving po-1041 at manager approval..."
    dotnet v1/Manufacturer.dll order "$stage" po-1041 5 >/dev/null
    echo "Upgrading the plant to the second sourcing policy..."
    dotnet v2/Manufacturer.dll deploy "$stage" >/dev/null
    mv "$stage" "$state"
    rmdir "$base/.preparing"
    trap - EXIT
fi
echo "Choose Runs to approve po-1041, then Back to editor and Run published for po-1042."
echo "This local workspace retains your orders. Use one window at a time. Press Control+C to stop."
exec dotnet v2/Manufacturer.dll studio "$state" --open
