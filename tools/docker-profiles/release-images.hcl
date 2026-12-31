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

target "_foundation" {
  context    = "."
  dockerfile = "hosts/src/Elsa.Foundation.Host/Dockerfile"
  contexts   = merge(DOTNET, { packagefeed = "${INPUTS}/feed" })
  args       = { ELSA_PACKAGE_VERSIONS = PACKAGE_VERSIONS }
}

# Built first, into Docker: the packages of the Essentials image depend on what this image supplies.
target "foundation" {
  inherits = ["_platform", "_foundation"]
  tags     = [SERVER_FOUNDATION]
  output   = ["type=docker"]
}

target "elsa-foundation-host" {
  inherits = ["_release", "_foundation"]
  output   = ["type=oci,dest=${OUTPUT}/elsa-foundation-host.oci.tar"]
}

target "elsa-studio-foundation" {
  inherits   = ["_release"]
  context    = "."
  dockerfile = "studio/src/apps/Elsa.Studio.Foundation.Host/Dockerfile"
  contexts   = DOTNET
  args       = { STUDIO_VERSION = VERSION }
  output     = ["type=oci,dest=${OUTPUT}/elsa-studio-foundation.oci.tar"]
}

target "elsa-essentials-host" {
  inherits = ["_release"]
  context  = "${INPUTS}/server"
  contexts = { "${SERVER_FOUNDATION}" = "target:elsa-foundation-host" }
  args     = { FOUNDATION_IMAGE = SERVER_FOUNDATION }
  network  = "none"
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
