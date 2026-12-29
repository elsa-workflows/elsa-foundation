#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/../../.." && pwd)"
output="${HOST_OUTPUT:-$(mktemp -d "${TMPDIR:-/tmp}/branded-studio.XXXXXX")}"
# Publish the standard host; the application receives its own static assets/configuration.
dotnet publish "$root/studio/src/apps/Elsa.Studio.Workbench.Host/Elsa.Studio.Workbench.Host.csproj" -f net10.0 -o "$output"
mkdir -p "$output/wwwroot/branding"
cp "$root/studio/examples/branded-host/logo.svg" "$output/wwwroot/branding/logo.svg"
cd "$output"
export ASPNETCORE_ENVIRONMENT=Development
export Studio__Branding__ProductName='Northstar Studio'
export Studio__Branding__Subtitle='Automation workspace'
export Studio__Branding__AccentColor='#7a3e9d'
export Studio__Branding__HelpUrl=''
export Studio__Branding__PrivacyUrl=''
export Studio__Branding__LogoUrl='/branding/logo.svg'
export Studio__Branding__FaviconUrl='/branding/logo.svg'
export Studio__BackendBaseUrl="${BACKEND_URL:-https://localhost:7243}"
exec dotnet Elsa.Studio.Workbench.Host.dll --urls "${STUDIO_URL:-http://127.0.0.1:7086}"
