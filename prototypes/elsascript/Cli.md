# Run an ElsaScript file

Use the extracted 0.14 innovation kit with the .NET 10 SDK. On macOS, **Try CLI.command** installs a private copy under `~/Library/Application Support/ElsaScript Innovation/0.14`, copies the examples once, lists the manufacturer's requirements and opens a shell in **Samples/Standalone**. Reopening it keeps your edits and runs. The tool is on PATH in that shell only. If you used the launcher, run `cd ..` for the older examples below and skip the installation block.

For a manual install, open a shell at the root of the extracted kit. The commands below use a POSIX shell and a private tool directory. The supplied configuration clears other feeds.

```sh
export ELSA_FEED="$PWD/packages"
dotnet tool install ElsaScript.Cli --version 0.14.0-innovation \
  --tool-path "$PWD/bin" --configfile "$PWD/offline.config" --add-source "$ELSA_FEED"
export PATH="$PWD/bin:$PATH"
cd CliSamples
```

## From a file to a run

[hello.elsa](CliSamples/hello.elsa) needs no manifest, annotations, application or server.

```js
workflow Hello(name: String): String {
    return "Hello, " + name
}
```

```sh
elsascript hello.elsa --input '{"name":"Sipke"}'
elsascript run hello.elsa --input '{"name":"CLI"}' --json
elsascript check hello.elsa
elsascript approval.elsa --interactive
elsascript timer.elsa --input '{"message":"still working"}' --detach
elsascript list
```

The first command prints **Hello, Sipke**. A run ID goes to standard error. Use `--input @file.json` for a JSON object in a file. Choose `--entry NAME` when the file has several public workflows or several unannotated entries. Without `@id`, the identity uses the path relative to the workflow folder and the entry name. Renaming either starts a new history. Use an explicit `@id` to keep that history across moves.

**run** publishes locally and starts an instance. A matching publication is reused. Changed content without an explicit version takes the next local major version. An explicit version must advance for a changed publication. **check** compiles without publishing or starting the file. **catalog** lists available exports. The small default library includes `delay`, `Text` functions `upper`, `lower`, `trim` and the local `HumanTasks` approval. See [timer.elsa](CliSamples/timer.elsa) and [approval.elsa](CliSamples/approval.elsa).

## Approve a production order after the terminal exits

The [plant manifest](CliSamples/Plant/elsascript.json) names three managed packages. Review them and the lock before restoring. **Only use trusted local projects and feeds.** Restore and subsequent commands can execute .NET code with your account's permissions. A lock records identity and integrity. It cannot establish that the code is safe.

```sh
cd Plant
elsascript restore --source "$ELSA_FEED" --trust
elsascript catalog
elsascript run FulfilOrder.elsa --input '{"order":"po-1042","units":6}'
```

The workflow checks frames and motors in parallel and stops at **Approve production order**. The command exits. You can close the terminal now. Open another shell with the tool available in the same **Plant** directory. With the launcher, reopen it and type `cd Plant`. Use the first 12 characters shown by `list` in place of RUN.

```sh
elsascript list
elsascript status RUN
elsascript approve RUN --detach
elsascript wait RUN
elsascript logs RUN
elsascript inspect RUN --json
```

Expect **PO-1042 confirmed by Foundry West**. The script calls the published C# sourcing policy, receives a busy response, waits three seconds and tries again. The local supplier records two receipts. No real purchase is made. Try 24 units for **Backordered**, `reject RUN` for **Rejected**, or order ID `outage` and approval for **Purchasing review**. Use a new run for each case.

Alternatively start **elsascript studio --open** while the approval is open. Choose **Runs**, verify the order, select **Approve**, then **Open child** to inspect the sourcing decision. Press Ctrl+C in the terminal before using the CLI again. Studio mounts the same files and history, including the read-only Dispatch JSON diagram. File editing needs `--write`. Read-only source still allows live actions. Drafts have their own store. External calls made by an extension can still have real effects.

## Operational boundaries

- One local operator and one foreground command or Studio per workspace. The current directory is the project by default. Use `--project DIR` to select another one. A bare source name first checks its configured workflow folder. Studio displays files in that flat mount.
- Foreground execution waits for completion or a local approval. An interactive run prompts for approve, reject or later. A decision needs `--task ID` if several tasks are open. Use the run that owns the task. IDs accept unique hexadecimal prefixes of at least eight characters.
- **--detach** hands work to a local child process. It yields to foreground commands and exits when idle or only human decisions remain. After a reboot or lost worker, run `elsascript worker` or `elsascript wait RUN`. Opening the runtime, even to inspect a run, can advance due work. Ctrl+C interrupts the client. Use `elsascript cancel RUN` to cancel the run. Check `.elsa/worker.log` if background progress stops.
- **--json** returns a machine-readable result on standard output. Check `status`, `tasks` and `waiting`. A successful command can report work still pending. Exit codes are 0 for a successful command, 1 for a reported workflow fault, 2 for command or host errors and 130 for interruption. **inspect** includes the pinned source, artifact, dependencies, parent and execution history. **logs** shows workflow steps.
- Keep the entire private state directory together. It contains SQLite databases, inputs, source, cached assemblies and recovery material. Exclude it from source control. Use a fresh workspace for this prototype. Studio is an unauthenticated loopback tool for trusted local development. Use a [connected target](Remote.md) to operate published workflows on a separate server.

## Project dependencies

On the first explicit restore the CLI resolves exact versions from one directory into an isolated cache. It writes `elsascript.lock.json` with the NuGet graph and assembly digests. Share that lock with the manifest. See [single-file workflows](SingleFile.md) for automatic installation and optional portable locks. Each location requires its own consent under `~/.elsascript/trusted`. An existing lock requires a locked restore. A modified manifest or lock requires fresh consent. A missing or changed assembly blocks loading. For a dependency upgrade, review a fresh lock in a separate workspace and test it before adopting it. Keep the original packages available for existing runs.

A trusted assembly can export a public parameterless `IScriptModule` for services, registered activities and published workflow definitions, or `IScriptExtension` for language exports. The manifest activates native features. An explicit activity list can narrow automatic binding. Restore publishes the module's workflows locally. The CLI shares its own host package versions and supports portable managed extensions only. Keep the package graph stable while work is pending. Workflow pins do not freeze arbitrary external services or service implementations.

## Reproduce the proof

From the extracted kit root, use Python 3.9+ and the .NET 10 SDK. This executes the included packages with explicit trust in temporary directories. Choose a new output directory.

```sh
python3 -B CliSamples/verify.py --output verified
```

The proof installs the tool in an empty location, runs standalone files and tests refusal paths. It starts an order, exits, changes the source on disk and completes the original order in another process. It waits for the worker's own idle receipt before inspection and checks both supplier receipts, the child artifact and both inventory branches. The temporary workspaces are removed. Only the reports are kept.
