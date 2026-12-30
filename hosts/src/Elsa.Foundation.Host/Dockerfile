# syntax=docker/dockerfile:1.26
# =============================================================================
# Elsa.Foundation.Host container image (minimal Nuplane + CShells host).
#
# Build context MUST be the repository root, because restore relies on repo-root
# configuration (Directory.Build.props, Directory.Packages.props, NuGet.config).
# Every feature still arrives at runtime as a .nupkg through the Nuplane
# directory feed at /app/packages. The host has one compile-time infrastructure
# reference for shared endpoint metadata, plus Line A, the cross-cutting
# contract projects every host shares with every feature (ADR 0067, #2126), plus
# the cluster membership it composes on its own container, whose contracts
# (Elsa.Cluster.Core, Elsa.Persistence.Schema) it shares too (#2143), and the
# opt-in EF membership provider with EF Core and the four engines (#2151), and
# the opt-in host module-management endpoints from Elsa.Modularity.Api (#5386) —
# none of which brings a feature implementation into this host — so its
# project and their sources must also be present in the Docker build context.
# Example:
#
#   docker build -f hosts/src/Elsa.Foundation.Host/Dockerfile \
#                -t elsa-foundation-host:local-<sha> .
#
# Runtime configuration is supplied via environment variables (standard .NET
# double-underscore layering, e.g. Elsa__ModuleManagement__ApiKey) and an
# optional mounted shells.json at /app/shells.json.
# =============================================================================

# ---- Build stage ------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Repo-root build configuration first, so the restore layer caches well.
# Directory.Packages.props carries central (and transitively pinned) versions;
# NuGet.config carries the feed list + packageSourceMapping, so restore is fully
# self-contained and needs no user-level NuGet config. *.props and *.targets rather
# than names, because Directory.Build.props imports sibling root files and restore
# ignores a missing import -- see the same step in the Workbench Dockerfile.
# .editorconfig carries the naming analyzer's per-domain retired terms, so the image compiles under the same
# naming rules as CI.
COPY *.props *.targets .editorconfig NuGet.config ./

# Restore inputs: the host, its shared endpoint-metadata project, Line A, its cluster membership, the EF closure that membership's
# durable provider carries (Elsa.Persistence.EntityFrameworkCore plus the EF Core packages, #2151), its Data Protection key store,
# which carries the same closure (#2191), and the computed-production-settings
# swap Elsa.Foundation.Host.csproj imports from hosts/src/ (shared with Elsa.Workbench.Host.csproj, #2126) -- MSBuild
# treats a missing <Import> as an error, not a no-op the way it does for the root files above, so this one has
# to be copied before restore too, or restore fails outright with MSB4019 rather than silently.
# Each project comes with its committed NuGet lock file, and both restores below are locked (#2122): they
# restore exactly the versions those files name, and fail when one no longer matches its project or names a
# version the feed no longer has. A project whose lock file is missing would restore unlocked without a word,
# which is why HostEndpointMetadataTests requires each one here. See docs/reference/nuget-lock-files.md.
COPY hosts/src/ComputedProductionSettings.targets hosts/src/
COPY hosts/src/Elsa.Foundation.Host/Elsa.Foundation.Host.csproj hosts/src/Elsa.Foundation.Host/packages.lock.json hosts/src/Elsa.Foundation.Host/
COPY foundation/Api/src/AspNetCore/Elsa.Api.AspNetCore.csproj foundation/Api/src/AspNetCore/packages.lock.json foundation/Api/src/AspNetCore/
COPY foundation/Cluster/src/Core/Elsa.Cluster.Core.csproj foundation/Cluster/src/Core/packages.lock.json foundation/Cluster/src/Core/
COPY foundation/Cluster/src/EntityFrameworkCore/Elsa.Cluster.EntityFrameworkCore.csproj foundation/Cluster/src/EntityFrameworkCore/packages.lock.json foundation/Cluster/src/EntityFrameworkCore/
COPY foundation/Cluster/src/InProcess/Elsa.Cluster.InProcess.csproj foundation/Cluster/src/InProcess/packages.lock.json foundation/Cluster/src/InProcess/
COPY foundation/Cluster/src/Readability/Elsa.Cluster.Readability.csproj foundation/Cluster/src/Readability/packages.lock.json foundation/Cluster/src/Readability/
COPY foundation/Events/src/Core/Elsa.Events.Core.csproj foundation/Events/src/Core/packages.lock.json foundation/Events/src/Core/
COPY foundation/Expressions/src/Core/Elsa.Expressions.Core.csproj foundation/Expressions/src/Core/packages.lock.json foundation/Expressions/src/Core/
COPY foundation/DataProtection/src/EntityFrameworkCore/Elsa.Foundation.DataProtection.EntityFrameworkCore.csproj foundation/DataProtection/src/EntityFrameworkCore/packages.lock.json foundation/DataProtection/src/EntityFrameworkCore/
COPY foundation/Hosting/src/Elsa.Foundation.Hosting/Elsa.Foundation.Hosting.csproj foundation/Hosting/src/Elsa.Foundation.Hosting/packages.lock.json foundation/Hosting/src/Elsa.Foundation.Hosting/
COPY foundation/Hosting/src/Metrics/Elsa.Foundation.Hosting.Metrics.csproj foundation/Hosting/src/Metrics/packages.lock.json foundation/Hosting/src/Metrics/
COPY foundation/Identity/src/Core/Elsa.Foundation.Identity.Core.csproj foundation/Identity/src/Core/packages.lock.json foundation/Identity/src/Core/
COPY foundation/Identity/src/Elsa.Foundation.Identity/Elsa.Foundation.Identity.csproj foundation/Identity/src/Elsa.Foundation.Identity/packages.lock.json foundation/Identity/src/Elsa.Foundation.Identity/
COPY modules/Identity/src/OpenIddict/EntityFrameworkCore/Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore.csproj modules/Identity/src/OpenIddict/EntityFrameworkCore/packages.lock.json modules/Identity/src/OpenIddict/EntityFrameworkCore/
COPY foundation/Locking/src/Core/Elsa.Locking.Core.csproj foundation/Locking/src/Core/packages.lock.json foundation/Locking/src/Core/
COPY foundation/Mediator/src/Core/Elsa.Mediator.Core.csproj foundation/Mediator/src/Core/packages.lock.json foundation/Mediator/src/Core/
COPY foundation/Modularity/src/Api/Elsa.Modularity.Api.csproj foundation/Modularity/src/Api/packages.lock.json foundation/Modularity/src/Api/
COPY foundation/Modularity/src/Core/Elsa.Modularity.Core.csproj foundation/Modularity/src/Core/packages.lock.json foundation/Modularity/src/Core/
COPY foundation/Modularity/src/EntityFrameworkCore/Elsa.Modularity.EntityFrameworkCore.csproj foundation/Modularity/src/EntityFrameworkCore/packages.lock.json foundation/Modularity/src/EntityFrameworkCore/
COPY foundation/Modularity/src/Nuplane/Elsa.Modularity.Nuplane.csproj foundation/Modularity/src/Nuplane/packages.lock.json foundation/Modularity/src/Nuplane/
COPY foundation/Persistence/src/EntityFrameworkCore/Elsa.Persistence.EntityFrameworkCore.csproj foundation/Persistence/src/EntityFrameworkCore/packages.lock.json foundation/Persistence/src/EntityFrameworkCore/
COPY foundation/Persistence/src/AzureIdentity/Elsa.Persistence.AzureIdentity.csproj foundation/Persistence/src/AzureIdentity/packages.lock.json foundation/Persistence/src/AzureIdentity/
COPY foundation/Persistence/src/Core/Elsa.Persistence.Core.csproj foundation/Persistence/src/Core/packages.lock.json foundation/Persistence/src/Core/
COPY foundation/Persistence/src/Schema/Elsa.Persistence.Schema.csproj foundation/Persistence/src/Schema/packages.lock.json foundation/Persistence/src/Schema/
COPY foundation/Pipelines/src/Core/Elsa.Pipelines.Core.csproj foundation/Pipelines/src/Core/packages.lock.json foundation/Pipelines/src/Core/
COPY foundation/Primitives/src/Primitives/Elsa.Primitives.csproj foundation/Primitives/src/Primitives/packages.lock.json foundation/Primitives/src/Primitives/
COPY foundation/Serialization/src/Core/Elsa.Serialization.Core.csproj foundation/Serialization/src/Core/packages.lock.json foundation/Serialization/src/Core/
COPY foundation/Tasks/src/Core/Elsa.Tasks.Core.csproj foundation/Tasks/src/Core/packages.lock.json foundation/Tasks/src/Core/
# The migration tool, which the image carries so that the same image applies its own migrations.
COPY hosts/src/Cli/Elsa.Cli/Elsa.Cli.csproj hosts/src/Cli/Elsa.Cli/packages.lock.json hosts/src/Cli/Elsa.Cli/
COPY hosts/src/Cli/Worker/Elsa.Cli.Worker.csproj hosts/src/Cli/Worker/packages.lock.json hosts/src/Cli/Worker/
COPY foundation/Modularity/src/Planning/Elsa.Modularity.Planning.csproj foundation/Modularity/src/Planning/packages.lock.json foundation/Modularity/src/Planning/
# The naming analyzer every production project compiles with: Directory.Build.props adds it to the host and each
# project above, so it restores with them, and a build without it fails (ELSABUILD001).
COPY tools/Analyzers/Elsa.Architecture.Analyzers.csproj tools/Analyzers/packages.lock.json tools/Analyzers/
# NU1603: tolerate a restore-only warning when a transitive preview dependency
# resolves to a newer available version; does not relax real code warnings.
RUN dotnet restore hosts/src/Elsa.Foundation.Host/Elsa.Foundation.Host.csproj --locked-mode -p:WarningsNotAsErrors=NU1603 \
    && dotnet restore hosts/src/Cli/Elsa.Cli/Elsa.Cli.csproj --locked-mode -p:WarningsNotAsErrors=NU1603

# Now the host and shared infrastructure sources.
COPY hosts/src/Elsa.Foundation.Host/ hosts/src/Elsa.Foundation.Host/
COPY hosts/src/Cli/Elsa.Cli/ hosts/src/Cli/Elsa.Cli/
COPY hosts/src/Cli/Worker/ hosts/src/Cli/Worker/
COPY foundation/Api/src/AspNetCore/ foundation/Api/src/AspNetCore/
COPY foundation/Cluster/src/Core/ foundation/Cluster/src/Core/
COPY foundation/Cluster/src/EntityFrameworkCore/ foundation/Cluster/src/EntityFrameworkCore/
COPY foundation/Cluster/src/InProcess/ foundation/Cluster/src/InProcess/
COPY foundation/Cluster/src/Readability/ foundation/Cluster/src/Readability/
COPY foundation/Events/src/Core/ foundation/Events/src/Core/
COPY foundation/Expressions/src/Core/ foundation/Expressions/src/Core/
COPY foundation/DataProtection/src/EntityFrameworkCore/ foundation/DataProtection/src/EntityFrameworkCore/
COPY foundation/Hosting/src/Elsa.Foundation.Hosting/ foundation/Hosting/src/Elsa.Foundation.Hosting/
COPY foundation/Hosting/src/Metrics/ foundation/Hosting/src/Metrics/
COPY foundation/Identity/src/Core/ foundation/Identity/src/Core/
COPY foundation/Identity/src/Elsa.Foundation.Identity/ foundation/Identity/src/Elsa.Foundation.Identity/
COPY modules/Identity/src/OpenIddict/EntityFrameworkCore/ modules/Identity/src/OpenIddict/EntityFrameworkCore/
COPY foundation/Locking/src/Core/ foundation/Locking/src/Core/
COPY foundation/Mediator/src/Core/ foundation/Mediator/src/Core/
COPY foundation/Modularity/src/Api/ foundation/Modularity/src/Api/
COPY foundation/Modularity/src/Core/ foundation/Modularity/src/Core/
COPY foundation/Modularity/src/EntityFrameworkCore/ foundation/Modularity/src/EntityFrameworkCore/
COPY foundation/Modularity/src/Nuplane/ foundation/Modularity/src/Nuplane/
COPY foundation/Modularity/src/Planning/ foundation/Modularity/src/Planning/
COPY foundation/Persistence/src/EntityFrameworkCore/ foundation/Persistence/src/EntityFrameworkCore/
COPY foundation/Persistence/src/AzureIdentity/ foundation/Persistence/src/AzureIdentity/
COPY foundation/Persistence/src/Core/ foundation/Persistence/src/Core/
COPY foundation/Persistence/src/Schema/ foundation/Persistence/src/Schema/
COPY foundation/Pipelines/src/Core/ foundation/Pipelines/src/Core/
COPY foundation/Primitives/src/Primitives/ foundation/Primitives/src/Primitives/
COPY foundation/Serialization/src/Core/ foundation/Serialization/src/Core/
COPY foundation/Tasks/src/Core/ foundation/Tasks/src/Core/
COPY eng/public-api/ ./eng/public-api/
COPY tools/Analyzers/ tools/Analyzers/

# Package versions (ADR 0067, spec 150, #2084, #2126). Release images passes
# ELSA_PACKAGE_VERSIONS: the pack-properties file the version calculator writes for this
# commit, gzipped and base64-encoded onto one line, because the builder takes build args
# one per line. Both commands below read it through -p:CustomBeforeDirectoryBuildProps,
# which gives every Elsa assembly, and every Elsa package in the deps.json, the version
# the feed carries, and makes Elsa.Foundation.Host.csproj ship
# ComputedVersions/appsettings.Production.json, which declares the Line A shares
# and the host-composed ones (the cluster contracts, Elsa.Persistence.EntityFrameworkCore and the EF Core packages) host-provided. The restore has to see it too: deps.json takes a project reference's
# version from the restore, not the build, so a publish alone would stamp the assemblies
# and still record the dev versions. The restore above stays free of it and keeps its
# cache; this one rewrites the assets file from the packages that stage downloaded, and
# once Elsa has a stable release also downloads it for the packages being published.
#
# Left at its default, source-build, the image is built as a source build: dev versions
# and the committed appsettings.Production.json, which leaves the Elsa shares
# undeclared, since every feed package's range excludes a dev version. That is what
# `docker build` does directly. An empty value is refused: it is what the workflow passes
# when it lost the versions, and building on would ship an image that looks right and
# checks nothing.
ARG ELSA_PACKAGE_VERSIONS=source-build

RUN set -- \
    && case "$ELSA_PACKAGE_VERSIONS" in \
        source-build) ;; \
        "") echo "ELSA_PACKAGE_VERSIONS is empty. Pass the computed versions, or leave it unset for a source build." >&2; exit 1 ;; \
        *) mkdir -p /tmp/elsa \
            && printf '%s' "$ELSA_PACKAGE_VERSIONS" | base64 -d | gunzip > /tmp/elsa/package-versions.props \
            && set -- -p:CustomBeforeDirectoryBuildProps=/tmp/elsa/package-versions.props ;; \
    esac \
    && dotnet restore hosts/src/Elsa.Foundation.Host/Elsa.Foundation.Host.csproj --locked-mode -p:WarningsNotAsErrors=NU1603 "$@" \
    && dotnet publish hosts/src/Elsa.Foundation.Host/Elsa.Foundation.Host.csproj -c Release --no-restore -p:WarningsNotAsErrors=NU1603 "$@" -o /app/publish \
    && dotnet restore hosts/src/Cli/Elsa.Cli/Elsa.Cli.csproj --locked-mode -p:WarningsNotAsErrors=NU1603 "$@" \
    && dotnet publish hosts/src/Cli/Elsa.Cli/Elsa.Cli.csproj -c Release --no-restore -p:WarningsNotAsErrors=NU1603 "$@" -o /opt/dotnet-elsa

# ---- Default packages -------------------------------------------------------
# Release images passes the packages of the run as the build context `packagefeed`, with the NuGet.config that restores
# from it. The host then downloads the packages of its default shell at exactly those versions. Without that context the
# image has no default packages: a commit can't name versions that are published after it.
FROM scratch AS packagefeed

FROM build AS packages
WORKDIR /opt/elsa-profile
COPY docker/profiles/profile_inputs.py docker/profiles/foundation/pin.py docker/profiles/foundation/packages.txt ./
COPY docker/profiles/packs/ packs/
RUN --mount=type=bind,from=packagefeed,target=/package-feed \
    if [ -f /package-feed/NuGet.config ]; then \
        apt-get update && apt-get install -y --no-install-recommends python3 \
        && python3 pin.py --packages packages.txt --packs packs --versions /tmp/elsa/package-versions.props \
            --host /app/publish --nuget-config /package-feed/NuGet.config; \
    else \
        echo '{}' > /app/publish/package-versions.json; \
    fi

# ---- Runtime stage ----------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
LABEL io.valenceworks.image-profile.contract="1" \
      io.valenceworks.image-profile.deps="/app/Elsa.Foundation.Host.deps.json" \
      io.valenceworks.image-profile.tfm="net10.0" \
      io.valenceworks.image-profile.versions="/app/package-versions.json"

# curl gives the container a self-contained HTTP healthcheck (aspnet base ships none).
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl tini \
    && rm -rf /var/lib/apt/lists/*

# Kestrel listens on 8080 (aspnet base default).
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=packages /app/publish ./

# `docker run --entrypoint dotnet-elsa` migrates the databases for this image, so the tool can't be of another version.
COPY --from=build /opt/dotnet-elsa /opt/dotnet-elsa
RUN ln -s /opt/dotnet-elsa/Elsa.Cli /usr/local/bin/dotnet-elsa

# Runtime write locations under the content root:
#   /app/packages   Nuplane directory feed (watched; mount a volume here to drop .nupkg files)
#   /app/.nuplane   Nuplane reconciliation state
# The non-root runtime user needs write access to them. The Data Protection key ring is not among them: unless
# Elsa:DataProtection:EntityFrameworkCore:Enabled keeps it in the platform database, ASP.NET Core keeps it in the
# runtime user's home directory, which no volume covers, so a recreated container signs everyone out
# (docs/docker.md, "Data Protection keys").
RUN mkdir -p /app/packages /app/.nuplane /app/data && chown -R $APP_UID:$APP_UID /app

# Liveness probe (process up + Kestrel serving). Deliberately /health/live, NOT
# /health/ready: readiness reports 503 while a shell is (re)activating, which is a
# normal transient state during a feed reconcile — it must not mark the container
# unhealthy.
HEALTHCHECK --interval=15s --timeout=3s --start-period=20s --retries=10 \
    CMD curl -fsS http://localhost:8080/health/live || exit 1

USER $APP_UID

# tini is PID 1 so a fatal startup error exits the container instead of hanging it (#2128). #2084 measured it:
# with `dotnet` as PID 1, the container did not exit for over 10 minutes after a fatal startup exception; under an
# init it exited 134 in about 2 seconds. tini also forwards SIGTERM to dotnet and reaps child processes.
ENTRYPOINT ["tini", "--", "dotnet", "Elsa.Foundation.Host.dll"]
