# ElsaScript 0.7 · Qualify an Elsa 4 release

Use the [connected Studio host](Connected.md) with a fresh 0.7 workspace. Choose **Release.elsa**, open **Workflow inputs** to check the version, then choose **Publish and run**. All activity runs locally. Elsa handles scheduling, timers, persistence and the user task. The manager identity and platform farm are simulated. No binaries are built or published.

## Try stopping the host

1. Open **Runs** if you have left the execution view. Look for **checks** and **review**. Linux and Windows start together. Windows finishes first and frees a slot for macOS. Leave the review open.
2. Select **platform[1] · qualify · Windows**. The pinned source highlights the same call used by Linux and macOS. Each occurrence has its own execution history.
3. Stop the host with Control+C after Windows passes. You can change the return text in the local `ReleaseStatus` helper while the host is down. Reopen the same directory and choose **Runs**. The old run keeps the original source and executable. The SQLite owner can take several seconds to resume.
4. Choose **Approve**. After all checks pass, the result lists Linux, Windows and macOS in input order and reports **Ready for release**. **Reject** returns **Held** after the checks settle. Neither decision stops the other branch. Any edits apply on a new publication.
5. For two failures, publish with `{"version":"FAIL"}` and approve. Windows and macOS fail. The outer join reports `checks[1]` and `checks[2]` in that order. For cancellation, start another run, choose **Cancel run** and confirm. Remaining work stops when the kernel confirms termination. Work that finished before cancellation stays visible.

## Read the script

[Release.elsa](Demo/Connected/Release.elsa) declares one public entry and two helpers. The entry uses this expression.

```js
const { checks, review } = parallel {
    checks: CheckPlatforms(version),
    review: requestApproval({
        title: "Review Elsa 4 release",
        assignee: "manager"
    })
}
```

The check helper returns a typed array. Each iteration has its own locals, and at most two are active in this loop at once.

```js
workflow CheckPlatforms(version: String): String[] {
    const platforms = ["Linux", "Windows", "macOS"]
    return parallel for (platform of platforms) limit 2 {
        return qualify(version, platform)
    }
}
```

Only definitions with `@id` appear as launchable entries. Calling a definition by name binds its body in the same document, even if it also has an ID. The compiler checks argument and result types, rejects recursion and limits static expansion to 10,000 nodes. All calls belong to the same pinned artifact and run. There is no lookup of another published workflow, separate child instance or independent child version.

## What survives a restart

- The [publisher](Hosting/ScriptModule.cs) lowers scopes with the same instruction builder as the fixture runner. The [program](Hosting/ScriptProgram.cs) persists locals, stack, handlers and the continuation. Elsa schedules each activity or nested scope as a child.
- The [join](Hosting/ScriptJoin.cs) stores the iteration inputs, next index, active count, indexed results and faults. The [shared batch logic](Native/JoinFrame.cs) fills a free slot after a child settles. An empty map returns an empty array. Duplicate values keep separate indices. Supply a positive `limit` to bound concurrency. Omitting it allows all items to start. The limit applies per loop, not across the host. Keep inputs small.
- Script failures and adapter-declared outcomes can be caught. A join waits for all branches, then combines failures in declaration or input order. Nested paths are flattened. An actual Elsa incident follows the host's terminal fault strategy. A kernel cancellation ends the run outside the script's catch handlers. It cannot undo completed effects or guarantee that external operations stop.
- History pairs the activation ID and local sequence number with the parent occurrence, branch path and source location. The demo projects the version and platform names for display. Only project safe labels. The source and runtime state can contain private information.
- The demo sends a tenant- and target-scoped terminate command through the public SQLite operator ingress. It checks the observed run status before reporting cancellation and refuses late task decisions. This is a trusted single-user demo. Use the application's own authorization and operator APIs in a deployed system.

## Reproduce the proof

In the runnable kit use Python 3 and the .NET 10 ASP.NET Core runtime. In the innovation checkout build `InvoiceHost` in Release first.

```sh
python3 -B composition.py --proof "$(mktemp -d)"
```

The [proof](composition.py) runs each operation in a separate process with disposable state. The first process exits with Windows complete, Linux and macOS pending and a manager task open. The next process approves after a helper edit. The simulated [platform farm](InvoiceHost/Qualification.cs) records every start and resume in a separate SQLite audit with the process ID. The proof checks six callbacks, one start and one completion per platform. This demonstrates recovery across these orderly stops. It makes no general exactly-once claim for crashes between external effects and commits.

The proof also checks uncaught and caught failures, cancellation, a late decision, repeated helpers using automatic activity binding, duplicate and empty inputs, recursion, invalid arguments and invalid limits. To exercise Studio from the source checkout after building it, run the following command.

```sh
PW_CHANNEL=chrome node Studio/verify-release.cjs "$(mktemp -d)" Studio/bin/Release/net10.0/ElsaScript.Studio.dll
```

Use one host per store. The launcher uses a new directory for 0.7. Leave previous stores with their matching prototype builds. Keep the same installed activity implementations available to resumed runs.
