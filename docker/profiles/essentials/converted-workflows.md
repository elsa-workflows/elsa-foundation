# Run converted Elsa 3 workflows

The Essentials image can load a folder of converted Elsa 3 workflows at startup and publish them. This is off until you
add the settings below.

## Convert

Export the workflows from Elsa 3 as JSON. Install the conversion tool, which needs the .NET 10 SDK, and run it on the
folder or `.zip` with the export. Use the newest version of the tool with the newest image:

```sh
dotnet tool install Elsa3.Migration.Cli --global --prerelease \
  --add-source https://f.feedz.io/elsa-workflows/elsa-4/nuget/index.json
elsa3-migration workflows inventory <export> --out converted
```

`converted/report.html` lists what to fix and which fields
[appear to hold a secret](../../../modules/Elsa3/src/Migration/Tooling/README.md#suspected-secrets), and
`converted/migrated/` holds what the image loads. The [tool's page](../../../modules/Elsa3/src/Migration/Tooling/README.md)
explains the options and the exit codes.

A converted workflow names each activity as `<type>@<version>`, and runs on any image of that major version that has
the activity in that version or a later one. A workflow that needs an activity the image lacks is loaded but not
published. The container log names the activity, the version it needs and the installed one, and the host still reports
ready.

## Load

The settings are in [`converted-workflows.env`](converted-workflows.env). With
[`docker-compose.yml`](docker-compose.yml), download that file next to it, copy the converted folder there and add an
override. `files` is the address from [Try a preview](../../../docs/try-a-preview.md#install):

```sh
curl -fsSLO "$files/converted-workflows.env"
cp -r converted/migrated .
```

`docker-compose.override.yml`:

```yaml
services:
  server:
    env_file: converted-workflows.env
    volumes:
      - ./migrated:/app/migrated:ro
```

Then run `docker compose up --detach --wait`. The server reads the files when it starts, so after converting again,
replace `migrated/` and run `docker compose restart server`. Without Compose, pass the same file with `--env-file` and
mount the folder at `/app/migrated`.

To check the deployment before you load your own workflows, mount the [sample folder](example-migrated). It publishes the
workflow `wfdef-migrated-files-example`, which writes `Hello from the mounted Elsa 4 catalog`.

File formats: [activities](../../../modules/Activities/src/Design/Reconciliation/Json/README.md) and
[workflows](../../../modules/Workflows/src/Design/Reconciliation/Json/README.md).
