# Test and debug a workflow · ElsaScript 0.15

Start with **Try Tests.command** on macOS with the .NET 10 SDK. It copies [the finance workflow](RemotePlant/Finance.elsa) and [six cases](RemotePlant/Finance.tests.json) to a fresh directory, restores the bundled packages, runs all six cases and offers to pause before the first purchase.

## Run it yourself

From the extracted kit, use a fresh working directory and review the sample and packages before granting trust. In a POSIX shell run

```sh
kit="$PWD"
work=$(mktemp -d)
dotnet tool install ElsaScript.Cli --version 0.15.0-innovation --tool-path "$work/bin" \
  --configfile "$kit/offline.config" --add-source "$kit/packages"
cp RemotePlant/Finance.elsa RemotePlant/Finance.tests.json "$work/"
cd "$work"
export PATH="$work/bin:$PATH"
elsascript restore Finance.elsa --source "$kit/packages" --trust
elsascript test Finance.elsa
elsascript test Finance.elsa --case retry --trace
elsascript test Finance.elsa --case retry --break placeOrder
```

At the first purchase the virtual clock reads 86,400,020 ms. The two stock checks took 20 ms together and finance took one day. Press **n** and Enter to advance to the next call. The second purchase has the same arguments at 86,403,020 ms, three seconds later. Press **c** to continue to the next breakpoint or completion. **q** stops the session. A breakpoint uses the imported name as written in the workflow, including any alias. These are local call breakpoints. The debugger cannot attach to a running server or step through arbitrary expressions.

Try changing `amount > 10000` to `amount >= 10000` in your copy of the script. Run `elsascript test Finance.elsa --case threshold`. The unplanned finance request pinpoints the changed behavior at line 31. Restore the original rule to make the case pass.

## Write a case

Put an array in `Name.tests.json` alongside `Name.elsa`, or pass `--cases path/to/cases.json`. Use `--entry` for ambiguous workflow declarations. A script without any packages needs no restore. Here is a complete example for the invalid quantity branch.

```json
[
  {
    "name": "invalid",
    "inputs": { "order": "po-15", "units": 0 },
    "calls": [],
    "result": "Invalid quantity",
    "elapsedMs": 0
  }
]
```

Each case has a unique name, exact inputs, an ordered array of external calls and the expected JSON result. An empty array asserts that the workflow requests no external work. Use `elapsedMs` to check the final virtual time.

```json
{ "call": "stockOnHand", "args": ["frame"], "returns": 8, "atMs": 0, "afterMs": 20 }
```

- The runner checks the exact call name and positional arguments in dispatch order. Each call supplies either `returns` (including explicit null for Unit) or `fault` (a nonempty error code). A missing or extra call, type mismatch or unexpected result fails the case.
- Optional `atMs` checks the absolute start time. Optional `afterMs` schedules the reply relative to that start and defaults to zero. The virtual clock starts at zero for every case. Native timers and replies share a queue, ordered by due time and then scheduling order. Parallel replies can arrive in a different order than their requests.
- Local workflow bodies, native control flow, pure functions and block expansions execute. Imported activities, human tasks and published child workflows are simulated at their call boundaries. The test only checks the child contract and caller behavior. Use the [authoring proof](Authoring.md) for a real draft host, permissions and persistence across restarts.
- `--json` emits results and call traces. Exit 0 means every selected case passed, 1 means an assertion failed or the workflow faulted, and 2 means invalid setup or an aborted debug session. Ctrl+C returns 130. The runner limits each case to 4,096 Native turns. Trace data includes argument and return values. Use synthetic data.

## Host it

The [ElsaScript.Testing package](Testing/WorkflowTests.cs) accepts a compiled script and an entry name. A .NET caller can use the same cases and an optional asynchronous callback before each imported call.

```csharp
var tests = new WorkflowTests(Script.Compile(source, catalog), "FulfilOrder");
foreach (var scenario in WorkflowTests.Read(json))
{
    var result = await tests.RunAsync(scenario, token: cancellationToken);
    if (!result.Passed) throw new InvalidOperationException($"{result.Name} failed. {result.Error}");
}
```

The CLI builds its catalog from already trusted packages in a disposable host. It never implicitly restores packages or dispatches unmatched effects. Package initialization, feature registration, pure functions and block expansion still run as local .NET code with your permissions. Use trusted packages. The virtual clock controls modeled time only.

From the extracted kit, run `python3 -B Testing/verify.py --output verified-tests` with Python 3.9+ and the .NET 10 SDK. The proof checks repeated results, intentional failures, breakpoint controls, a three-day timer and hashes of the existing project state.
