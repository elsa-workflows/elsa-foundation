# Elsa Playground

Run the ElsaScript compiler and Native workflow model in a browser worker. The UI shares the Studio source editor, syntax highlighting, completion and syntax tree. The standalone diagram shows the script structure. It has no editing authority over the source.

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

## Execution boundary

The browser uses the 0.15 scenario runner with a per-run simulation in place of recorded replies. The browser has no connection to a Studio host. Human decisions pause the worker. Stock, customers, messages, shipping, records and supplier calls are local fixtures. Changes disappear after each run. There is no durable storage, external delivery, arbitrary package installation or server-side script execution. A page refresh discards unsaved work.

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

With Chrome installed, run `node verify.cjs http://127.0.0.1:8140` from this directory. The check covers all examples, both approval paths, retry exhaustion, keyboard editing, sharing, download, package rejection, stopping and mobile execution. Use a fresh output directory for each build. Publish only its static contents at the origin root, serving WebAssembly as `application/wasm`.

The build preserves the browser assembly and JSON reflection metadata. The SDK reports trim warnings for the pinned libraries. Run the browser checks against the published assets after each runtime change. The final build step removes local build directories from CodeView debug records in the deployment copy and updates the .NET asset hashes.
