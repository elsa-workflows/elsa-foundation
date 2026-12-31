# ElsaScript 0.9 · From registration to a pinned run

For the original source build use revision `a3ebd463ca`. For the current shell follow the [playground instructions](Playground/README.md).

Open **Try Connected.command** on macOS with the .NET 10 ASP.NET Core runtime or SDK. The first launch copies nine samples into `~/Library/Application Support/ElsaScript Innovation/0.9/Workflows`. Subsequent launches reuse that directory and its hidden `.elsa-runtime` and `.elsa-drafts` stores. Stop the process with Control+C before reopening it. Use one process per store.

For an isolated copy from the extracted kit, run these commands from its root. Keep the printed path for restarts.

```sh
work=$(mktemp -d)
cp -R Demo/Connected "$work/Workflows"
cp Demo/Upgrades/*.elsa "$work/Workflows/"
cp Demo/Versioned/CheckPlatforms.elsa "$work/Workflows/"
cp Demo/Versioned/Release.elsa "$work/Workflows/VersionedRelease.elsa"
echo "$work/Workflows"
dotnet ElsaScript.Studio.dll --host "$work/Workflows" --write --open
```

From the innovation checkout, first run `./Studio/build.sh`, then use `Studio/bin/Release/net10.0/ElsaScript.Studio.dll` instead. Omitting `--write` protects the source files. Starting runs and answering tasks still write to the local Elsa store. Use `--runs` with exported snapshots for read-only inspection.

## Try four scripts

1. **Shipping.elsa** uses a pure function from Resilience and an aliased, automatically discovered Elsa activity. Hover over `quote` to see the registered version. Choose **Studio canvas** and select either call. Choose **Publish and run**. Inspect the result of 100 EUR with outcome **Oversize**. Select a step to locate its call in the pinned source. Edit the weight to 5, save and run again. Compare the two runs under **Runs**. The second quote is 20 EUR with outcome **Standard**.
2. **Parcel.elsa** comes from an independent activity library. Delete its import, shorten `labelParcel` to `lab`, place the caret in that name and press Control+Space. Accept the suggestion to add the import. Save and run to get **Parcel to Amsterdam**. Try importing `internalRate` from the same package. The host excludes it and explains the refusal. Reload to discard that edit.
3. **Invoice.elsa** keeps two explicit adapters. Publish with the example inputs, then stop the host while the manager's task is open. Reopen the same directory, choose **Runs** and approve. A local gateway declines the first attempt. The retry package schedules a 15-second timer. The host recovers the wait and completes delivery. Check the invoice ID beside the decision controls. The application adds this reference to the first scheduled step in the durable journal. A rejection ends the run without touching the gateway. The identity and gateway are simulated. No invoice leaves this machine.
4. **Release.elsa** runs three simulated platform checks with at most two active at a time. Review the release while checks proceed. Select a step to locate its occurrence in the pinned source. Follow the [restart and cancellation walkthrough](Composition.md).

**New script** creates a greeting with an explicit ID. Invalid drafts can be saved. A run requires a valid saved entry and matching inputs. A file changed on disk must be reloaded before publication. Publication and start are separate Elsa operations. A later dispatch failure can leave a published artifact.

## Embed the adapter

An activity author needs only the public Elsa activity contracts. See [Fulfillment](Extensions/Fulfillment/Activities.cs). In a configured Elsa shell the application registers ordinary activities, dependencies and trusted script extensions. For example, an application that only quotes shipments could use this allowlist.

```csharp
services.AddElsaScript(new ActivityExposure(d => d.Type == "Shipping.CalculateShippingCost"))
    .AddScoped<Example.Shipping.RateTable>()
    .AddActivity<Example.Shipping.CalculateShippingCost>();
services.AddSingleton<IScriptExtension, Example.Resilience.Resilience>();
```

The [sample application](InvoiceHost/InvoiceFeature.cs) also enables parcel labels and three custom routes. Resolve `ScriptDirectory` within an Elsa persistence scope. Use `Discover(directory)` to check a complete directory for duplicate IDs, or `Compile(source, entry)` to prepare one selected file as Studio does. Call `PublishAndStartAsync(script, arguments, token)` to validate inputs, publish the executable and dispatch its exact artifact ID. A single-file publication can replace another file's active definition if both declare the same ID. Use distinct IDs.

- **Discovery** uses the shared [activity catalog](Activities/ActivityCatalog.cs). With no policy supplied, eligible discoverable registrations are offered. Applications should restrict exposure to trusted types. The host policy also applies to explicit routes. Trusted functions and blocks are installed separately. Script imports select installed exports and never download code.
- **Automatic binding** covers discoverable, replay-safe leaves with a `Module.Activity` name, ordinary string, Boolean and integer inputs and results, supported collections, named outputs and declared outcomes. One required input supports a scalar or record. Multiple or omittable inputs use a record. Outcome choices appear as `outcome`. The catalog excludes triggers, composites, connections, credentials, workflow state access, background work and unsupported shapes. Replay safety alone does not grant authorization.
- **Custom routes** replace automatic exposure of that activity type. They adapt domain records, fixed settings or failure outcomes. The durable host requires explicit adaptation for waits such as the manager's task. The original fixture runner additionally supports its own single-event suspension protocol.
- **Pinning** records the source, selected versions, activity contract digests, function signatures, argument mappings and expanded control flow in the artifact. Imports choose the newest compatible installed version within the requested major. A running script expects the exact resolved contract. Keep its matching implementations available. Digests cannot detect behavior changes behind identical metadata. This prototype does not migrate old stores.
- **Studio** uses the host's catalog for assistance, checks and visualization. Publication rechecks saved bytes and the current catalog. History reads the kernel journal, pinned executable and user tasks. Refresh updates the snapshot. Running views poll while work progresses. This is a trusted single-user loopback demo with a small local store. It reads all run histories and assumes one local manager. Restart after changing registrations. Use fictitious data.

The durable target supports typed calls within the same document, named parallel branches and parallel loops with an optional concurrency limit. See [versioned workflow calls](PublishedWorkflows.md) for publication rules and separate histories. The [upgrade walkthrough](Upgrades.md) covers the three callers, comparison, draft execution and deployment. The existing `--folder`, `--package` and `--runs` modes remain separate. The [invoice proof](Hosting.md) tests stopping both at approval and at the timer. The [parser comparison](ParlotLab/README.md) remains an isolated experiment.
