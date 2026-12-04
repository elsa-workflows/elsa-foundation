# Try Elsa locally

Run the reference Workbench server and Studio in Docker. This guide uses the image pair verified for the Elsa 4.0 candidate. Workbench starts with the built-in Actor Foundation for Native and Flowchart workflows.

You need Docker Engine with the Compose v2 plugin, access to GitHub and Docker Hub, and unused local ports `13000` and `14000`.

## Start Workbench and Studio

Create an empty directory and download the Compose file used for qualification.

```bash
curl -fLO https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/0c894b03895f4c54ee3c4f507dc8fd3d21165a31/docker/compose/docker-compose.images.yml
```

On Windows PowerShell, use `curl.exe`. Open the downloaded file and set these values. Keep its existing identity, CORS, and data-volume settings.

| Service | Setting | Value |
| --- | --- | --- |
| `elsa-workbench` | `image` | `elsaworkflows/elsa-workbench@sha256:234d2ecf06b24929e7bfe597c157eac841a7d48389249f240b915cd51f8f6d92` |
| `elsa-workbench` | `ports` entry | `"127.0.0.1:13000:8080"` |
| `elsa-studio` | `image` | `elsaworkflows/elsa-studio-workbench@sha256:d6129bddbb2d8cf7e9fc70575a6f8f205f3769dd0ef947a5a13275dfcea57e39` |
| `elsa-studio` | `ports` entry | `"127.0.0.1:14000:8080"` |
| `elsa-studio` | `Studio__BackendServerBaseUrl` environment variable | `http://elsa-workbench:8080` |

Choose a Compose project name with no existing containers, network, or volumes. Keep the same name for start, restart, and cleanup.

```bash
docker compose -p elsa-first-workflow -f docker-compose.images.yml config --quiet
docker compose -p elsa-first-workflow -f docker-compose.images.yml pull
docker compose -p elsa-first-workflow -f docker-compose.images.yml up --detach --wait
```

Open [Studio](http://localhost:14000/) and sign in with the demo account, username `admin` and password `Password123!`. Keep this demo on loopback because it uses fixed demo credentials and signing keys.

If either service fails to start, run `docker compose -p elsa-first-workflow -f docker-compose.images.yml logs --no-color elsa-workbench elsa-studio` with your project name.

Continue with [Your first workflow](first-workflow.md) or use the [Elsa 3 import guide](import-elsa-3.md) to enable the optional importer.

## Storage and deployment

The named `elsa-data` volume holds the Actor SQLite database, the workflow platform SQLite database, and the Data Protection key ring. Keep it when you replace the Workbench container. Use one Actor host per SQLite database file.

For a Production deployment, supply your own credentials and keys, configure TLS and trusted origins, and apply the module migrations before startup. Curated Essentials can use a dedicated PostgreSQL database for Actor execution with separate module storage. Keep Actor and matching workflow control data together across replacement or rollback. [Curated Essentials deployment guide](https://github.com/elsa-workflows/elsa-foundation/blob/0c894b03895f4c54ee3c4f507dc8fd3d21165a31/docker/profiles/essentials-curated/README.md#workflow-execution)

The browser journeys for this pair ran on Linux ARM64 with fresh SQLite stores. The [candidate manifest](https://github.com/elsa-workflows/elsa-foundation/issues/2085#issuecomment-7241857355) identifies the platform image manifests. The qualification record links the earlier PostgreSQL provider evidence. [Candidate qualification](https://github.com/elsa-workflows/elsa-foundation/issues/5633#issuecomment-7241954474)

## Stop the demo

```bash
docker compose -p elsa-first-workflow -f docker-compose.images.yml down
```

This keeps the named volumes. Add `--volumes` only when you intend to delete the demo's stored data.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/quickstart.md).
