#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
studio="$(cd ../../../studio && pwd)"
pnpm --dir "$studio" install --frozen-lockfile
pnpm --dir "$studio" --filter @elsa-workflows/studio-web build
# Reuse this checkout's Studio packages and shared vendor versions. Leave the GA workspace unmodified.
if [[ ! -e node_modules ]]; then
    ln -s ../../../studio/node_modules node_modules
fi
if [[ ! -e Client/node_modules ]]; then
    ln -s ../../../../studio/src/essentials/Elsa.Studio.Hosting/Client/node_modules Client/node_modules
fi
"$studio/node_modules/.bin/tsc" -p Client
"$studio/node_modules/.bin/vite" build Client --config Client/vite.config.ts
dotnet restore ../Playground --locked-mode
dotnet build ../Playground -c Release --no-restore
