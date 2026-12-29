# Studio Essentials image profile

This profile derives from the Studio Foundation image. It applies the Studio Essentials settings and shell composition, and bakes the Studio modules listed in [packages.txt](packages.txt) as NuGet archives.
With the Essentials server, the bundled User Tasks module provides the task inbox and reusable form authoring.
When running the pair in Docker, set `Studio__BackendBaseUrl` to the server URL the browser can reach. Set
`Studio__BackendServerBaseUrl` to the server's Docker network URL for Studio's server-side session checks.

Use the Studio package build artifact and Foundation image from the same version. From the repository root, generate a standalone Docker build context and build the image.

```sh
version=4.0.0-preview.1234.1
context=$(mktemp -d)/essentials
python3 studio/docker/profiles/essentials/prepare.py /path/to/studio/nuget \
  --version "$version" --output "$context"
docker build --build-arg "STUDIO_VERSION=$version" -t elsa-studio-essentials:local "$context"
```

For a local Foundation build, pass its exact `FOUNDATION_IMAGE` reference as a build argument. Build and pack the listed Studio projects using the same Studio version and the generated frontend assets. After preparing the context, Docker needs only that context and the Foundation base image.

The root-owned `/studio-profile` holds the manifest, lock and baked archives. Nuplane resolves the exact versions recorded in the profile lock from this cache-only feed and checks each archive against its locked SHA-512. The watched `/app/packages` feed still takes add-ons such as Decisions through the Studio Modules page or a directory mount. Nuplane verifies the curated lock entries while allowing packages outside that lock.

## Published image

The [Release images workflow](../../../../.github/workflows/release-images.yml) builds `elsaworkflows/elsa-studio` from this profile on native Linux AMD64 and ARM64. It checks each image with [`smoke.py`](smoke.py) before anything is published. The smoke runs with Docker networking disabled. Its default-auth container checks the unauthenticated management challenges and all shipped module assets. A second container uses demo mode to upload the official Decisions archive, verify it enters the writable feed while disabled, enable it and check its exact package assets.
