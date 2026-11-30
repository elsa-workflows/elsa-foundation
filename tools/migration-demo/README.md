# Migration demo helper

Windows PowerShell helper for presenting the Elsa 3 migration CLI with an already composed custom feature. It runs the real CLI, opens each report and imports the latest assessment into the temporary Elsa 4 migration host. Workflow JSON edits are made by the presenter.

## Local setup on another computer

Check out the PR branch and build the CLI and Studio from that checkout. The helper resolves the repository from its own location; there are no developer-specific source paths in the shared script.

Keep the workflow exports, custom activity projects, private NuGet packages, local feed configuration and editing notes outside tracked files. The default data directory is the ignored `.agent-prefs/migration-demo` folder in this checkout. An absolute `DataRoot` in local settings can select another directory.

1. Copy `demo-settings.example.json` to `demo-settings.Local.json` beside the script. Set `DataRoot` to the local demo directory, `WorkflowFiles` to the two JSON filenames you plan to edit and `EditNotesPath` to your local editing checklist. Use absolute paths for directories. `RepoRoot` is an optional override for another worktree; normally omit it. Confirm `SourceTimeZone` matches the Elsa 3 server; the example uses `Europe/Amsterdam`.
2. Preserve a pristine copy of the exports under `<DataRoot>/original/export` and copy them into `<DataRoot>/working/export` for the presentation. Prepare the editing checklist locally. The helper opens the configured files in VS Code when `code` is available and never rewrites the JSON.
3. Reference the external custom feature project locally from `apps/Elsa.Migration.Host/Elsa.Migration.Host.csproj`, then enable its feature in the ignored `apps/Elsa.Migration.Host/shells.Local.json`. Follow [the host's configuration guidance](../../apps/Elsa.Migration.Host/README.md). Keep private project references local.
4. Copy the repository's NuGet configuration to `<DataRoot>/NuGet.local.config` and add the local package directory as a source there. If package source mapping is enabled, map the private package IDs to that source and ensure their public dependencies have source mappings too. Keep this configuration local.
5. Restore and build `extensions/Elsa3/src/Migration/Cli` with that NuGet configuration, then build `Studio/src/apps/Elsa.Studio.Essentials.Host` and its frontend bundles following [Studio's build guidance](../../Studio/README.md). Use any global MSBuild properties required by the external port consistently for restore and build. In particular, if it uses `ElsaFoundationRoot`, supply the actual checkout path with a trailing slash globally; `ProjectReference` metadata alone does not apply that property during restore. Stop the demo services before rebuilding on Windows.

The helper expects Debug/net10.0 build outputs. It starts the engine on `http://localhost:5096` and Studio on `http://localhost:5087` with the Development environment and the repository's development identity seed. It restarts only executables whose full paths match this checkout.

## Present the demo

From this directory:

```powershell
.\rehearse.ps1 before
```

Show the first report. Make the JSON changes yourself in the opened files, then save them.

```powershell
.\rehearse.ps1 after
```

Show the second report and the additional published definitions.

```powershell
.\rehearse.ps1 show
```

The helper creates a fresh database, imports the latest converted workflow and reusable activity catalogs, waits for readiness and opens Studio. Sign in with the local development account `admin` / `Password123!`. A source can publish as a reusable activity without a workflow wrapper, so compare the report with both Workflows and Library → Activity definitions → All.

Every assessment gets a fresh output folder. CLI exit 1 is accepted because it means the collection still has findings; other exit codes stop the helper. Starting another assessment invalidates the previous import target, including when the new assessment fails. Reports, logs, state and databases remain under the local data directory, and existing databases are preserved.

## Optional commands

```powershell
.\rehearse.ps1 edit   # Reopen your configured editing files.
.\rehearse.ps1 stop   # Stop this checkout's engine and Studio.
```

For verification on a separate copy, `-InputFolder <absolute-folder>` overrides only the assessment input; `-NoOpen` suppresses browser/editor opening. `-SettingsPath <file>` selects a separate local configuration and data directory for isolated verification. After testing, run `stop` and keep the presentation's working exports at their original baseline.
