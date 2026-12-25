# Run converted Elsa 3 workflows

The `elsa3-import` image can load a folder of converted workflows at startup and publish them. The
[migration CLI](../../../extensions/Elsa3/src/Migration/Tooling/README.md) writes that folder: its `workflows inventory`
command converts an Elsa 3 export into `migrated/`. The image also keeps the raw Elsa 3 import API.

## Get the image

Set `ELSA_PROFILE_IMAGE` to `elsaworkflows/elsa-foundation-host:elsa3-import-<version>`, or build it from your checkout
and load the `demo.env` file the command prints:

```sh
python3 tools/docker-profiles/local-server-profile.py --profile elsa3-import
```

## Convert

Run the CLI from a checkout of the same major version as the image:

```sh
dotnet run --project extensions/Elsa3/src/Migration/Cli -- \
  workflows inventory <export> --out <dir>
```

A converted workflow names each activity as `<type>@<version>`, and runs on any image of that major version that has
the activity in that version or a later one. A workflow that needs an activity the image lacks is imported but not
published. The container log names the activity, the version it needs and the installed one, and the host still reports
ready.

## Mount the folder

```text
migrated/
├── activities/
│   └── activities.json
└── workflows/
    └── example.json
```

Enable the two file readers in a complete shell file. The [sample folder](example-migrated) checks the deployment before
you load your own; set `migrated_dir` to the absolute path of your `migrated/` folder when you do.

```sh
profile_dir="$PWD/docker/profiles/elsa3-import"
migrated_dir="$profile_dir/example-migrated"
jq --slurpfile readers "$profile_dir/migrated-files.features.json" \
  '.CShells.Shells.default.Features += $readers[0]' \
  "$profile_dir/shells.json" > import-shells.json
```

Put the [administrator password and the recovery signing key](../README.md#configure-a-deployment) in `migration.env`,
and start the host on an empty volume:

```sh
docker run --rm --name elsa3-migration --publish 127.0.0.1:5096:8080 \
  --env ASPNETCORE_ENVIRONMENT=Development --env-file ./migration.env \
  --mount type=volume,source=elsa3-migration-data,target=/app/data \
  --mount "type=bind,source=$PWD/import-shells.json,target=/app/shells.json,readonly" \
  --mount "type=bind,source=$migrated_dir,target=/app/migrated,readonly" \
  "$ELSA_PROFILE_IMAGE"
```

When `GET /health/ready` returns 200, check that each workflow has an active publication. The sample workflow has ID
`wfdef-migrated-files-example` and writes `Hello from the mounted Elsa 4 catalog`.
File formats: [activities](../../../essentials/src/Activities/Design/Reconciliation/Json/README.md) and
[workflows](../../../essentials/src/Workflows/Design/Reconciliation/Json/README.md).

## Call the API with a bearer token

Signing in as `admin` gives a cookie. To let a client exchange it for a token at `/_elsa/identity/token`, add this to
`migration.env`. These tokens use a development key and stop working when the container restarts.

```dotenv
Elsa__Authentication__Enabled=true
Elsa__Identity__OpenIddict__EntityFrameworkCore__Enabled=true
CShells__Shells__default__Features__FoundationIdentityApi=true
CShells__Shells__default__Features__FoundationIdentityOpenIddict__IsDevelopmentOrDemo=true
```
