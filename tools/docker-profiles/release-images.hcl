# The four images of a release, for one platform. release_images.py writes INPUTS and sets every variable.
# A base image reaches the images built on it as a Bake target, so they share its layers and nothing is pulled from or
# pushed to a registry.

variable "PLATFORM" {}
variable "VERSION" {}
variable "COMMIT" {}
variable "PACKAGE_VERSIONS" {}
variable "INPUTS" {}
variable "OUTPUT" {}
variable "SDK_IMAGE" {}
variable "ASPNET_IMAGE" {}

SERVER_FOUNDATION = "elsaworkflows/elsa-foundation-host:${VERSION}"
STUDIO_FOUNDATION = "elsaworkflows/elsa-studio-foundation:${VERSION}"
DOTNET = {
  "mcr.microsoft.com/dotnet/sdk:10.0"    = "docker-image://${SDK_IMAGE}"
  "mcr.microsoft.com/dotnet/aspnet:10.0" = "docker-image://${ASPNET_IMAGE}"
}

group "default" {
  targets = ["elsa-foundation-host", "elsa-studio-foundation", "elsa-essentials-host", "elsa-studio"]
}

target "_platform" {
  platforms = [PLATFORM]
}

target "_release" {
  inherits = ["_platform"]
  attest   = ["type=provenance,mode=max", "type=sbom"]
  labels = {
    "org.opencontainers.image.revision" = COMMIT
    "org.opencontainers.image.version"  = VERSION
  }
}

target "elsa-foundation-host" {
  inherits   = ["_release"]
  context    = "."
  dockerfile = "hosts/src/Elsa.Foundation.Host/Dockerfile"
  contexts   = merge(DOTNET, { packagefeed = "${INPUTS}/feed" })
  args       = { ELSA_PACKAGE_VERSIONS = PACKAGE_VERSIONS }
  output     = ["type=oci,dest=${OUTPUT}/elsa-foundation-host.oci.tar"]
}

target "elsa-studio-foundation" {
  inherits   = ["_release"]
  context    = "."
  dockerfile = "studio/src/apps/Elsa.Studio.Foundation.Host/Dockerfile"
  contexts   = DOTNET
  args       = { STUDIO_VERSION = VERSION }
  output     = ["type=oci,dest=${OUTPUT}/elsa-studio-foundation.oci.tar"]
}

target "profile-builder" {
  inherits   = ["_platform"]
  context    = "."
  dockerfile = "docker/profiles/builder.Dockerfile"
  contexts   = merge(DOTNET, { "${SERVER_FOUNDATION}" = "target:elsa-foundation-host", versions = "${INPUTS}/versions" })
  args       = { FOUNDATION_IMAGE = SERVER_FOUNDATION }
}

target "_essentials" {
  context = "${INPUTS}/server"
  contexts = {
    "${SERVER_FOUNDATION}" = "target:elsa-foundation-host"
    profile-builder-image  = "target:profile-builder"
    packagefeed            = "${INPUTS}/feed"
  }
  args = { FOUNDATION_IMAGE = SERVER_FOUNDATION, PROFILE_BUILDER_IMAGE = "profile-builder-image" }
}

# Resolved first: the image build takes its package locks from the context.
target "locks" {
  inherits = ["_platform", "_essentials"]
  target   = "locks"
  output   = ["type=local,dest=${INPUTS}/server"]
}

target "elsa-essentials-host" {
  inherits = ["_release", "_essentials"]
  output   = ["type=oci,dest=${OUTPUT}/elsa-essentials-host.oci.tar"]
}

target "elsa-studio" {
  inherits = ["_release"]
  context  = "${INPUTS}/studio"
  contexts = { "${STUDIO_FOUNDATION}" = "target:elsa-studio-foundation" }
  args     = { FOUNDATION_IMAGE = STUDIO_FOUNDATION }
  network  = "none"
  output   = ["type=oci,dest=${OUTPUT}/elsa-studio.oci.tar"]
}
