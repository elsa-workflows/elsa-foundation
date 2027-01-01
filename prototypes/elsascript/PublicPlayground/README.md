# Elsa Playground

Run the ElsaScript compiler and Native workflow model in a browser worker. The UI shares the Studio source editor, syntax highlighting, completion and syntax tree. The script diagram shows the script structure. The separate **Designer** workspace uses Studio's editable sequence designer. Each workspace keeps its own authoring model.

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

**Save draft** keeps one visual definition in this browser. Use **Sequence → Open saved draft** after a reload. **Download** saves a playground-specific JSON file, which **Sequence → Open playground JSON** reopens. When a sequence uses an exported activity, the file includes the entire current script. Review it before running or sharing. Changing the open script changes the available exports. The playground blocks execution and saving if a required export disappears.

## What runs in the browser

The visual workspace uses Studio's `SequenceDesigner`, activity nodes and workflow adapter. The browser host supplies a limited catalog and property inspector. It supports ordered steps, literal String, Int, Bool and Duration inputs, flat records and compatible outputs from earlier steps. A sequence may contain up to 40 steps. A script containing exported activities still needs a workflow entry point. Exports are available to this designer only.

The adapter compiles a temporary workflow from catalog calls and validated data bindings. The same WebAssembly worker checks and executes it through ElsaScript and the Native runtime. The generated source is an implementation detail. The playground format carries simulation activity IDs and result references. It cannot be published directly to a Studio server. Flowchart and BPMN editing, server plugins, shared drafts, durable run history and publication services remain outside the experiment.

## Execution boundary

The browser uses the 0.15 scenario runner with a per-run simulation in place of recorded replies. The browser has no connection to a Studio host. Human decisions pause the worker. Stock, customers, messages, shipping, records and supplier calls are local fixtures. Changes disappear after each run. There is no durable execution storage, external delivery, arbitrary package installation or server-side script execution. A page refresh discards unsaved work.

The worker limits source and input size, uses the Native turn limit and can be stopped during a run. Keep untrusted code out of privileged origins. Run the playground on a separate origin from Studio, with no business credentials or access to the host. A browser worker is not a hard memory quota.

## Build and verify

Use .NET 10, the pinned Studio workspace dependencies and the extracted ElsaScript 0.15 package feed. From this directory, set `kit` to the kit directory and run the following. The restore also needs the .NET browser runtime and linker packages from the SDK or NuGet cache.

```sh
work=$(mktemp -d)
pnpm --dir ../../../studio install --frozen-lockfile
dotnet restore -p:ElsaScriptPinnedRuntime=true -p:ManagePackageVersionsCentrally=false \
  -p:RestoreLockedMode=false --packages "$work/cache" --configfile "$kit/offline.config" \
  --source "$kit/packages" --source "$HOME/.nuget/packages" -p:NuGetAudit=false
./build.sh "$work/site"
python3 -m http.server 8140 --bind 127.0.0.1 --directory "$work/site"
```

With Chrome installed, run `node verify.cjs http://127.0.0.1:8140` and `node verify-visual.cjs http://127.0.0.1:8140` from this directory. The second check exercises Studio drag and drop, data binding, approval, virtual time, invalid order, local storage, file import, private and exported activities, and mobile editing. The check covers all examples, both approval paths, retry exhaustion, keyboard editing, sharing, download, package rejection, stopping and mobile execution. Use a fresh output directory for each build. Publish only its static contents at the origin root, serving WebAssembly as `application/wasm`.

The build preserves the browser assembly and JSON reflection metadata. The SDK reports trim warnings for the pinned libraries. Run the browser checks against the published assets after each runtime change. The final build step removes local build directories from CodeView debug records in the deployment copy and updates the .NET asset hashes.
