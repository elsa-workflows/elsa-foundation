# ElsaScript 0.10 · Embed a production order workflow

This is a local innovation build for Elsa 4. The manufacturer is a separate .NET 10 application. It has no project references to Elsa, the invoice demo, the CLI or the example activity packages. Its optional Studio integration runs against the same application registrations and publication store as the command line.

## Try it in Studio

Extract the runnable kit. On macOS open **Try Manufacturer.command** with the ASP.NET Core 10 runtime or SDK installed. The first launch installs v1, starts a five-unit order and installs v2 while approval is pending. Allow time for three separate processes to prepare the store. Subsequent launches reopen it.

1. Open **FulfilOrder.elsa** and look at the frame and motor checks in the diagram. **Compare** shows the currently published sourcing policy, v1.1.0.
2. Select **Dispatch.json** to inspect a separate hand-authored sequence. Only this file was opted in for JSON inspection. Return to **FulfilOrder.elsa**.
3. Choose **Runs**, select **po-1041** and approve it. The original order waits for the supplier retry, then reports **PO-1041 confirmed by Foundry North**. The C# child link shows v1.0.0.
4. Choose **Back to editor**, then **Run published** and approve **po-1042**. Expect **Foundry West** and a child link to v1.1.0. Open the child to see its typed result.
5. Under **Workflow inputs** change `units` to 24 and run the publication. Only 12 motors are available. The order returns **Backordered** without approval or a supplier request.

The first order reaches the C# call *after* v2 is installed. Its parent publication already holds the original child artifact. Approval starts that exact workflow. The parent script is identical in both builds. A dependency change is enough to produce a new parent publication. Neither starting a run nor reaching a call reselects dependencies.

Studio mounts the published application's source files read-only by default. You can run a draft or publish the saved script. The application supplies a separate store and simulated supplier for drafts. In your application, isolate external systems too if you need side-effect-free testing.

Use one process per workspace. Stop Studio with Control+C before using the CLI against the same store. The Mac launcher retains data under `~/Library/Application Support/ElsaScript Innovation/0.10/Plant`. An interrupted first launch may leave a Preparing directory. Preserve it for inspection. If no first launch is still running, remove just the empty `.preparing` lock directory with `rmdir` and reopen the launcher. Use the commands below with a new directory to repeat the example without touching existing orders.

## Run on the command line

From the kit root with a POSIX shell and ASP.NET Core 10, or use equivalent paths in PowerShell.

```sh
state=$(mktemp -d)
dotnet v1/Manufacturer.dll deploy "$state"
dotnet v1/Manufacturer.dll order "$state" po-1041 5
dotnet v2/Manufacturer.dll deploy "$state"
dotnet v2/Manufacturer.dll studio "$state" --open
```

For headless use, the order command returns JSON. Use its `run` and `task.id` with `approve STATE RUN TASK` or `reject STATE RUN TASK`. `show STATE RUN` reads a snapshot and `wait STATE RUN` waits for a terminal state. An approval can return while the workflow waits for its retry. The CLI has a 90-second operation timeout. A run can outlive the client.

## Add ElsaScript to your application

The [manufacturer project](Manufacturer/Manufacturer.csproj) is the smallest complete example in the kit. The same [service registration](Manufacturer/Program.cs) works in an existing Elsa runtime service collection. Register activities with Elsa as usual. The script host obtains their contracts from that registry.

```csharp
services.AddSingleton<Inventory>();
services.AddActivity<StockOnHand>();
services.UseElsaScript(script => script
    .AddDirectory(Path.Combine(AppContext.BaseDirectory, "Workflows"))
    .AddExtension<Resilience>()
    .ExposeActivities(a => a.Type == "Plant.StockOnHand")
    .ExposeWorkflows("default", id => id == "plant.sourcing"));
```

This excerpt exposes a single leaf activity and the C# import. The complete app adds the supplier, local manager, parent visibility, order reference and branch labels. `UseElsaScript` is the opt-in registration for 0.10. Both exposure policies start closed. Pass an explicit policy for each surface you need. The original lower-level `AddElsaScript` API retains its existing default. Choose one registration per shell.

| Local package | What it provides |
| --- | --- |
| ElsaScript.Hosting | Compilation, directory mount, activity discovery, published calls, execution and bundles in a configured Elsa runtime |
| ElsaScript.Hosting.Sqlite | Optional local Elsa composition with SQLite, scoped execution, tasks, history and cancellation |
| ElsaScript.Studio.Local | Optional, loopback-only Studio shell and shared ElsaScript editor using application services |
| Example.Resilience | Independently packaged retry block and uppercase function used by the order workflow |

The first three are `0.10.0-innovation`. The extension is `1.0.1-innovation`. The feed contains local builds of the required Elsa modules. Keep it separate from production sources. A Web SDK project supplies static web assets for the optional Studio package. Its shell settings are scoped under `ElsaScript.Studio.Local/`.

**Publishing.** Configure one trusted, flat directory per shell. Use a fresh service scope for a publication operation. Resolve `ScriptMount` and `ScriptDirectory`, call `mount.DiscoverAsync(scripts, token)`, then publish a selected entry with `scripts.PublishAsync(entries[id], token)`. An explicit deploy publishes the manufacturer's C# policy first, then discovers and publishes the script. Existing publications stay active until changed. Discovery ignores unrelated files and hidden scripts, refuses linked scripts and rejects duplicate IDs. There is no file watcher or implicit publication on boot.

**Calling.** In a new runtime scope, call `scripts.LoadWorkflowsAsync(token)` then `scripts.StartPublishedAsync(id, inputs, token)`. The catalog is a snapshot for the scope. Start a new scope to see later publications. Callers import the [C# workflow](Manufacturer/SourcingPolicy.cs) through its typed contract. A compatible child and the registered activity implementations must remain available for old orders.

**Studio.** The app passes live and isolated draft scope factories to `ScriptStudio.RunAsync`. Only explicitly named adjacent JSON files appear, by passing `jsonFiles: ["Dispatch.json"]`. They support inspection only. Script discovery and publication consume `.elsa` files. Set `writable: true` only for a trusted development source directory. Use your own identity, authorization, tenant isolation and task access in a deployed application. This single-manager example is a local developer tool.

## Reproduce with no checkout

From the kit root, install the .NET 10 SDK and Python 3.9 or later. Choose a new output directory.

```sh
python3 -B Manufacturer/prove.py --feed packages --output rebuilt
```

The proof copies the project outside the repository, restores from only the local feed into an empty cache, publishes two application assemblies and removes the build workspace before running them. It checks matching script and host bytes, publication identity, independent processes, branch histories, child identities, actual simulated supplier receipts and refusal paths. Inspect `rebuilt/orders`. Both versions use ElsaScript 0.10. This tests an application upgrade, without asserting storage migration across ElsaScript releases.

## Rebuild the feed from the innovation checkout

In `prototypes/elsascript`, first build the Studio client as described in the prototype README. Then run the following, using a fresh feed and a new output directory.

```sh
dotnet build Studio -c Release
dotnet build LocalStudio -c Release
python3 -B local_feed.py /tmp/plant-feed
python3 -B Manufacturer/prove.py --feed /tmp/plant-feed --output /tmp/plant-proof
PW_CHANNEL=chrome node Studio/verify-manufacturer.cjs /tmp/plant-shots /tmp/plant-proof/v2/Manufacturer.dll /tmp/plant-proof/v1/Manufacturer.dll
```

The pack script uses the restored graph and prebuilt assets. It never pushes packages. A new compilation may yield different hashes. Use the same feed to reproduce this build.

## Limits

The operator, parts inventory and supplier are simulated. No purchasing or shipping system is contacted. The application uses real Elsa user tasks, durable child execution, delays and SQLite persistence. The supplier deduplicates replay of a logical activity effect per run. It does not deduplicate independently submitted orders by order number. The two publication operations are individually version-checked and are not an atomic multi-workflow deployment. A failed second publication can leave a newer child active while existing parent publications keep their old pins. Correct the script and deploy again. Keep the matching binaries and databases together. No multi-node, production security, unrelated store upgrade or global exactly-once guarantee is implied.
