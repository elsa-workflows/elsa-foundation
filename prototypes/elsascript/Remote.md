# Connected execution · ElsaScript 0.13

Run a published workflow from a terminal, close the client and return later from another machine. The application owns the runtime, credentials for its integrations, packages, feature settings and publications. Clients need the CLI, a target URL and an access token.

## Try the manufacturer

On macOS, install the .NET 10 SDK, extract the complete innovation kit and open **Try Remote.command**. It starts the bundled .NET application on a free loopback port, discovers its catalog, checks [FulfilOrder.elsa](Standalone/FulfilOrder.elsa) and starts a six-unit order. Choose **y** at the manager prompt for **PO-1301 confirmed by Foundry West**. Pressing Enter rejects this simulated order. The launcher stops the host on exit and prints the path to the report. Each launch uses a new private state directory and temporary credentials.

The [scripted proof](RemotePlant/verify.py) exercises independent CLI installations, an intentionally lost HTTP response, a server restart, a publication change, decisions, cancellation and a supplier retry. From the kit root with Python 3.9+ and the .NET 10 SDK, choose a new output directory.

```sh
python3 -B RemotePlant/verify.py --output verified-remote
```

The test uses disposable server and client directories, a local forwarding proxy and the included offline feed. It deliberately simulates an interrupted write in the disposable request journal. It never writes to the original bundled host.

## Use the CLI directly

The following example uses a POSIX shell and a local development server. Run from the extracted kit root. For a deployed application use its HTTPS URL and your own credential provider.

```sh
dotnet tool install ElsaScript.Cli --version 0.13.0-innovation \
  --tool-path "$PWD/bin" --configfile "$PWD/offline.config" --add-source "$PWD/packages"
export PATH="$PWD/bin:$PATH"

# Demo credentials are generated for this shell. Keep them out of source control.
export PLANT_OPERATOR_TOKEN="$(openssl rand -hex 32)"
export PLANT_MANAGER_TOKEN="$(openssl rand -hex 32)"
state="$(mktemp -d)"
dotnet server/RemotePlant.dll "$state" 5197 >"$state/listening.json" &
server_pid=$!
```

Wait until `listening.json` contains the server URL. Use two connection names to switch between demo roles. The application uses the existing SQLite store on restart. Keep the same state directory and tokens for this exercise.

```sh
elsascript connect http://127.0.0.1:5197 --name plant --token-env PLANT_OPERATOR_TOKEN
elsascript connect http://127.0.0.1:5197 --name manager --token-env PLANT_MANAGER_TOKEN
elsascript catalog --target plant
elsascript check Standalone/FulfilOrder.elsa --target plant
elsascript run plant.fulfil --target plant --key po-1301 \
  --input '{"order":"po-1301","units":6}'
```

Copy the returned run ID into `RUN`. An unambiguous prefix of at least eight hexadecimal characters also works.

```sh
RUN=replace_with_run_id
elsascript wait "$RUN" --target plant
elsascript inspect "$RUN" --target manager --json
elsascript approve "$RUN" --target manager
elsascript wait "$RUN" --target plant
elsascript logs "$RUN" --target plant
kill -TERM "$server_pid"
wait "$server_pid"
```

For another decision, use **reject** in place of **approve**. Supply **--task ID** to choose among several open approvals. Use **cancel** as the manager to stop a running order. **status** returns a summary. **inspect** includes source, history, inputs visible in execution records, output and pinned dependency IDs. Inspect a child with the **childRun** value recorded on its completed step.

## Operational contract

- Always select the remote target explicitly. No connected command opens a local project, acquires its lock or restores packages. A failed connection never falls back to local execution. Local operation is described in the [CLI guide](Cli.md).
- **connect** verifies the protected catalog before saving the base URL and token variable name under `~/.elsascript/connections`. The default variable is **ELSASCRIPT_TOKEN**. Tokens stay in the environment. Use **--replace** to change an existing profile. Only trust endpoints you control. Redirects are disabled. HTTP requires a literal loopback IP.
- **catalog --json** returns exported operations, signatures, block slots, public configuration, publication IDs and start permissions. A workflow available as a dependency can be ineligible for direct execution.
- **check FILE.elsa --target NAME** sends the entire source to that host for in-memory compilation, including validation by its installed extensions. Review the file before sending it. Never embed credentials. Package versions and feature settings must match advertised capabilities. Symbolic references are compared as declarations, never resolved from client secrets. The host can have additional capabilities. Checking neither publishes nor starts a workflow.
- **run** accepts a published definition ID and returns a receipt immediately. Supply **--key** for automation. Otherwise the CLI generates a key and prints it to stderr before submission. Keep it with the original inputs. Use **wait** to poll until a human task or terminal result, and **status** for a single observation. Ctrl+C interrupts the client. The service keeps working.
- Use **--json** for structured output. Exit codes follow the local CLI. A successful submission or decision means the command was accepted. Inspect the eventual workflow outcome separately. If a decision response is lost, inspect the original task before acting again.

### Safe retry boundaries

Retry a start with the same server, identity, key, definition and input object, including property order. A changed input under a previously accepted key is a conflict. Different keys or identities can start different orders. Keep the same key across process restarts. Choosing a fresh key for an uncertain request can duplicate a business operation.

The [request journal](Remote/StartJournal.cs) stores a fingerprint, selected artifact and eventual run ID. Completed receipts remain available for the lifetime of that store across publication changes. If a process stops between reservation and receipt, the same request can recover through Elsa's keyed dispatcher for five minutes while the publication is unchanged. Older unresolved reservations and changed artifacts require operator review. Preserve all server state together. This protects admission. External activities still need their own replay protection.

## Host integration and limits

The [optional adapter](Remote/ConnectedEndpoints.cs) uses a dedicated single-owner SQLite shell and the existing Elsa dispatcher, registry, compilation, user task and inspection services. The [manufacturer application](RemotePlant/Program.cs) installs its own packages, activates the two native features and publishes the C# policy and order workflow on startup. It supplies the public configuration, an explicit allowlist of startable workflows and authentication. No endpoint accepts package installation, deployment or execution of an unpublished script. The profile uses a single tenant and manager inbox. Read permission covers the entire shell, including source and history.

The adapter expects an authenticated principal with a stable unique name identifier and **elsascript** claims. All operations require **read**. Additional permissions are **check**, **start**, **decide** and **cancel**. The assigned user must also match the decision maker. The demo has operator and manager credentials for a simulated plant. Replace the sample credential handler with your application's authentication and identity mapping before any deployment. Use TLS outside loopback. The standalone Studio loopback server is separate and stays local.

The included packages are unsigned development builds. This proof targets a single machine with separate processes. Testing a deployed identity provider, HTTPS infrastructure, multiple tenants and distributed failover is outside this milestone.
