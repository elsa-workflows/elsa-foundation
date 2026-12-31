#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
studio="$(cd ../../../studio && pwd)"
target="${1:-$PWD/bin/site}"
hosting="$studio/src/essentials/Elsa.Studio.Hosting/Client"
"$studio/node_modules/.bin/vite" build client --config client/vite.config.mjs --outDir "$target"
cp "$hosting/src/assets/images/icon.png" "$target/"
for font in inter jetbrains-mono; do
  cp "$hosting/node_modules/@fontsource-variable/$font/LICENSE" "$target/$font-LICENSE.txt"
done
dotnet publish -p:ElsaScriptPinnedRuntime=true -p:ManagePackageVersionsCentrally=false \
  -p:DebugType=none -p:DebugSymbols=false -c Release --no-restore -o "$PWD/bin/publish-browser"
cp -R bin/publish-browser/wwwroot/_framework "$target/"
node portable-assets.mjs "$target/_framework"
