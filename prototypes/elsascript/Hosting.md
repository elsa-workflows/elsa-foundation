# ElsaScript · An invoice that survives its host

For the original source build use revision `a3ebd463ca`. For the current shell follow the [playground instructions](Playground/README.md).

A .NET 10 application opts in to ElsaScript. It uses Elsa's in-process kernel, the EF Core runtime artifact store, SQLite actor persistence and Elsa.UserTasks. Closing the process at a human task or a timer leaves the work in SQLite. The workflow never polls, sleeps or reads its source file during a resume.

For the live editor and approval controls in 0.9, see [Connected Studio](Connected.md). This walkthrough deliberately uses a separate host process for each operation and the read-only export viewer.

## Try it locally

The runnable kit includes the published applications. Open **Try Invoice.command** on macOS, or run the following command in the extracted kit with Python 3 and the .NET 10 ASP.NET Core runtime.

```sh
python3 invoice.py --studio
```

1. The console prints the path of a fresh local store and the host exits. Studio opens a read-only snapshot of the manager's task.
2. Return to the console and type **approve** or **reject**. The second host checks the open task, run ID and current task revision. Rejection finishes the run without touching the gateway.
3. On approval, refresh Studio when the console reports the first failure. The delivery activity has returned **Unavailable** and the retry extension has scheduled a 15-second delay. That host has also exited. The next host runs until the durable timer wakes the workflow.
4. Refresh after **Delivered**. Select the failed step, the delay and the successful second attempt. Both delivery attempts point to the same call. The delay points to the enclosing retry. Open **Run details** to compare the artifact and installed imports.
5. Press Return in the console to close Studio. The interactive run keeps its temporary directory so you can inspect it again.

The manager is a local demo identity. Delivery is a SQLite simulation with a unique row per run and effect key. No email, invoice or request leaves the machine. Use fictitious data. Local databases, the recovery key and the exported reports are private to the demo directory. Remove that directory when finished. Do not mount untrusted files.

## Reproduce from the innovation checkout

From `prototypes/elsascript`, use the repository SDK, pnpm and Node versions. The Studio build is required only for a browser.

```sh
dotnet restore InvoiceHost --locked-mode
dotnet build InvoiceHost -c Release --no-restore
./Studio/build.sh
python3 invoice.py --studio
```

For unattended verification, run `python3 invoice.py --proof /tmp/invoice-evidence`. The proof uses a disposable state directory. It starts another version while the first task is open, verifies both artifact IDs, reads the original task after restart, checks the timer on another fresh host, verifies the final output and queries the independent gateway ledger. It also checks stale and mismatched decisions, rejection, a three-attempt outage, a terminal incident, a dynamic literal refusal and duplicate discovery. The proof writes reports to the named evidence folder. To exercise the browser from the checkout, run the following after building Studio.

```sh
PW_CHANNEL=chrome node Studio/verify-invoice.cjs /tmp/invoice-browser \
  Studio/bin/Release/net10.0/ElsaScript.Studio.dll /tmp/invoice-evidence
```

To stop and resume the commands yourself, use `ElsaScript.InvoiceHost.dll` in the kit. From source the DLL is in `InvoiceHost/bin/Release/net10.0`. Each command opens the same store and exits. Run one host per store at a time. Use the run and task IDs from the JSON report.

```sh
state=$(mktemp -d)
host=ElsaScript.InvoiceHost.dll
dotnet "$host" start "$state" Demo/Hosted INV-1042
dotnet "$host" show "$state" "$run"
dotnet "$host" approve "$state" "$run" "$task"
dotnet "$host" wait "$state" "$run"
dotnet ElsaScript.Studio.dll --runs "$state/inspect" --open
```

Replace `approve` with `reject` to skip delivery. The reserved invoice IDs `OUTAGE` and `INCIDENT` exercise exhaustion and a genuine terminal fault. The host command timeout is 90 seconds. A timer can come due while no host is alive and will be serviced when the host runs again.

## Use the module

The optional source project is `Hosting/ElsaScript.Hosting.csproj`. In an Elsa shell, call `services.AddElsaScript()`, install trusted activities and register the script extensions and activity routes. See `InvoiceHost/InvoiceFeature.cs` for the whole configuration and `Demo/Hosted/invoice.elsa` for the source. Inside a scoped runtime service provider the application can then do this.

```csharp
var scripts = services.GetRequiredService<ScriptDirectory>();
var entry = scripts.Discover(directory)["invoice.delivery"];
await scripts.PublishAsync(entry, token);
var runId = await scripts.StartAsync(entry,
    new JsonObject { ["invoice"] = new JsonObject { ["id"] = "INV-1042" } }, token);
```

Discovery reads top-level `.elsa` files in ordinal order, compiles them and rejects duplicate entry IDs before publishing anything. Only entries with `@id` are advertised. Publication is explicit per definition. The source, instruction stream, selected import versions, arguments, child types, failure policy and locations travel in the executable. Its hash pins the runtime artifact independently of the human-readable version. The host reads the current activation slot revision and lets Elsa reject competing writers. An unchanged publication reuses its artifact. Existing instances keep their original executable. Keep the matching activity implementations installed.

The host and original local runner share one lowering pass and one instruction interpreter. The public Elsa composite persists its activation and schedules registered children through Elsa. The third-party Resilience package supplies the retry expansion. No retry keyword, grammar branch or engine change was introduced. A declared negative outcome is mapped to a script fault by its route. Elsa incidents remain terminal under the selected Fault strategy. An initial experiment that used an engine fault for the first declined attempt ended the run before the timer could resume it.

## Boundaries

- This optional host supports typed entry inputs, local control flow, installed block expansions, pure functions, compatible registered activities, explicit adapters and durable delay. The [release example](Composition.md) uses same-document calls, named parallel branches and bounded parallel loops. The [versioned example](PublishedWorkflows.md) adds calls to separately published definitions. The fixture editor, parallel examples and package runner remain available in their existing host. The demo maps a record to activity inputs and configures a failure outcome.
- This checkout's user task validator requires fixed literal fields. The manager and title are literal values. The demo does not implement dynamic assignment, external authentication or an inbox.
- In `--runs` mode Studio reads an atomic snapshot exported after a host command. It uses the artifact selected by Elsa's run header and ordered journal events. Refresh reads exports. It does not poll SQLite, resume an instance or write source. The invoice is authored on disk. The 0.4 Studio editor still runs its own fixture catalog.
- The proof covers local process exits, republishing, recovery and deduplication by the simulated gateway. It makes no distributed failover, arbitrary crash-window, real provider or exactly-once guarantee. The CLI and Studio use trusted local mounts. There is no public package, GA integration or service deployment.
