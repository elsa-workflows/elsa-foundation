# ElsaScript 0.2 · Innovation

This is a local compiler, Studio and execution experiment for Elsa 4. The prototype is separate from the GA solutions, hosts, CI and public packages. The CLI uses Elsa's Native execution model and semantic version parser. The optional app composes the standard Studio shell with one extra feature and a local fixture host.

## Open Studio

From this directory, build with the repository .NET 10 SDK, Node and pnpm. The build reuses the Studio workspace and the checked-in dependency locks. Run the server against a disposable copy if you want to edit. Omit `--write` for a read-only mount.

```sh
./Studio/build.sh
demo=$(mktemp -d)
cp -R Demo/Workflows "$demo/"
dotnet Studio/bin/Release/net10.0/ElsaScript.Studio.dll --folder "$demo/Workflows" --write --open
```

In **Release.elsa**, change **Reassign after** from 24h to 12h. Check that the comment survives, undo the edit, then change it again. Save, reload and run. Choose **Approve** or **Hold** in the local fixture. Select **CheckPlatforms** to inspect its three branches. Use **New script** for a fresh file. The editor saves drafts even with diagnostics and runs only valid saved sources. A revision conflict preserves your unsaved text. Copy it before choosing Reload.

The JSON example and the compiled C# example are read-only. The latter is a regular `WorkflowDefinition` registered by this host. It never evaluates C# files from the mount. Sequence children render in order. Other opaque structures stay collapsed. The script diagram projects structured blocks and calls, with a single editable literal for the review timeout. The source remains authoritative.

See [Git releases and offline packages](Release.md) to try the entire release in a temporary repository. The CLI has one explicit remote write operation, `release publish`. The Studio host never invokes Git.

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

Studio binds to a random IPv4 loopback port, without sign-in. Use a trusted folder and a single local user. Saves compare the content revision and replace through a sibling temporary file. Uncoordinated external writers can still race the final filesystem rename. The local host keeps one pending approval in memory, pinned to its original source. Opening another file or reloading the browser restores the decision and its evidence. Decide before starting another run. Use the CLI checkpoint commands for cross-process recovery. A package includes plaintext source and resolved versions. The runner compiles it with this fixture catalog on load. Preserve the matching runner build with the package.

Use trusted local files and sample data. Checkpoints contain plaintext source, arguments, state, task IDs and receipts. They are local user data, not tamper-proof tokens. Serialization tests establish local process restart only. Never pass secrets, live approval links or production data. Automatic host shutdown, distributed takeover and storage outages have not been qualified. There is no package or GA readiness claim.

This first edition uses a conservative type checker. It requires typed parameters, rejects recursion and bounds source, expansion, statement count and turns. It exposes native scope and call nodes in `plan` rather than a full designer graph for each individual operator. File state is protected against duplicate writers by a local lock and atomic replacement. Keep the state and lock files together. Rebuilding the compiler or changing a catalog while a run is open is unsupported.

## Verify

```sh
dotnet restore Tests --locked-mode
dotnet run --project Tests -c Release --no-restore
python3 smoke.py
python3 release_smoke.py
# After ./Studio/build.sh, with Playwright Chromium installed (or set PW_CHANNEL=chrome)
node Studio/verify.cjs "$demo/evidence"
```

The executable tests cover parser diagnostics, types, captured bindings, control flow, timed waits, nested bounded joins, negative results, multiple faults, selective retry, cancellation and supersession. The Python smoke test invokes a fresh .NET process per command and checks edited files, stale replies and two-step recovery across processes. It needs no external Python packages.
