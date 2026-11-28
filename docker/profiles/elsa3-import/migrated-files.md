# Run the Elsa 3 Migration profile

The Foundation-derived `elsa3-import` image runs compatible Elsa 4 catalogs, including files shaped
like the output of the migration CLI's `workflows inventory` command. The same image also exposes the raw Elsa 3 import API. The mounted
file readers expect converted Elsa 4 reconciliation files. [Composition reasons](composition-reasons.json)

## Build the image

From an Elsa Foundation checkout:

```sh
python3 tools/docker-profiles/local-server-profile.py --profile elsa3-import
```

Source the `demo.env` path printed by the command to set `ELSA_PROFILE_IMAGE`. For release builds, use the
matching `elsaworkflows/elsa-foundation-host:elsa3-import-<version>` image. Set `ELSA_PROFILE_IMAGE`
to that tag and `ELSA_PROFILE_DIR` to the accompanying profile artifact directory.

## Mount the CLI output

The mounted directory follows this layout. Put workflow JSON files at the top level of `workflows/`. Use `[]` in `activities.json` when the activity catalog is empty. [Spec 1237 CLI contract](https://github.com/elsa-workflows/elsa-foundation/pull/5678)

```text
migrated/
├── activities/
│   └── activities.json
└── workflows/
    └── example.json
```

Generate a complete shell file from the matching profile defaults. Set `migrated_dir` to the absolute
path of the CLI output's `migrated/` folder. The checked-in sample uses a CLR-backed catalog activity
and is suitable for checking the deployment before loading your own files.

```sh
profile_dir="$ELSA_PROFILE_DIR"
migrated_dir="$profile_dir/example-migrated"
jq --slurpfile readers "$profile_dir/migrated-files.features.json" \
  '.CShells.Shells.default.Features += $readers[0]' \
  "$profile_dir/shells.json" > import-shells.json
```

Set the two [required profile settings](../README.md#configure-a-deployment) in a private
`migration.env` file. Run the image with a fresh named volume for the first acceptance run.
Keep that volume with its matching deployment for any subsequent readback.

```sh
docker run --rm --name elsa3-migration \
  --publish 127.0.0.1:5096:8080 \
  --env ASPNETCORE_ENVIRONMENT=Development --env-file ./migration.env \
  --mount type=volume,source=elsa3-migration-data,target=/app/data \
  --mount "type=bind,source=$PWD/import-shells.json,target=/app/shells.json,readonly" \
  --mount "type=bind,source=$migrated_dir,target=/app/migrated,readonly" \
  "$ELSA_PROFILE_IMAGE"
```

At startup, the activity reader reconciles the catalog and the workflow reader reconciles and requests publication of the workflows. After readiness, check that each expected workflow has an active publication. The built-in Actor Foundation runs the published Native and Flowchart workflows. Check committed activity outcomes through Runtime History. The sample workflow has ID `wfdef-migrated-files-example` and writes `Hello from the mounted Elsa 4 catalog`. [Activity JSON format](../../../essentials/src/Activities/Design/Reconciliation/Json/README.md) · [Workflow JSON format and publication behavior](../../../essentials/src/Workflows/Design/Reconciliation/Json/README.md)

## Sign in from a local acceptance client

Cookie sign-in uses the seeded administrator. For JTest or a client that uses the
`/_elsa/identity/token` exchange, add these settings to the local Development environment file:

```dotenv
Elsa__Authentication__Enabled=true
Elsa__Identity__OpenIddict__EntityFrameworkCore__Enabled=true
CShells__Shells__default__Features__FoundationIdentityApi=true
CShells__Shells__default__Features__FoundationIdentityOpenIddict__IsDevelopmentOrDemo=true
```

Development tokens use an ephemeral signing key and an in-memory token store. Wait for
`GET /health/ready` to return 200, then sign in and exchange that session for a bearer token.

## Compatibility

Migrated workflow files pin activity version IDs. Verify that the CLI and the deployment use
the same activity catalog before switching the acceptance run to the image. A missing activity
version can leave a definition imported as a draft without an active publication, even when
the readiness endpoint is healthy.

The current main-line engine refuses source-owned composite activities with child activity-version dependencies. The fix is on the Elsa 3 migration initiative branch. The sample exercises the readers supported by main, including workflow execution using an activity supplied by the mounted catalog. [Source-owned composite dependency fix](https://github.com/elsa-workflows/elsa-foundation/pull/5685)
