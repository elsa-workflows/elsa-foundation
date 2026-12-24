# Verify the published Studio–Workbench pair

This guide checks whether the published Elsa Studio image can create and run a workflow against the published Elsa.Workbench image. To try Elsa without pinning images or checking a workflow, use the [published-image quick start](../../docker/compose/README.md#quick-start--published-images-no-clone-or-build).

The published stack is a local demo: it uses demo credentials and SQLite workflow data inside the container. Do not expose it to a network. The cleanup command below removes this project's Data Protection volume and container-held demo data.

> **About the pinned pair.** This page records a run before the Studio flavors existed. Its Studio digest identifies the
> Workbench app, then named `Elsa.Studio.Web`. [#5768](https://github.com/elsa-workflows/elsa-foundation/issues/5768)
> introduced the compiled Essentials flavor. The current `elsaworkflows/elsa-studio` image runs the Foundation-derived
> Essentials profile and pairs with `elsaworkflows/elsa-essentials-host`. It serves admitted add-on assets directly from
> verified NuGet packages. The Workbench Studio app uses `elsaworkflows/elsa-studio-workbench`, and the bare shell uses
> `elsaworkflows/elsa-studio-foundation`. Use the pinned digests below to reproduce the recorded run.

The nightly check reads a [local snapshot](../../tools/contributor-pair-proof/fixtures/48bfcea5.compose.yml.fixture) of the matching Compose file and verifies its SHA-256 before substituting the project name, digests and loopback ports. When updating this replay, verify both images and their Compose revision together. The public quick start evolves independently.

## Prepare an isolated, pinned stack

You need Docker Engine and the Compose v2 plugin. Start from the canonical Compose file at the recorded Foundation revision [`48bfcea5f5bc8c05189e9b5f334064e8408ffcba`](https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/48bfcea5f5bc8c05189e9b5f334064e8408ffcba/docker/compose/docker-compose.images.yml), not the current-tree [canonical Compose file](../../docker/compose/docker-compose.images.yml), and save a temporary copy as `pair-compose.yml`:

```bash
curl -fLo pair-compose.yml https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/48bfcea5f5bc8c05189e9b5f334064e8408ffcba/docker/compose/docker-compose.images.yml
```

Keep its configuration, including the Studio login-return origin, unchanged. The pinned Compose file is only valid with the recorded image digests.

Choose a unique Compose project name. **Before starting anything**, check that host ports `13000` and `14000` are unused and that no existing containers, network, or volumes use that project name. If project resources already exist, choose another project name. If either port is occupied, wait until it is free; do not stop another process. Keep these ports because the browser URLs and login-return configuration depend on them.

In the temporary copy, pin both images and bind both ports to loopback:

1. Replace the Workbench and Studio `:latest` image references with their exact index-digest references from the table below. Use the **index digest** for the Compose pin; the child digest is recorded to identify the Linux/amd64 image selected during the run.
2. Change the Workbench port mapping to `127.0.0.1:13000:8080`.
3. Change the Studio port mapping to `127.0.0.1:14000:8080`.

Use the same unique project name and temporary file for every Compose command. Validate and start the isolated project:

```bash
docker compose -p elsa-pair-check -f ./pair-compose.yml config --quiet
docker compose -p elsa-pair-check -f ./pair-compose.yml pull
docker compose -p elsa-pair-check -f ./pair-compose.yml up --detach
```

Replace `elsa-pair-check` if that name is already in use. Do not run `up` until the port and project-resource checks above are clear. `config --quiet` must succeed before pulling or starting the images.

## Run the workflow journey

Open <http://localhost:14000> and sign in with the demo account shown in the [quick start](../../docker/compose/README.md#quick-start--published-images-no-clone-or-build).

1. Open **Workflows → Definitions** and create a workflow using the default Flowchart.
2. Choose **Add activity**, search for `WriteLine`, and select **Write Line** (singular). Set its **Text** property to a unique message you can recognize in the output.
3. Choose **Review & publish**, then **Publish** in the dialog. Note the published artifact identifier.
4. Open **Workflows → Executables** and run that published artifact. The editor's Run action starts a draft test run; use Executables for this check.
5. Open the resulting run in history. Inspect its Write Line timeline entry, **Activity** tab, and **Issues** tab.

Check that the run is **Completed**, belongs to the published artifact, and has zero incidents. Its timeline should contain exactly one completed Write Line activity, the Issues view should be empty, and the Workbench output should contain the message once.

If needed, inspect the Workbench output with:

```bash
docker compose -p elsa-pair-check -f ./pair-compose.yml logs --no-color elsa-workbench
```

Whether the journey passes or fails, remove only this named project and verify its resources and ports are gone:

```bash
docker compose -p elsa-pair-check -f ./pair-compose.yml down --volumes --remove-orphans
```

Use the same project name and temporary file as at startup. Do not run global prune or cleanup commands. Keep any failure diagnostics before cleanup; do not report a pass if cleanup is incomplete.

## CI failure diagnostics

The CI journey retains bounded diagnostics when it fails. Download `published-pair-diagnostics-<run ID>-<attempt>` from that Actions run; artifacts expire after seven days. The upload selects only `diagnostic.json` and, when safe to capture, `viewport.png` from the runner's `published-pair-diagnostics` directory.

The JSON receipt contains fixed safe summaries and distinguishes the activity-picker visibility wait from the click. It is limited to 16 KiB. The optional viewport screenshot masks inputs and is limited to 2 MiB. Capture has a three-second cap. Login, unsafe-page and navigation failures may omit the screenshot, and capture may be unavailable if the page or browser has closed. The artifact excludes raw console messages, network payloads or headers, authentication state, full DOM dumps and traces.

These files help locate a failure; they do not establish its cause or provide UX acceptance. A failed proof stays failed if diagnostic capture fails, times out or omits a screenshot. Image pins, journey assertions and owned-resource cleanup still apply.

The diagnostic unit tests run with Node's built-in test runner before the browser journey and require neither a browser nor Docker:

```bash
node --test tools/contributor-pair-proof/diagnostics.test.mjs
```

## Verify an image SBOM

Use the immutable **index** digest from the Foundation publisher run or release record.
Workbench, Foundation Host and Studio Essentials builds that enable SBOM generation
carry SPDX documents for each Linux platform in Docker Hub. The historical pair below
predates this feature. With Python 3 and [ORAS 1.4](https://github.com/oras-project/oras/releases/tag/v1.4.0),
install the [Sourcemeta JSON Schema CLI](https://github.com/sourcemeta/jsonschema/releases/tag/v17.3.3)
and run the following from the repository root with the published digest and the expected
producer URL (`https://github.com/elsa-workflows/elsa-foundation/actions/runs/<id>`):

```bash
python3 -m venv .image-evidence
. .image-evidence/bin/activate
python3 -m pip install --no-deps --only-binary=:all: --require-hashes -r tools/ci/image_evidence_requirements.txt
curl -fsSLo spdx-schema.json https://raw.githubusercontent.com/spdx/spdx-spec/6f2cb47d13db19b12c23885573b22ef32ec1ada5/schemas/spdx-schema.json
export ELSA_IMAGE_SPDX_SCHEMA="$PWD/spdx-schema.json"
image=docker.io/elsaworkflows/elsa-foundation-host
python3 tools/ci/verify_image_evidence.py "$image@$INDEX_DIGEST" --application Elsa.Foundation.Host \
  --builder-run "$PRODUCER_RUN_URL" --output host-sboms
```

Use `Elsa.Workbench.Host` for Workbench and `Elsa.Studio.Foundation.Host` for Studio Essentials.
The command reads the index, both runnable child descriptors, their attestation manifests
and in-toto statements by digest. It checks the subject bindings, SLSA builder metadata
including the invocation and resolved build inputs, supported CPU variants, and native operating-system and Elsa components, then saves
`linux-amd64.spdx.json` and `linux-arm64.spdx.json`. Use the file for your deployment platform.

Workbench and Foundation Host stage versioned tags first. A failed or interrupted run may
leave those tags visible. Check the producer result, signature and platform inventories before use.
The standard publisher moves `latest` only after verification, while the source commit still heads
`main` and the commit tag still resolves to the verified digest. Foundation profile modes
keep their existing tag restrictions.

Studio Essentials stages a run-specific Bake index. The publisher qualifies both runnable
children, verifies their inventories and signs that same index before writing ordinary tags.
The Essentials writer rechecks its own preview floor. A retry can finish an already-staged
preview at the same digest. Stable major and minor aliases advance only for the newest
eligible version in each line. Studio Workbench, Studio Foundation, profile candidates
and artifact-only Core use their respective existing workflows.

For **Workbench and Foundation Host**, independently verify **each printed attestation
manifest digest** with Cosign. Substitute the expected Foundation workflow commit from
the producer run. This example is for the current v1.16.0 reusable builder:

```bash
cosign verify --experimental-oci11 --new-bundle-format \
  --certificate-oidc-issuer https://token.actions.githubusercontent.com \
  --certificate-identity 'https://github.com/docker/github-builder/.github/workflows/build.yml@refs/tags/v1.16.0' \
  --certificate-github-workflow-repository elsa-workflows/elsa-foundation \
  --certificate-github-workflow-sha "$PRODUCER_SHA" \
  "$image@$ATTESTATION_DIGEST"
```

The signature covers the attestation manifest whose layers contain the checked predicates.
For **Studio Essentials**, the releasing workflow signs the whole index using GitHub
artifact attestations. Verify it before using the platform inventories. Use the commit
running the trusted publisher as `PRODUCER_SHA`. A manual release may select an older
Studio source revision; the image's revision label records that separately.

```bash
gh attestation verify "oci://docker.io/elsaworkflows/elsa-studio@$INDEX_DIGEST" \
  --repo elsa-workflows/elsa-foundation --source-ref refs/heads/main --source-digest "$PRODUCER_SHA" \
  --signer-workflow elsa-workflows/elsa-foundation/.github/workflows/studio-docker.yml
```

## Recorded image provenance and hosted result

The index digest is the immutable Compose pin. The child digest records the selected Linux/amd64 manifest. Preview numbers are CI run counters, not library or package versions.

| Image | Publishing source revision and run | Exact Compose image reference | Linux/amd64 child manifest |
|---|---|---|---|
| Studio | `7cb2f2c2381411694c470cdb9179402571bcf832`; [Docker run 37496940056](https://github.com/elsa-workflows/elsa-foundation-studio/actions/runs/37496940056) | `elsaworkflows/elsa-studio@sha256:1a4401d2f5bee207c3edbc51d4157ecb23ba796fb1dacc9e5ff6775f6c4f6ad0` | `sha256:d151aabcc161474ba5a7d18d9979c65f381571bfb2e96d1840bfc0b99e8bb647` |
| Workbench | `592d6c0eb2a1ae45563ce5b234fb4e97af2867ed`; [Docker run 37446588616](https://github.com/elsa-workflows/elsa-foundation/actions/runs/37446588616) | `elsaworkflows/elsa-workbench@sha256:73ef26e41760eaa4618a37cfbd7285002408f634e4089201b3864cb1f6147904` | `sha256:e56e093b73ea239c7833107719e23bf1d03a4faaf07d1b704a8523ac88461e46` |

Hosted run [37560339935](https://github.com/elsa-workflows/elsa-foundation/actions/runs/37560339935) passed on Linux/amd64 using harness candidate `3b2b0050f13d524f538e0d6236cba6a1d92d93b0`, tested in merge commit `4be3ef37a856ce91a31502d48137992240dda1bc`. It authenticated, created definition `149MbiwnulV`, configured Write Line, published `artifact-13d54b3842bd`, ran it as `149Mc1lCEoe`, verified completion, matching artifact, zero incidents, one completed Write Line, an empty Issues view, the expected output once, and successful owned cleanup. This is hosted browser automation, not a human usability trial.

The run used Linux/amd64 only. The host dependency manifests reported Elsa.Workbench `1.0.0` (trimmed manifest SHA256 `ac36519fb9a858b98e2a95d7b122c52acf71c19a7c321779ae088978fd1eeb74`) and Elsa.Studio.Web `1.0.0` (trimmed manifest SHA256 `8f7cb0a4b68b4ead88d5ba1655f1b64d8edc2e970d7c0774ff5520123da4baea`); these are host dependency-manifest entries, not complete image package inventories. Both image refs were absent locally before the pull, but layer reuse was not reported, so this does not establish a cold-cache run.

After integration, the published-image browser journey passed against Foundation `main` revision `48bfcea5f5bc8c05189e9b5f334064e8408ffcba` in [run 37563378328](https://github.com/elsa-workflows/elsa-foundation/actions/runs/37563378328). [Foundation #2470 was closed with that main verification](https://github.com/elsa-workflows/elsa-foundation/issues/2470#issuecomment-6030329022). These recorded runs do not establish compatibility for every subsequent image pair or a human usability result.

An earlier candidate using unchanged main Compose configuration failed to return to Studio after sign-in. This revision's canonical Compose file adds the Studio login-return origin while preserving the existing origins. Use that configuration without a separate login-origin override.
