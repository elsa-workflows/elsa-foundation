# Elsa Playground

Run the ElsaScript compiler and Native workflow model in a browser worker. The UI shares the Studio source editor, syntax highlighting, completion and syntax tree. The script diagram shows the script structure. The separate **Designer** workspace uses Studio's sequence, flowchart and BPMN canvas components. Each workspace keeps its own authoring model.

Scroll inside the editor or drag the diagram to explore a long workflow. Select an activity to jump to its source. On narrow screens, switch between **Script** and **Diagram**. Output stays visible and long activity logs scroll within the panel.

## Take the tour

1. Run **Order approval** with an amount of 750. Act as the manager and choose **Approve** or **Reject**.
2. Enter 250 and run again. Check the automatic result.
3. Replace 500 with 100 in the condition. Run with 250 and make the decision again.
4. Choose **Delivery reminder** and watch two virtual days pass. Inspect the messages in Output.
5. Try **Busy supplier** with the order set to `outage`. Compare its three attempts with a normal order.
6. Choose **Check the warehouse**. Expand **CheckStock** to inspect the two parallel checks, then **Check quantities** to inspect the early returns. Run with 8, 15 and 50 units.
7. Open **Activity library** to see signatures, imports and simulated behavior. Try Ctrl+Space in the editor.

Share links contain source and inputs in the URL fragment. Treat links as readable by anyone who receives them. A shared file opens for inspection and requires an explicit run. Download saves the source only. The target host must supply matching imports.

## Build a visual workflow

1. Choose **Designer**. The first sequence asks for approval and posts the decision to a simulated channel. Select the approval card to change its title, then run and choose **Approve**.
2. Drag **Delay** between the steps. Set the duration to `2h`, run again and choose **Reject**. Check the elapsed virtual time and message.
3. Select **Post Message**. Its text comes from the approval's `action` output. Move the message above the approval to see the validation error, then undo the move with the arrow controls.
4. Choose **Sequence → New sequence**, then **Try a scripted activity**. In the warehouse script, `export activity CheckStock` makes a card available. `ReserveBoth` stays private.
5. Choose **Use CheckStock in the designer**. Add **CheckStock** followed by **Reserve Stock**. Set **Units source** to **1. CheckStock · motors**. Run to reserve the available motors. Select **CheckStock → Edit activity** to return to the declaration.

Select an activity to append it, drag it to an insertion point or use a plus button to choose a position. On small screens switch among **Activities**, **Canvas** and **Properties**. The result is the last step that returns a value. The log shows calls to simulated activities.

## Follow a flowchart

1. Choose **Designer → Flowchart**. Run the example twice. **Approve** ships the order and posts the tracking number. **Reject** sends an email instead. Follow the green path and compare the log entries.
2. Drag a card to move it. Drag an outcome to another card’s input to connect it. You can also select a destination under **Properties → Connections**. Double-click a line or choose **No connection** to remove it. Select **Auto-layout** to arrange the cards.
3. Choose **Flowchart → New flowchart**. Add **Stock On Hand**, **At Least**, **Post Message** and **Send Email**. Connect **Done** on the first card to **At Least**. Select **1. Stock On Hand** as its **Value source**, then connect **True** to the message and **False** to the email. Compare thresholds of 10 and 13 with 12 motors on hand.
4. Try an exported activity that returns a Bool in place of **At Least**. Use **Make start** to change the entry point when you insert a step ahead of it.

Each outcome has at most one destination. A card with no outgoing connections ends a run. Connect both outcomes of a branching card to continue. Paths can converge. A result is available only if every path to the receiving card passes through its producer. Every card must be reachable and have a path to an end. The browser stops after 64 card visits, even when a loop has an exit.

## Try BPMN

1. Choose **Designer → BPMN → Run workflow**. The first parallel gateway starts a stock check and a two-hour timer. Watch the second gateway wait for both. Choose **Approve** to ship the order. Run again and **Reject** to send a simulated email. Select a log entry to locate its task.
2. Select the clock and change **Timer duration** to `PT45M`. Select **Approved? → Swap outcomes**. Run again and inspect both the time and the changed path.
3. **Export XML** downloads a BPMN 2.0 `.bpmn` file. Choose **BPMN → Import BPMN XML** to open it. Review the diagram and select **Run workflow** yourself. Loading a file never starts a run.
4. Choose **BPMN → New BPMN process**. Add **Start event**, **Ship Order** and **End event**. Drag between handles or select each source and use **Connect to** in Properties. Select **Auto-layout** and run.
5. Add **Request Approval** before an **Exclusive gateway** for an approval decision. Connect the approved path first, then the default path. A parallel gateway starts all connected paths and waits for all its incoming flows.

### Browser simulation and XML scope

The WebAssembly worker reads the process through `Bpmn.Interchange` and runs it with `Bpmn.Runtime.InMemory` and `Bpmn.Semantics` 0.5.0. The host supplies simulated task results, user responses, the approval condition and a virtual clock. The diagram highlights the interpreter's token history and pending work. Each run starts with fresh state. This preview is independent of Elsa 4.0 publication and durable execution.

Use a single acyclic process with one plain start, plain ends, tasks, user approvals, service tasks, parallel gateways, exclusive approval gateways and intermediate duration timers. Durations use whole days, hours, minutes or seconds such as `P1D` or `PT30S`. An exclusive split requires a single upstream approval and two paths. The condition text is `approved`. The other path is the gateway’s default. Custom expressions, arbitrary scripts, subprocesses, collaborations and external implementations are outside the profile. The preview limits a process to 40 elements, 80 flows and 200,000 XML characters. A run stops after 64 work turns.

Imported service and generic tasks need a simulated activity selected in **Properties**. A user task prompts for approval. Standard XML carries the graph, names, timers and diagram bounds. Playground-specific `elsa:activity` and `elsa:inputs` attributes in `urn:elsa:playground:simulation:1` preserve the browser bindings and literal inputs. Other tools may ignore those attributes. Export rebuilds diagram sizes and connectors and normalizes metadata. Keep the original file for fidelity outside this subset. Unsupported process elements and conditions are rejected before replacing the current draft.

## Keep a visual workflow

**Save draft** keeps one sequence, one flowchart and one BPMN process in this browser. Use **Open saved draft** from the corresponding menu after a reload. For sequences and flowcharts, **Download** saves a playground-specific JSON file, which **Open playground JSON** reopens in the same designer. When a workflow uses an exported activity, the file includes the entire current script. Review it before running or sharing. Changing the open script changes the available exports. The playground blocks execution and saving if a required export disappears.

## What runs in the browser

The visual workspace uses Studio's `SequenceDesigner`, `GraphAuthoringCanvas`, activity nodes and workflow adapter. The browser host supplies a limited catalog and property inspector. It supports ordered steps, literal String, Int, Bool and Duration inputs, flat records and compatible outputs from earlier steps. A visual workflow may contain up to 40 steps. A script containing exported activities still needs a workflow entry point. Exports are available to this designer only.

For sequences and flowcharts, the adapter compiles a temporary workflow from catalog calls and validated data bindings. The same WebAssembly worker checks and executes it through ElsaScript and the Native runtime. The generated source is an implementation detail. The playground format carries simulation activity IDs and result references. It cannot be published directly to a Studio server. Server plugins, shared drafts, durable run history and publication services remain outside the experiment.

## Execution boundary

ElsaScript uses the 0.15 scenario runner with a per-run simulation in place of recorded replies. The browser has no connection to a Studio host. Human decisions pause the worker. Stock, customers, messages, shipping, records and supplier calls are local fixtures. Changes disappear after each run. There is no durable execution storage, external delivery, arbitrary package installation or server-side script execution. A page refresh discards unsaved work.

The worker limits source and input size, uses the Native turn limit and can be stopped during a run. Keep untrusted code out of privileged origins. Run the playground on a separate origin from Studio, with no business credentials or access to the host. A browser worker is not a hard memory quota.

## Build and verify

Use .NET 10, the pinned Studio workspace dependencies and the extracted ElsaScript 0.15 package feed. From this directory, set `kit` to the kit directory and run the following. The offline restore needs the .NET browser runtime, linker packages and version 0.5.0 of Bpmn.Runtime.InMemory, Bpmn.Semantics, Bpmn.Interchange and Bpmn.Model in the package cache. If needed, add the NuGet.org source for the initial restore.

```sh
work=$(mktemp -d)
pnpm --dir ../../../studio install --frozen-lockfile
dotnet restore -p:ElsaScriptPinnedRuntime=true -p:ManagePackageVersionsCentrally=false \
  -p:RestoreLockedMode=false --packages "$work/cache" --configfile "$kit/offline.config" \
  --source "$kit/packages" --source "$HOME/.nuget/packages" -p:NuGetAudit=false
./build.sh "$work/site"
python3 -m http.server 8140 --bind 127.0.0.1 --directory "$work/site"
```

With Chrome installed, run these checks from this directory.

- `node verify.cjs http://127.0.0.1:8140` exercises the script examples, editor, worker and mobile execution.
- `node verify-visual.cjs http://127.0.0.1:8140` covers the sequence designer, bindings, scripted activities and draft handling.
- `node verify-flowchart.cjs http://127.0.0.1:8140` covers canvas wiring, branching, loops, positioning, saved files and mobile editing.

- `node verify-bpmn.cjs http://127.0.0.1:8140` checks gateway execution, the virtual clock, approval resumption, importing external tasks, XML round trips, rejected imports and mobile editing.

Use a fresh output directory for each build. Publish only its static contents at the origin root, serving WebAssembly as `application/wasm`.

The build preserves the browser assembly and JSON reflection metadata. The SDK reports trim warnings for the pinned libraries. Run the browser checks against the published assets after each runtime change. The final build step removes local build directories from CodeView debug records in the deployment copy and updates the .NET asset hashes.
