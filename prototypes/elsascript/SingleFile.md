# One file, from a terminal to Studio

The [manufacturer's workflow](Standalone/FulfilOrder.elsa) carries its own host requirements. The script is the only file you need to copy into an empty working directory. The .NET 10 SDK, installed CLI and a trusted package source are still required. The file contains neither binaries nor credentials.

## Try it

On macOS open **Try CLI.command** in the extracted kit. It installs the tool privately, copies the examples once and sets `ELSASCRIPT_SOURCE` to the kit's offline feed in that terminal. It starts in **Samples/Standalone**. For a manual installation, run the following from the extracted kit root.

```sh
export ELSASCRIPT_SOURCE="$PWD/packages"
dotnet tool install ElsaScript.Cli --version 0.13.0-innovation \
  --tool-path "$PWD/bin" --configfile "$PWD/offline.config" --add-source "$ELSASCRIPT_SOURCE"
export PATH="$PWD/bin:$PATH"
cd Standalone
```

Read the source and inspect its requirements before running anything.

```sh
elsascript requirements FulfilOrder.elsa
elsascript FulfilOrder.elsa --input '{"order":"po-1201","units":6}'
```

The first command reads declarations without loading packages or creating a workspace. The second asks for permission on first use in an interactive terminal. Answer **y** only if you trust the source and packages. Answer **n** or press Enter to decline. Packages run with your permissions, including during restore and host configuration.

After checking the inventory the workflow stops for approval. Close the terminal if you like. Reopen the launcher or return to the same directory with the tool on PATH.

```sh
elsascript studio FulfilOrder.elsa --open --write
```

Select **Runs**, verify the order number and choose **Approve**. The C# policy selects Foundry West. The simulated supplier is busy once. After a three-second delay the second request succeeds. Inspect **Open child**. Stop Studio with Ctrl+C before issuing more CLI commands.

```sh
elsascript list --file FulfilOrder.elsa
elsascript inspect RUN --file FulfilOrder.elsa --json
```

Replace RUN with the ID or a unique prefix of at least eight characters. For a visible configuration check try nine units. With the script's eight motors that order returns **Backordered**. For an independent test, run `elsascript Shipping.elsa` and review its separate trust prompt. The expected quote is 100 EUR with the Oversize outcome.

## Automatic installation is optional

A normal confirmation approves one workspace. For repeat use, you can explicitly authorize automatic installation of the same host configuration and locked packages in fresh directories under your account.

```sh
elsascript restore FulfilOrder.elsa --source "$ELSASCRIPT_SOURCE" --trust --remember --lock
elsascript requirements FulfilOrder.elsa --json
```

- **--trust** permits this restore, including executing trusted .NET code. Omit **--remember** to keep approval local to this workspace.
- **--remember** saves your chosen source and the resolved lock under `~/.elsascript/automatic`. It covers other files with the same requirements, even when their workflow bodies differ. Review those bodies before running them. The remembered permission covers package installation. It does not evaluate whether a workflow is safe.
- **--lock** additionally exports `FulfilOrder.elsa.lock.json` for sharing. An ordinary single-file restore keeps the lock in private state. A portable lock never conveys your trust. Project restores write `elsascript.lock.json` by default.
- In an empty directory, the same declarations can now restore and run without a prompt, even in JSON mode. Changed versions, features or settings require separate approval. A supplied conflicting source or lock is refused. Reuse verifies the workspace stamp and assembly bytes. Cached execution can operate offline.
- **elsascript forget FulfilOrder.elsa** removes the automatic permission for those requirements. Previously installed workspaces retain their local trust. For a changed configuration use the original file to revoke the previous entry.

Unattended execution without prior permission fails closed. For a one-time unattended restore, review the script and run `elsascript restore FulfilOrder.elsa --source "$ELSASCRIPT_SOURCE" --trust`. The user chooses one local directory or HTTPS NuGet service index. Supply it with **--source** or **ELSASCRIPT_SOURCE**. The script cannot choose a feed, approve itself or change the host while running. The supplied kit uses only the local feed.

## What the declarations mean

```js
@package("Manufacturer.Activities", "1.1.0-innovation")
@package("Manufacturer.Sourcing", "1.0.0-innovation")
@package("Example.Resilience", "1.0.1-innovation")

@feature("Plant.Inventory", { motors: 8 })
@feature("Plant.Purchasing")

import { stockOnHand, placeOrder } from "Plant"
```

1. **@package** selects exact NuGet versions. The CLI resolves transitives and verifies the lock. Only portable managed extensions with compatible shared host versions are supported.
2. **@feature** selects a named public CShells feature from the packages. CShells activates it when building the local host. The feature registers ordinary services and activities. Existing public ElsaScript extensions and modules still supply language exports and published definitions.
3. **import** selects operations in the resulting catalog. Eligible registered activity types declared in the packages are bound automatically. A nonempty project activity list can restrict exposure. Some activities require services, callbacks or types the local host cannot support. Check `elsascript catalog --file FulfilOrder.elsa --json` for the available exports.

The manufacturer activities and the [Shipping example](Standalone/Shipping.elsa) use ordinary Elsa registrations. Shipping's package originally provided an AddShipping service method. A separate native CShells feature calls it. There is no custom per-activity binding.

### Settings

Settings are a flat object of public writable string, boolean, Int32 or Int64 properties. Use literals or symbolic references, for example `@feature("Plant.Inventory", { motors: env("MOTOR_COUNT") })`. The equivalent JSON value is `{"$env":"MOTOR_COUNT"}`. For `secret("WAREHOUSE_KEY")` the local CLI looks up `ELSASCRIPT_SECRET_WAREHOUSE_KEY`. The JSON spelling is `{"$secret":"WAREHOUSE_KEY"}`. Keep referenced values available for every process, including the worker. Values are resolved when the host opens and can change between processes. Application code receives them and must handle them safely. Never put raw secrets in the source or manifest.

### Editing and promotion to a project

Requirements precede imports and apply to the entire file. A single-file Studio session mounts only that source. Studio retains the last valid diagram and disables draft execution and publication when the requirements differ from the approved environment. You can reopen a saved edit against the original host and correct it. To change the host, copy the new source to a fresh filename or directory and review the new requirements. This preserves existing runs and their original environment.

```sh
elsascript init FulfilOrder.elsa --output ../Production
cd ../Production
elsascript restore --source "$ELSASCRIPT_SOURCE" --trust
elsascript check FulfilOrder.elsa
```

**init** creates a new directory with a manifest, the workflow without its inline declarations and the existing lock if available. It leaves the original source and runs alone. Choose one declaration style per workspace. See [the CLI guide](Cli.md) for projects, approvals, cancellation and detached work.

Standalone state lives under `.elsa/files/FILE.elsa` next to the file. Use **--file** when managing multiple standalone environments. The saved requirements let a worker finish admitted runs even when the source has since been edited. Keep this directory private. A dependency lock pins package bytes. Use an existing workflow bundle for deployments that need identical publication artifacts across stores.

## Repeat the installed-tool proof

From the extracted kit root run `python3 -B Standalone/verify.py --output verified` with Python 3.9+ and the .NET 10 SDK. This deliberately trusts the local example packages in a disposable home. The test begins with one file in a new directory and checks permissions, changed dependencies, feature configuration, native registration, a restart after a source edit, child identity and supplier receipts. It also checks project extraction and revocation. No actual order is placed.
