# One tag per application release

The sample uses a local bare Git repository. It creates application tag `v4.2.0`, packages the committed workflows, publishes one annotated `elsa/releases/000001` tag, and verifies the artifact against the recorded digest. It then removes the disposable repository. No GitHub access is needed.

## Try it locally

Run from the prototype after building Studio. In the packaged tryout, use `bin=.` in the first line below.

```sh
bin=Studio/bin/Release/net10.0
cli="$bin/elsascript-cli.dll"
demo=$(mktemp -d)
python3 demo_release.py "$demo/release.elsapack" Demo/Workflows "$cli"
dotnet "$cli" release inspect "$demo/release.elsapack"
dotnet "$cli" run "$demo/release.elsapack" --entry elsa.release --state "$demo/run.json"
dotnet "$bin/ElsaScript.Studio.dll" --package "$demo/release.elsapack" --open
```

Open an editable folder in Studio before packaging if you want to try your own changes. Pass that folder in place of `Demo/Workflows` above. Each demo invocation starts a new disposable history. `release_smoke.py` exercises multiple releases, retries and conflicts in one history.

## Files and numbering

A release reads the top level of one repository-relative directory from the exact checked-out commit. The directory can mix `.elsa` and `.json` files. Uncommitted edits are excluded. Each script needs at least one independently registered workflow. Helper declarations are local to the same file. Standalone runs without annotations remain supported.

```elsascript
@id("example.greeting")
@version("2.1.0")
workflow Greeting(): String {
    return "Hello, Elsa!"
}
```

- `@id` stays with a workflow across file moves. `@version` is optional. Reusing an explicit version with changed content blocks release. Publish a higher semantic version or omit the annotation.
- Automatic numbering begins at 1.0.0. Changed content increments the major number. Unchanged content reuses the allocated version. The planner considers the last allocation even if an entry temporarily disappears.
- The script fingerprint covers the checked structure, reachable helper bodies, activity signatures, resolved activity and extension identities, activity descriptor digests and a fixture catalog revision. The implicit 0.3 release parser retains its original identity and signature format. An unreferenced import has no effect. The [extension guide](Extensions.md) explains version resolution. Maintain that revision when changing fixture implementations. The comparison ignores comments, positions and formatting. The stored workflow package retains the original UTF-8 text and includes an independent digest in its release record.
- Supported JSON uses an object or array of version envelopes with `definitionId`, optional `version` and `state.rootActivity`. A single root document with `definitionId` and `rootActivity` also works. Use one entry per ID per release. This is a structural preview and packaging adapter. The fixture executes ElsaScript only. It does not publish JSON into a production Elsa runtime.
- The CLI uses Git. Hosts can implement `IReleaseHistory` for another history store. `ReleasePlanner.Plan` accepts an `IWorkflowVersionProvider` for automatic increments. Explicit versions and immutable reuse still pass the same checks. `ReleaseManifest` has no dependency on Git. A future integration can supply it to the code that creates application tags. This prototype never rewrites those tags.

## Use in a release job

The following shows commands for a trusted release job. No workflow is installed or enabled by the prototype. Work from the application repository root with a full Git checkout and the packaged CLI. Fetch the complete ancestry in GitHub Actions. Reserve the tag prefix `elsa/releases/` for this application, restrict creation to the release job, and prohibit tag replacement and deletion. Use one remote, normally `origin`, with the same fetch and push URL. Do not grant publication rights to pull-request jobs.

```sh
# CLI is an absolute path. APP_TAG is the application's existing tag at HEAD.
# Supply --initialize on the first release of a new history only.
dotnet "$CLI" release plan Workflows --app-tag "$APP_TAG"
dotnet "$CLI" release pack Workflows --app-tag "$APP_TAG" --package candidate.elsapack
# Retain this exact package in immutable artifact storage before publishing the record.
# This last command writes one tag on the configured remote.
dotnet "$CLI" release publish Workflows --app-tag "$APP_TAG" --package candidate.elsapack
```

The optional `--app-tag` verifies an existing remote tag at HEAD. If omitted, the commit is the release identity. The optional `--remote NAME` selects a configured remote. For existing releases, preserve and seed their history before enabling automatic numbering. Never initialize on a lookup error. The prototype has no migration command.

A tag points to the exact source commit. Its JSON annotation includes the previous tag object ID, sequence, package SHA-256, source commit, optional application tag and each workflow's ID, version, path, entry and fingerprint. The tag is a release record. Successful publication does not assert successful deployment. Keep the application, package and matching CLI together, then promote the same bytes across environments. Verify with `release inspect FILE.elsapack --sha256 DIGEST` using the digest from the trusted tag before running. In-package consistency alone cannot authenticate its origin.

A failed deployment can retry with the original package. A matching publish returns the original record. An old replay does not authorize rolling production back. Only deploy the intended release for that environment. If another job wins a sequence with different content, stop the losing job and plan again. A superseded or unrelated commit cannot claim the next number. Missing or malformed history fails closed. Protect the tag series against deletion because Git alone cannot detect removal of the latest suffix.

This local implementation reads the numbered history on demand. It targets a single linear release stream per repository. Large histories, multiple independent applications, signing, migration, production storage and live GitHub Actions execution are outside this experiment.

## Deploy the entire workflow graph

The [0.9 bundle](Upgrades.md) transports the exact executables of a selected set of published roots and all their workflow dependencies. A Git `.elsapack` still transports sources and a release manifest. Install the selected source release against its locked children on a trusted build host first. Then export those published roots to a `.elsabundle`, record its digest and promote those bytes to a compatible empty host.

## Lock a published workflow dependency

For a parent that [imports another workflow](PublishedWorkflows.md), commit a contract file beside the calling script. From the kit, with Studio stopped, export the active child from your trusted local state directory. Use a separate Git source folder for the parent.

```sh
dotnet ElsaScript.InvoiceHost.dll contract "$state" elsa.check-platforms > Workflows/checks.workflow.json
```

The planner reads committed `*.workflow.json` contracts offline. Each reachable child contributes its definition ID, version, artifact ID and hash to the parent's dependency list and fingerprint. A new lock can advance the parent even with identical script text. Review and commit an updated contract to adopt a replacement. A contract contains no executable child code.

Use `dotnet ElsaScript.Studio.dll --install "$state" "$package" "$parentId" "$sha256"` with the trusted digest from the release. The host checks the package, live contracts and compiled dependencies before publishing the entry with its Git-assigned version. Installation fails if a locked child has been replaced. An already installed parent keeps its pins. Launch it with the host's `launch` command.

Run `python3 -B dependency_smoke.py` for an isolated example. This uses a disposable local Git remote and an unchanged caller with two different child locks. The offline planner knows the fixture catalog plus exported workflow contracts. Host-specific adapters such as the connected approval task are outside that catalog. Use the connected host for the full interactive demonstration. The standalone fixture runner cannot execute a package that requires attached runs.
