# syntax=docker/dockerfile:1

# =============================================================================
# Elsa.Studio.Workbench.Host production image
#
# Build context MUST be the Elsa Foundation repository root so the Studio host can
# consume its co-located optional modules. Example:
#
#   docker build -f studio/src/apps/Elsa.Studio.Workbench.Host/Dockerfile -t elsa-studio-web:local .
#
# The frontend (React/Vite) assets are generated before this Docker build (by CI or
# by running `pnpm build` locally) under each project's wwwroot. No MSBuild target
# invokes pnpm/vite, so this Dockerfile packages the generated assets without a
# Node/pnpm stage.
# =============================================================================

# ---- Build stage ------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
ARG STUDIO_VERSION=1.0.0

# Copy Studio-owned build configuration first so restore layers cache well. The extension
# projects import these files through their studio-level Directory.Build/Packages wrappers.
COPY studio/Directory.Build.props studio/Directory.Packages.props studio/NuGet.config studio/icon.png ./studio/
COPY studio/Elsa.Studio.slnx ./studio/

# Hosting and its optional administration package use these lightweight Foundation libraries.
# Their shared build/version inputs and compile-only naming analyzer are required in this context too.
COPY Directory.Build.props Directory.Packages.props VersionLines.props PackageVersioning.props PackageRanges.targets .editorconfig ./
COPY eng/public-api/ ./eng/public-api/
COPY tools/Analyzers/ ./tools/Analyzers/
COPY foundation/Modularity/src/Core/ ./foundation/Modularity/src/Core/
COPY foundation/Modularity/src/Nuplane/ ./foundation/Modularity/src/Nuplane/
COPY foundation/Preferences/src/Core/ ./foundation/Preferences/src/Core/
COPY foundation/Events/src/ ./foundation/Events/src/
COPY foundation/Identity/src/Core/ ./foundation/Identity/src/Core/
COPY foundation/Pipelines/src/Core/ ./foundation/Pipelines/src/Core/
COPY foundation/Primitives/src/Primitives/ ./foundation/Primitives/src/Primitives/
COPY foundation/Tasks/src/Core/ ./foundation/Tasks/src/Core/
COPY foundation/Serialization/src/Core/ ./foundation/Serialization/src/Core/
COPY foundation/Api/src/AspNetCore/ ./foundation/Api/src/AspNetCore/

# Copy the Studio host and shared modules.
COPY studio/src/ ./studio/src/

# Copy only the optional Studio modules consumed by the host, not every Foundation extension.
COPY modules/Agent/studio/ ./modules/Agent/studio/
COPY modules/Attention/studio/ ./modules/Attention/studio/
COPY modules/ConsoleStream/studio/ ./modules/ConsoleStream/studio/
COPY modules/Connections/studio/ ./modules/Connections/studio/
COPY modules/Dashboard/studio/ ./modules/Dashboard/studio/
COPY modules/Decisions/studio/ ./modules/Decisions/studio/
COPY modules/Diagnostics.OpenTelemetry/studio/ ./modules/Diagnostics.OpenTelemetry/studio/
COPY modules/Diagnostics.StructuredLogs/studio/ ./modules/Diagnostics.StructuredLogs/studio/
COPY modules/Elsa3/studio/ ./modules/Elsa3/studio/
COPY modules/ExpressionEditors.JavaScript/studio/ ./modules/ExpressionEditors.JavaScript/studio/
COPY modules/ExpressionEditors.Liquid/studio/ ./modules/ExpressionEditors.Liquid/studio/
COPY modules/ExtensionBuilder/studio/ ./modules/ExtensionBuilder/studio/
COPY modules/FeatureManagement/studio/ ./modules/FeatureManagement/studio/
COPY modules/Identity/studio/ ./modules/Identity/studio/
COPY modules/Secrets/studio/ ./modules/Secrets/studio/
COPY modules/UserTasks/studio/ ./modules/UserTasks/studio/
COPY modules/AI/studio/ ./modules/AI/studio/
COPY modules/Workflows/studio/ ./modules/Workflows/studio/
COPY modules/Workflows.Dashboard/studio/ ./modules/Workflows.Dashboard/studio/

# Fail the image build clearly if the frontend build was skipped. The generated
# wwwroot files are intentionally ignored by Git, so this protects both CI and
# local Docker builds from publishing an assetless image that returns 404 at `/`.
RUN test -f studio/src/essentials/Elsa.Studio.Hosting/wwwroot/studio/index.html

# Restore and publish only the web host; project references are pulled in transitively.
#
# The Studio props allow NU1603 when a transitive preview dependency is unavailable
# and NuGet resolves a newer version.
RUN dotnet restore studio/src/apps/Elsa.Studio.Workbench.Host/Elsa.Studio.Workbench.Host.csproj \
        --configfile studio/NuGet.config \
        -p:Version=$STUDIO_VERSION
RUN dotnet publish studio/src/apps/Elsa.Studio.Workbench.Host/Elsa.Studio.Workbench.Host.csproj \
        -c Release \
        --no-restore \
        -p:Version=$STUDIO_VERSION \
        -o /app/publish

# ---- Runtime stage ----------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# Kestrel listens on 8080 (the aspnet base image default).
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish ./

# Nuplane persists reconciliation state under the content root (/app/.nuplane) and the
# directory feed folder (/app/packages) is watched at runtime, so the non-root runtime
# user needs write access to the app directory. /app/packages can optionally be replaced
# with a volume mount.
RUN mkdir -p /app/packages && chown -R $APP_UID:$APP_UID /app

# Run as the non-root user provided by the base image.
USER $APP_UID

ENTRYPOINT ["dotnet", "Elsa.Studio.Workbench.Host.dll"]
