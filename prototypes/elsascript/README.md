# ElsaScript 0.15 · Innovation

This is a local compiler, Studio and execution experiment for Elsa 4. The prototype is separate from the GA solutions, hosts, CI and public packages. The CLI uses Elsa's Native execution model and semantic version parser. The optional app composes the standard Studio shell with one opt-in feature, a local fixture host and independently packaged extensions.

## Try ElsaScript in the browser

The [standalone playground](PublicPlayground/README.md) runs the compiler, the Native model and a guided tour with simulated activities. Choose **Designer** to build and run a sequence or flowchart, or simulate a BPMN process with Studio's visual editors. It needs no local Studio backend.

## Local activities and named sequences

Open **Check the warehouse** in the browser or [Warehouse.elsa](CliSamples/Warehouse.elsa) in the Studio plant project. Choose a chevron to expand a group. Select a step to jump to its source.

```elsa
workflow Quote(units: Int): Int {
    sequence "Validate quantity" {
        if (units < 1) return 0
    }
    return Subtotal(units, 25)
}

activity Subtotal(units: Int, price: Int): Int {
    return units * price
}
```

An `activity` has its own parameters, locals and return value. Calls can suspend and resume within the caller's run. A local activity can call another local activity. Recursive calls are rejected. Only workflows are entry points. Local activities have no independent identity or version. An author can write `export activity Subtotal` to opt into the browser designer's activity palette. A plain `activity` stays private. A change to a called activity participates in the caller's release fingerprint.

A named `sequence` groups inline statements in the diagram. It preserves variable scope and control flow, including early returns. It adds no separate execution or persistence boundary. Use `workflow` for an independently callable entry point. The script remains the editable source.

## Start current Studio

Use [the playground build](Playground/README.md) to run this checkout’s Studio shell and ElsaScript editor with the source-built CLI backend and pinned 0.15 runtime contracts. The two processes share one browser origin. The archived all-source build and older demos below refer to revision `a3ebd463ca`, before the engine and module reorganization.

## Test and debug a workflow

Use [scenario tests](Testing.md) or **Try Tests.command** in the extracted kit. The [testing package](Testing/WorkflowTests.cs) runs the [finance cases](RemotePlant/Finance.tests.json) using virtual time, simulated calls, result assertions and source-level traces. The CLI supports interactive call breakpoints.

## Review and publish a proposal

Start with [remote authoring](Authoring.md) or **Try Authoring.command** in the extracted kit. The same [preview checks and draft service](Remote/ReviewedScript.cs) support the connected adapter and Studio. The [manufacturer proof](RemotePlant/authoring.py) follows an order across two publications.

## Operate a connected application

Use [connected execution](Remote.md) to discover an authenticated application, validate a source file and operate a published workflow with the CLI. The [optional adapter](Remote/ConnectedEndpoints.cs) uses a dedicated SQLite shell. The [manufacturer](RemotePlant/Program.cs) owns the features, application deployment and authorization. The 0.15 client uses the 0.14 remote and SQLite adapters and the 0.12 language and core hosting packages.

## Run a file from a terminal

Start with [a single file](SingleFile.md), [the CLI walkthrough](Cli.md) or open **Try CLI.command** from the extracted kit. The installable [elsascript tool](Tool/ElsaScript.Cli.csproj) executes standalone files, runs a local worker and opens Studio over the same store. The [native features](CliFeatures/PlantFeatures.cs) register activities. A [separate module](CliPlant/PlantModule.cs) publishes a C# child. The older **Runner** commands below are separate development tools.

To rebuild the historical 0.15 kit at `a3ebd463ca`, use the repository SDK, Node, pnpm and Python 3.9+. Use a new private feed and cache. The restore inside the loop refreshes build locks for locally rebuilt packages, whose bytes can change. To verify the original build locks instead, use the exact kit feed and replace `--force-evaluate` with `--locked-mode`.

```sh
./Studio/build.sh
dotnet build LocalStudio -c Release
work=$(mktemp -d)
feed="$work/packages"
python3 -B local_feed.py "$feed"
for p in CliFeatures CliShipping CliPlant Remote Testing Tool; do
  dotnet restore "$p" --packages "$work/cache" --force-evaluate --configfile Tool/offline.config --source "$feed" -p:NuGetAudit=false
  dotnet pack "$p" --no-restore -c Release -o "$feed"
done
dotnet restore RemotePlant --packages "$work/cache" --force-evaluate --configfile Tool/offline.config --source "$feed" -p:NuGetAudit=false
dotnet publish RemotePlant -c Release --no-restore -o "$work/server"
python3 -B Testing/verify.py --feed "$feed" --output "$work/scenarios"
python3 -B RemotePlant/authoring.py --feed "$feed" --server "$work/server/RemotePlant.dll" --output "$work/authoring"
python3 -B RemotePlant/verify.py --feed "$feed" --server "$work/server/RemotePlant.dll" --output "$work/remote"
python3 -B Standalone/verify.py --feed "$feed" --output "$work/single"
python3 -B CliSamples/verify.py --feed "$feed" --output "$work/proof"
dotnet tool install ElsaScript.Cli --tool-path "$work/bin" --version 0.15.0-innovation --configfile Tool/offline.config --add-source "$feed"
PW_CHANNEL=chrome node Studio/verify-standalone.cjs "$work/standalone" "$work/bin/elsascript" "$feed"
PW_CHANNEL=chrome node Studio/verify-cli.cjs "$work/screens" "$work/bin/elsascript" "$feed"
```

The project proofs stage the original files from **Manufacturer/Workflows** alongside the sample manifest. The kit includes these files and a precomputed lock in **CliSamples/Plant**. The browser test uses a disposable project and trusts the locally built packages.

## Embed ElsaScript in a manufacturer application

Start with [the 0.10 embedding walkthrough](Embedding.md). The [separate application](Manufacturer/Manufacturer.csproj) consumes local NuGet packages. Use **Try Manufacturer.command** from the extracted 0.10 kit to approve a pending order after the application changes its C# sourcing policy, then start a new one. The kit focuses on the manufacturer and includes the offline feed. The previous demo host and its launchers remain available in the checkout and earlier kits.

## Upgrade selected callers and deploy them together

Use [the 0.9 walkthrough](Upgrades.md) to compare a working copy with its publication, test a draft against a new child, and reproduce a release in an empty host. The 0.9 kit includes **Try Deployment.command** and an example bundle.

## Publish a versioned child

Open **Try Connected.command**, publish **CheckPlatforms.elsa**, then run **VersionedRelease.elsa**. The [versioned workflow walkthrough](PublishedWorkflows.md) replaces the child while its parent waits and follows both run histories. Run `python3 -B versioned.py` and `python3 -B dependency_smoke.py` for the process and Git proofs.

## Try a release that survives a restart

Open **Try Connected.command**, choose **Release.elsa** and select **Publish and run**. Inspect the concurrent platform checks and manager review. Follow the [release walkthrough](Composition.md) to restart the host, inspect the pinned helper and try cancellation. This simulates qualification locally and publishes no release. Use a fresh store for this prototype.

## Start with the connected editor

[Open a local Elsa host in Studio](Connected.md) to edit, validate, publish, run and inspect a script. The host offers compatible activities from its own registry, with an application policy and optional adapters. Try **Shipping.elsa**, **Parcel.elsa** and **Invoice.elsa**. The language grammar and handwritten parser are unchanged.

## Try a durable invoice

The standalone [invoice walkthrough](Hosting.md) starts a separate Elsa 4 host, opens a user task for the local manager, stops the host and lets you decide. If you approve, the registered gateway declines one attempt. A later host recovers Elsa's timer and finishes the delivery. Studio can inspect exported history against the exact published source. Only delivery and the local identity are simulated.

The [Parlot comparison](ParlotLab/README.md) runs separately. The 0.6 feed includes the shared activity adapter. The authoring and package demos below still use the original fixture host.

## Open the historical Studio demo at `a3ebd463ca`

From this directory, build with the repository .NET 10 SDK, Node and pnpm. The build reuses the Studio workspace and the checked-in dependency locks. Run the server against a disposable copy if you want to edit. Omit `--write` for a read-only mount.

```sh
./Studio/build.sh
demo=$(mktemp -d)
cp -R Demo/Workflows "$demo/"
dotnet Studio/bin/Release/net10.0/ElsaScript.Studio.dll --folder "$demo/Workflows" --write --open
```

In **Release.elsa**, change **Reassign after** from 24h to 12h. Check that the comment survives, undo the edit, then change it again. Save, reload and run. Choose **Approve** or **Hold** in the local fixture. Click **CheckPlatforms** in the diagram and press F12 to inspect its three branches. The Run entry selector controls which workflow starts. Use **New script** for a fresh file. The editor saves drafts even with diagnostics and runs only valid saved sources. A revision conflict preserves your unsaved text. Copy it before choosing Reload.

The JSON example and the compiled C# example are read-only. The latter is a regular `WorkflowDefinition` registered by this host. It never evaluates C# files from the mount. Sequence children render in order. Other opaque structures stay collapsed. The script diagram projects structured blocks and calls, with a single editable literal for the review timeout. The source remains authoritative.

See [Git releases and offline packages](Release.md) to try the entire release in a temporary repository. The older development Runner has one explicit remote write operation, `release publish`. The Studio host never invokes Git.

## Explore 0.4

1. Open **Shipping.elsa** and hover `quote`. The alias resolves to a registered activity from the Shipping package. Run it with 25 kg, then try 5 kg. The result changes from **Oversize** to **Standard**. The cost and currency are typed fields.
2. Delete the Shipping import and replace `quote` at the call site with `calc`. Press Ctrl+Space and select **calculateShippingCost**. Studio inserts a named import and the call name together. Undo, redo, save and reload.
3. Open **RetryInvoice.elsa**. Switch from **Outline** to **Studio canvas** and select **sendInvoice**. Run the workflow. Send `false` as the event and choose **Resume**. The next attempt waits for a new receipt after ten simulated seconds. Send `true` to complete, or fail all three attempts to exercise the named child block. No invoice leaves the process.
4. See [the extension guide](Extensions.md) for the public contracts, compatibility boundaries and a cross-process CLI walkthrough.

The canvas experiment shares React Flow and the Studio executable inspector's node measurement, read-only controls, viewport fitting and viewport retention. Its script-specific cards and automatic layout show containment. They preserve call locations, child slots, selection and live execution. A nesting line does not imply execution order. Pan and zoom are local to the view. No layout is written to source. JSON and C# projections are read-only. The outline remains the default and owns the narrow timeout edit. The experiment imports internal Studio components directly within this checkout. A stable shared package would be needed before shipping this integration independently.

## Editor and release examples

1. Open **Release.elsa**. Delete `ready` from `report.ready`. Use **Suggest** or Ctrl+Space after the dot. Choose `ready` to repair the expression. The last valid diagram stays visible during errors. Navigation and inspector edits resume only after the new source validates.
2. Hover an activity, place the caret in `summarize(rc, checks, review)` and move across the arguments. The signature below the editor identifies the active parameter. **Definition** or F12 follows local references and helper workflows in this file. Use **Format** or Shift+Alt+F to normalize spacing and indentation. The formatter retains existing line breaks, strings and comments. Undo with the editor shortcut. Mod+S saves a draft.
3. Open **Version.elsa**. Hover `parseRelease`, inspect its inputs and result, and run it. Change the version to `4.1.0`, save and run again. Passing an integer instead underlines the argument. A malformed version string reaches the activity and raises `InvalidVersion`.
4. Run **Release.elsa**. Green indicates active work, including all three platform checks, independent review and the approval wait. The source and diagram follow actual Native callbacks. The current editor selection uses an outline. Change files or edit the source while the decision is pending. The approval remains pinned and the highlights clear until the matching revision is visible again.

### How the proof works

`Language/LanguageService.cs` uses the parser, checker and catalog without referencing Studio or CodeMirror. Queries use UTF-16 offsets. For an incomplete expression the checker probes a temporary copy. It can recover a missing member or argument, although unrelated earlier syntax errors can limit suggestions. The compiler remains authoritative for execution. Formatting is explicit, available on valid documents, and checks the token stream and result before applying an undoable edit.

The local composition in `Runner/Contracts.cs` uses Elsa's public registrations and the public language extension contract. `Runner/RegisteredActivities.cs` derives compatible call signatures and invokes callbacks in scoped services. Review, approval, invoice delivery and platform providers are simulated. No remote activity discovery or arbitrary assembly loading is enabled.

The Studio module uses the shared editor adapter extension point. It streams up to 24 different active sets from the local run and briefly paces the first 12 for readability. The final state is always returned. This view samples Native turn boundaries. It does not single-step pure expressions or replay elapsed time. Running the CLI has no presentation delay. Language Server Protocol, AI assistance and full two-way graph editing remain outside this experiment.

## Try it

Run from `prototypes/elsascript` with the .NET 10 SDK.

```sh
dotnet run --project Runner -- try
```

Choose the first source, **release.elsa**, then **lost**. An early macOS runner fault lets the other branches finish. Retry macOS, inspect the evidence and choose held or approved. Compare with **failed**. A negative test blocks the release normally. The fixture never publishes an actual application.

To edit, copy an example anywhere, change the text and pass the new file to `try`. Try changing `limit 2` to `limit 1` in the list example. The machine count changes and the independent review can still overlap. The original source examples are unchanged from the 0.1 design.

### Commands

```sh
dotnet run --project Runner -- check examples/release.elsa
dotnet run --project Runner -- plan examples/release.elsa
dotnet run --project Runner -- catalog
dotnet run --project Runner -- run examples/release-list.elsa --state /tmp/my-elsa-run.json
dotnet run --project Runner -- show /tmp/my-elsa-run.json
```

The host prints JSON with a task ID for an outstanding approval. A second process can run `decide STATE TASK Sipke approved`, `decide STATE TASK Sipke held`, `replace STATE TASK Sipke` or `cancel STATE`. A replaced candidate starts a new round in the same run. Use the new task ID. A lost runner returns code 1 and a list of eligible frames. Use `retry STATE FRAME`. When there is one eligible frame the frame argument is optional. Commands that fail validation return 2. A pending owner choice returns 0. A completed negative business decision returns 0.

For your own file, use `--entry NAME` and `--input '{"name":"value"}'`. The first workflow is the default entry. Only the examples have built-in default arguments. Use `--scenario` with `clear`, `failed`, `lost`, `two-lost`, `timeout`, `replace`, `blocked` or `review-unavailable`. These affect local fixtures. There are no live agents, package feeds, CI jobs, notifications or release systems.

## How it works

- **Language** tokenizes, parses and checks the source. It resolves workflow and activity signatures, types and branch scopes before scheduling any effect. Source locations survive compilation. No JavaScript or arbitrary CLR calls are evaluated.
- **Native** lowers each sequential scope to a small instruction sequence inside an Elsa Native composite. Each activity gets its own node. Scope state, continuations, handler stacks and join records live in Native frames. Calls and joins yield to Elsa. The original Native model schedules branches and timer waits. Results follow declaration or input order. A concurrency bound counts suspended iterations. Faults drain and aggregate with their paths. A normal negative check remains data.
- **Runner** supplies the public Native turn boundary, virtual time, a local response queue and JSON checkpoints. The CLI uses the actual `NativeExecutionModel` in Durable mode. It reconstructs the model state between turns. A completed operation is delivered to its outstanding frame via a Native composite signal. The fixture records actual evidence before accepting a ready report. A pinned copy of source and entry travels with the run.
- **Recovery** keeps a Native checkpoint immediately before the first runner loss. The offline provider permits an explicit retry of that read-only check. The host replays model transitions using recorded sibling responses, validating the expected operation, frame, node and arguments. Only the selected provider is asked again. A divergent transcript or ambiguous target stops recovery. A changed retry path that introduces new work can therefore require manual resolution.

## Boundaries

This is an experimental binding of the design. It does not support importing arbitrary existing graphs, general graph-to-code conversion, production host persistence, general authorized effect recovery, hot migration or production identity. The language can target other operations through a supplied `Catalog` and `ActivityFactory`. The bundled fixture limits operations to its own catalog. A host must actually enforce permissions, version pinning, effect idempotency, external evidence, independent reviewer assignment and atomic candidate decisions. The local demo uses strings for identities and candidate IDs and a virtual clock for provider delays. The command-line actor argument is a fixture check, not authentication.

Studio binds to a random IPv4 loopback port, without sign-in. Use a trusted folder and a single local user. Saves compare the content revision and replace through a sibling temporary file. Uncoordinated external writers can still race the final filesystem rename. The local host keeps one pending run in memory, pinned to its original source. Opening another file or reloading the browser restores the decision and its evidence. Resolve pending decisions and event waits before starting another run. Use the CLI checkpoint commands for cross-process recovery. A package includes plaintext source and resolved versions. The runner compiles it with this fixture catalog on load. Preserve the matching runner build with the package.

Use trusted local files and sample data. Checkpoints contain plaintext source, arguments, state, task IDs and receipts. They are local user data, not tamper-proof tokens. Serialization tests establish local process restart only. Never pass secrets, live approval links or production data. Automatic host shutdown, distributed takeover and storage outages have not been qualified. There is no package or GA readiness claim.

This first edition uses a conservative type checker. It requires typed parameters, rejects recursion and bounds source, expansion, statement count and turns. It exposes native scope and call nodes in `plan` rather than a full designer graph for each individual operator. File state is protected against duplicate writers by a local lock and atomic replacement. Keep the state and lock files together. Rebuilding the compiler or changing a catalog while a run is open is unsupported.

## Verify

```sh
dotnet restore Tests --locked-mode
dotnet run --project Tests -c Release --no-restore
python3 smoke.py
python3 release_smoke.py
python3 extension_smoke.py
# After ./Studio/build.sh, with Playwright Chromium installed (or set PW_CHANNEL=chrome)
node Studio/verify.cjs "$demo/evidence"
```

The executable tests cover parser diagnostics, types, captured bindings, control flow, timed waits, nested bounded joins, negative results, multiple faults, selective retry, cancellation and supersession. The Python smoke test invokes a fresh .NET process per command and checks edited files, stale replies and two-step recovery across processes. It needs no external Python packages.
