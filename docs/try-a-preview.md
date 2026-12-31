# Try an Elsa 4 preview

Run Elsa Server and Elsa Studio on PostgreSQL, on one machine, from the published images.

> **For testing only.** A preview is not supported in production, and every preview starts with an empty database, because
> the tables still change. Don't keep workflows in it that you can't recreate, and don't connect it to production systems.

You need Docker with Compose 2.23.1 or newer, `curl`, `openssl` and a Bash shell. On Windows, use WSL. Ports
13000 and 14000 must be free.

## Install

1. Take the version and the commit from the message that announced the preview, and download its files into an empty
   folder:

   ```bash
   mkdir elsa-preview && cd elsa-preview
   version=4.0.0-preview.N
   commit=THE_COMMIT
   files=https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/$commit/docker/profiles/essentials
   curl -fsSLO "$files/docker-compose.yml"
   curl -fsSL --create-dirs -o presets/postgresql.env "$files/presets/postgresql.env"
   ```

2. Write the settings. This generates every secret, so keep the file private:

   ```bash
   cat > .env <<EOF
   ELSA_VERSION=$version
   ADMIN_PASSWORD=Elsa-$(openssl rand -hex 12)
   POSTGRES_PASSWORD=$(openssl rand -hex 24)
   TOKEN_SIGNING_KEY=$(openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 | openssl pkcs8 -topk8 -nocrypt -outform DER | openssl base64 -A)
   CONTINUATION_SIGNING_KEY=$(openssl rand -hex 32)
   SECRETS_ENCRYPTION_KEY=$(openssl rand -hex 32)
   MODULE_MANAGEMENT_KEY=$(openssl rand -hex 32)
   EOF
   ```

3. Start it. The first start creates the databases and takes a few minutes:

   ```bash
   docker compose up --detach --wait
   ```

4. Open <http://localhost:14000> in Chrome, Edge or Firefox and sign in as `admin` with the `ADMIN_PASSWORD` from `.env`.

This setup is for one machine: Studio and the server only answer there, because browsers accept the sign-in cookie only on
`localhost` or over HTTPS. Safari may refuse it on `localhost` too.

## Move to the next preview

Remove the old preview **with all its data**, then install the new one from step 1 in a new folder:

```bash
docker compose down --volumes
```

## Take a fix of your preview

A version with one more number, such as `4.0.0-preview.4001.1`, fixes the preview before that number and keeps its data. Set
it as `ELSA_VERSION` in `.env` and start again:

```bash
docker compose up --detach --wait
```

An image of your own gets the fix from the base image with that version, such as
`elsaworkflows/elsa-foundation-host:4.0.0-preview.4001.1`, whose `/app/package-versions.json` names the exact version of
every Elsa package. Pin that whole list, also for packages that only another package brings in: NuGet takes the lowest
version that a dependency allows, which is the one without the fix. A range such as `4.0.*-*` goes to the next preview.
[Build your own image](../docker/profiles/README.md#build-your-own-image-on-the-foundation-base-image) says how.

## Add your own activities

The matching packages are on a public feed, `https://f.feedz.io/elsa-workflows/elsa-4/nuget/index.json`. They have their
own version numbers. This lists the ones your server loads, with the versions to build against. Shared packages such as
`Elsa.Primitives` are not in the list; they come along as dependencies:

```bash
docker compose exec server cat /app/nuplane.lock.json
```

Copy your package into the server and restart it:

```bash
docker compose cp My.Activities.1.0.0.nupkg server:/app/packages/
docker compose restart server
```

Copy every dependency that the server doesn't have as well. If one is missing, the server doesn't start, and
`docker compose logs server` names it.

## Report a problem

Include the version, what you did, and the server's log:

```bash
docker compose logs server > server.log
```

Read the log before you share it, because workflows can write their own data to it. The
[release notes](release-notes/4.0-preview.md) list what changed and what does not work yet.
