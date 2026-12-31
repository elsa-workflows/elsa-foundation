# Remote authoring · ElsaScript 0.15

A proposal captures one compiled workflow and the exact workflow dependencies it calls. Review it, execute it in a separate draft environment, then authorize the same artifact for future runs. The application still owns its packages, activity registrations and external connections.

## Try the manufacturer

Extract the complete kit on macOS with the .NET 10 SDK installed. Open **Try Authoring.command**. The launcher installs a private CLI, starts a loopback application in a fresh directory, copies the active source and previews the [finance revision](RemotePlant/Finance.elsa). It simulates the manager and finance decisions on the draft. Press Enter to leave the publication alone or type **y** to publish to that disposable demonstration server. The launcher prints the directory containing the source, preview and run record. No actual order is placed.

The original [order workflow](Standalone/FulfilOrder.elsa) takes an order number and quantity. The example uses a fixed price of €2,000 per unit, preserving those inputs. Five units require only manager approval. Six units require both a manager and finance. Orders above the eight available motors are backordered before either decision.

## Use the CLI

Install the tool as in [Connected execution](Remote.md). The following POSIX shell commands run from the kit root and assume the CLI is on PATH. Use a private test shell. Five credentials in one terminal are only for demonstrating the roles.

```sh
export PLANT_OPERATOR_TOKEN="$(openssl rand -hex 32)"
export PLANT_MANAGER_TOKEN="$(openssl rand -hex 32)"
export PLANT_FINANCE_TOKEN="$(openssl rand -hex 32)"
export PLANT_AUTHOR_TOKEN="$(openssl rand -hex 32)"
export PLANT_PUBLISHER_TOKEN="$(openssl rand -hex 32)"
export PLANT_DRAFTS=1 PLANT_OWNERSHIP=server
state="$(mktemp -d)"
dotnet server/RemotePlant.dll "$state" 5197 >"$state/listening.json" &
server_pid=$!
```

Wait until the server prints its address to `listening.json`. Use unused names for the connection profiles. The CLI stores only the URL and credential variable name. For real deployments give each user only their own credential.

```sh
url=http://127.0.0.1:5197
elsascript connect "$url" --name author --token-env PLANT_AUTHOR_TOKEN
elsascript connect "$url" --name publisher --token-env PLANT_PUBLISHER_TOKEN
elsascript connect "$url" --name manager --token-env PLANT_MANAGER_TOKEN
elsascript connect "$url" --name finance --token-env PLANT_FINANCE_TOKEN
elsascript connect "$url" --name operator --token-env PLANT_OPERATOR_TOKEN
elsascript catalog --target author
elsascript pull plant.fulfil --target author --output Original.elsa
elsascript preview RemotePlant/Finance.elsa --target author
```

**pull** refuses to overwrite an existing file. **preview** sends the entire selected file to the server and persists it with the author, current publication ID, proposed ID, version, contract comparison, dependency pins and executable bundle. Keep secrets out of the source. The text display shows a single replacement range, which can include unchanged lines between edits. Add **--json** for full source and contracts. Use the printed proposal ID below. A unique prefix of at least eight hexadecimal characters works, but use full IDs in automation.

```sh
P=replace_with_proposal_id
elsascript proposal "$P" --target publisher
elsascript run --draft --proposal "$P" --target author \
  --input '{"order":"trial","units":6}'
```

Use the draft run ID for the following commands. Draft state is separate. Include **--draft** when observing, approving, rejecting or cancelling a draft run.

```sh
R=replace_with_draft_run_id
elsascript wait "$R" --draft --target manager
elsascript approve "$R" --draft --target manager
elsascript wait "$R" --draft --target finance
elsascript approve "$R" --draft --target finance
elsascript wait "$R" --draft --target author
elsascript inspect "$R" --draft --target publisher --json
```

Compare the run's artifact to the proposal. Once satisfied, publish it.

```sh
elsascript publish --proposal "$P" --target publisher
elsascript audit --target publisher
elsascript run plant.fulfil --target operator --key po-1402 \
  --input '{"order":"po-1402","units":6}'
```

For the new live run use the operator or manager to inspect, then the manager and finance to decide, omitting **--draft**. Stop the application with `kill -TERM "$server_pid"` and `wait "$server_pid"`. Use the same state directory, ownership mode and port to reopen it.

### Two shortcuts

- `elsascript run RemotePlant/Finance.elsa --draft --target author --input '{"order":"trial","units":6}'` creates a proposal and starts it in one command. Its receipt includes the proposal ID. Each draft submission creates a separate test run. Published-start retry keys are described in [Remote.md](Remote.md).
- `elsascript publish RemotePlant/Finance.elsa --preview "$P" --target publisher` also requires the local source to equal the reviewed text. Publishing by ID alone works from a different machine without a source file. That form always references the saved copy.

## What the host enforces

- The [application](RemotePlant/Program.cs) explicitly opts into [authoring](Remote/Authoring.cs). Only allowlisted definition IDs may be published. The default sample seeds **plant.fulfil** once and keeps **plant.sourcing** under application control. Set **PLANT_OWNERSHIP=application** for an application-managed order in a fresh store. Changing ownership of an existing store is refused.
- The host must configure a separate draft shell. Without **PLANT_DRAFTS=1**, this sample refuses draft starts. It keeps draft state and simulated supplier receipts under the separate drafts directory. A separate database alone cannot protect external systems. Choose independent test credentials and services for every integration. Only trusted application code and extensions should be installed.
- Additional claims are **author** for proposals, **draft** for starting a test, **draft-read** for viewing the test environment and **publish** for promotion. Authors and publishers may inspect saved proposals and audit records. Managers and finance may decide only their assigned tasks. The single-tenant demonstration grants read access to all runs in the relevant environment. It uses local bearer credentials. Use the application's own identity provider and HTTPS for deployed systems.
- Publication requires a valid explicit **@id**. A changed explicit version must increase. Otherwise the existing host version rule selects the next major version. No remote package installation or change to the host configuration is permitted.
- Promotion rechecks the original live artifact, resolved child pins and bundle against a fresh catalog. Changed baselines, changed dependencies, altered bundles and incompatible host requirements block promotion. Preview again after reviewing the new state. Current runs keep their original artifacts. An already published proposal returns its previous receipt even after a later release.
- The publisher can decide whether a draft run is required. The server does not mandate one. The application serializes changes within one SQLite owner. Its [journal](Remote/ProposalStore.cs) records the publisher and proposed activation before changing the active publication. A later audit or publish reconciles an interrupted confirmation against the live artifact. Preserve the journal with the server databases. The journal and proposal store have no automated retention policy.

## Repeat the proof

From the kit root with Python 3.9+ and .NET 10, choose a new output directory.

```sh
python3 -B RemotePlant/authoring.py --output verified-authoring
```

The [test](RemotePlant/authoring.py) uses a clean installation, five identities, disposable state and real process restarts. It also simulates a damaged proposal and an interrupted confirmation in that temporary store. To repeat the application-managed 0.13 workflow tests separately, use `python3 -B RemotePlant/verify.py --output verified-connected`.
