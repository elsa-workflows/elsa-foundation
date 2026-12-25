# End-to-end scripts

PowerShell scripts that drive a running Workbench over HTTP: sign in, submit a workflow, publish it, run it and check
the result. They cover the path through HTTP, SQLite and the background workers that the in-process tests replace.

## Run them

Build the Workbench, then run everything. This needs PowerShell 7, Python 3 and no running server:

```powershell
dotnet build server/apps/Elsa.Workbench.Host/Elsa.Workbench.Host.csproj
pwsh ./e2e-tests/Invoke-All.ps1
pwsh ./e2e-tests/Invoke-All.ps1 -Filter 'variables/*'
```

`Invoke-All.ps1` starts the newest build on a free port with empty databases, runs every test script, reports each
result and stops its server. The nightly build runs it on Linux.

To run one script against your own server, start it and pass its address (default `http://localhost:5095`):

```powershell
dotnet run --project server/apps/Elsa.Workbench.Host/Elsa.Workbench.Host.csproj --launch-profile http
pwsh ./e2e-tests/Test-WorkflowFlow.ps1 -BaseUrl http://localhost:5095
```

On Windows without PowerShell 7, use `powershell -NoProfile -ExecutionPolicy Bypass -File <script>` for a single script.

A script exits with an error when a check fails. That means either the server has a regression or the script is out of
date, so find out which before you change one of them.

## What is where

| Folder | Covers |
|---|---|
| root | One workflow each for `WriteLine`, `Sequence`, `If`, `Switch` and an HTTP trigger, and the scripts' own server helper |
| `control-flow/` | Loops, `Parallel`, `Finish` and `Terminate`, faults, correlation |
| `variables/` | Setting variables and outputs, workflow inputs and outputs |
| `http/` | HTTP triggers, request data, responses, JavaScript in a response, `SendHttpRequest`, concurrent requests |
| `instances/` | Filtering and paging the list of runs |
| `design/` | Validation on submit, templates, choosing a version |
| `reusable-activities/` | Workflows used as activities, see its [README](reusable-activities/README.md) |
| `deployment/` | Workflows deployed from files, unknown features |
| `diagnostics/` | OpenTelemetry endpoints |
| `user-tasks/` | User tasks |
| `test-drive/` | The [test drive](test-drive/README.md) of the workflow designer |
| `activity-data-selection/` | Fixtures of the Studio acceptance tests in `tools/ux-acceptance` |

`Invoke-PlatformSourceJourney.ps1`, `Invoke-RunProfileSourceJourney.ps1` and `Invoke-SourceEditExercise.ps1` follow the
[backend source quickstart](../docs/contributing/backend-source-quickstart.md) on Windows and Linux in the nightly build.

## Rules for a script

- **Never stop a process the script did not start.** A script that restarts a server starts its own with
  `Start-OwnedElsaServer` from `_ServerLifecycle.ps1` and removes it with `Remove-OwnedElsaServer`. An occupied port is
  an error. `Test-ServerLifecycleGuard.ps1` checks this.
- **Every other script only sends requests** to `-BaseUrl`.
- **Fail when a check fails.** Use `Assert-That`, `Assert-RunCompleted` and the other helpers in `_ElsaCommon.ps1`.

## Good to know about the API

- Sign-in sets a cookie. Reuse it with `-WebSession`.
- The names of an activity's inputs differ per activity: `WriteLine` has `text`, `HttpEndpoint` has `Path`. Look them up
  at `GET /publishing/activities/{versionId}/construct`.
- Declare a variable on the workflow and refer to it without a `declaringScopeId`. A variable declared on a container
  needs that container's node id as `declaringScopeId` in every reference.
- Names of request headers arrive in lowercase.
- JavaScript runs in a closed sandbox without `Date`, `Math.random` or Elsa 3's helper functions.
- Publishing the same content twice gives the same executable. Pass the `sourceReferenceId` from the publish response to
  run the one you published.
