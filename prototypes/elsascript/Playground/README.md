# ElsaScript with current Studio

The playground builds the shell, Studio API, editor and shared workflow canvas from this checkout. The CLI built from this checkout owns the project, workflow execution, installed extensions and both SQLite stores. The opt-in `ElsaScriptPinnedRuntime` build uses current compiler and host sources with the extracted 0.15 kit's Elsa contracts. It writes separate restore locks under `obj` and leaves the released package locks unchanged. The two processes keep incompatible versions of the serialization libraries apart. Only the local script API crosses the boundary.

## Start a local session

From `prototypes/elsascript`, set `kit` to an extracted 0.15 kit. Use the repository SDK, pnpm and Node versions. The following commands build the frontend and both hosts and prepare a fresh project. Only restore packages that you trust.

```sh
work=$(mktemp -d)
./Studio/build.sh
dotnet publish Playground -c Release --no-restore -o "$work/studio"
pin=(-p:ElsaScriptPinnedRuntime=true -p:ManagePackageVersionsCentrally=false -p:RestoreLockedMode=false -p:NuGetAudit=false)
dotnet restore Tool "${pin[@]}" --packages "$work/cache" --source "$kit/packages" \
  --source "$HOME/.nuget/packages" --configfile "$kit/offline.config"
dotnet publish Tool "${pin[@]}" -c Release --no-restore -o "$work/backend"
cp -R "$kit/CliSamples/Plant" "$work/project"
cp CliSamples/Warehouse.elsa "$work/project/Workflows/"
"$work/backend/ElsaScript.Cli" restore --project "$work/project" --source "$kit/packages" --trust
echo "$work"
"$work/backend/ElsaScript.Cli" studio --project "$work/project" --write --json
```

Keep that process running. In another terminal, set `work` to the printed directory and `backend` to the exact loopback URL from the last command, including `/elsascript`.

```sh
"$work/studio/ElsaScript.Playground" "$backend"
```

Open the **second** URL to use the current Studio shell. An optional second argument sets the Studio port. By default both hosts let the OS choose free loopback ports. Stop Studio and then the backend with Ctrl+C. Keep the project directory for future runs. These unauthenticated development hosts are for local use only.

## Inspect a run

**Runs** and **Draft runs** open separate Studio collections. Search by workflow, run ID or order reference. Open a row to inspect the timeline, recorded activity cards and the exact source used by the run. Select a step or card to highlight the matching source location. Parallel branches appear side by side. The run diagram shows only recorded steps. Each retry has its own occurrence. Opening a new execution goes straight to its details.

When you open an ElsaScript file, **Studio canvas** shows the workflow from top to bottom. Decisions split into **Yes** and **No** paths. A return ends its path. Select a card to jump to the script, or choose **Outline** to inspect the nesting. JSON files open in Outline by default.

The shell reuses the Studio collection, activity renderer, canvas controls, status badges, timestamps and copyable IDs. The CLI owns the run store and available actions. The script canvas stays read-only. Source edits, including four-space Tab indentation and Shift+Tab outdent, belong in the editor. Esc then Tab moves keyboard focus out of the editor.

Open **Warehouse.elsa** and expand **CheckStock**, **Check quantities** and **ReviewReservation**. Select **Run draft**, approve the reservation and look for **Ready to reserve**. Set `units` to 15 and run again to see the early return.

## Check the integration

With both builds available, run this from `prototypes/elsascript`. It starts independent test processes with disposable data and checks the browser origin, editor, draft, publication, approval, JSON diagram, C# child and a local activity that resumes after a restart.

```sh
PW_CHANNEL=chrome ELSASCRIPT_PLAYGROUND="$work/studio/ElsaScript.Playground" \
  node Studio/verify-cli.cjs "$work/evidence" "$work/backend/ElsaScript.Cli" "$kit/packages"
```
