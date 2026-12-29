# ElsaScript 0.9 · Upgrade two callers and keep a third on its original checks

## Try a ready-made deployment

In the runnable kit open **Try Deployment.command** on macOS with the ASP.NET Core 10 runtime or SDK installed. The first launch installs a bundle into a fresh local store with no authoring files. Reopening it retains your runs.

1. Choose **Publications** and select **elsa.release-framework**. The checks are pinned to 1.2.0. “Retained only” means this executable is present for its caller. It has no separate live publication here.
2. Choose **Run published**, then approve. The simulated checks take about 15 seconds once started. Expect Linux and Windows.
3. Return to the workspace. Repeat for **elsa.release-server** or **elsa.release-studio**. Both use 1.3.0 and return Linux and macOS.
4. Open the linked child, then its child. The latter is a C#-authored policy executable returning the preview channel and minimum number of checks.

To try the same bundle from a terminal, run in the extracted kit root.

```sh
work=$(mktemp -d)
proof=evidence/deployment
dotnet ElsaScript.InvoiceHost.dll deploy "$work/.elsa-runtime" "$proof/release.elsabundle" "$(cat "$proof/sha256.txt")"
dotnet ElsaScript.Studio.dll --host "$work" --open
```

## Make the upgrade yourself

Open **Try Connected.command** or follow [the disposable workspace instructions](Connected.md). Use a fresh 0.9 workspace. The interactive authoring sample needs no external policy. The automated deployment test adds it to exercise a second dependency level.

1. Open **CheckPlatforms.elsa** and choose **Publish**. Publish **ReleaseServer.elsa**, **ReleaseStudio.elsa** and **ReleaseFramework.elsa** in turn. Each imports the same workflow with a compatible 1.2.0 floor.
2. In **CheckPlatforms.elsa**, change Windows to macOS and 1.2.0 to 1.3.0. Choose **Compare** to inspect source differences and all three direct callers. Save and publish the child. Existing callers still use 1.2.0.
3. Open **ReleaseServer.elsa**. The draft resolves 1.3.0. Choose **Compare** to review both pins, the contract and the proposed parent version. Choose **Publish update**. Repeat for Studio and leave Framework unchanged. Closing the comparison preserves the existing publication.
4. Reopen **CheckPlatforms.elsa** and choose **Compare**. “Used by” shows two pins at 1.3.0 and one at 1.2.0. Select a caller to inspect the publication. To edit or republish it, open its file.
5. In **ReleaseFramework.elsa**, change the approval title without saving. **Run draft** executes the current text with 1.3.0. Approve. Go back and choose **Run published** to execute the original title and 1.2.0. Check the different results. A draft can execute real activities. Use safe test services and fictitious data.
6. Optionally publish a 2.0.0 child with a different signature. The old imports no longer compile. The published callers still run. Inspect the new contract, edit the import and calling code deliberately, and preview again.

**Publish** and **Publish and run** require saved, valid source. Changing a published dependency opens a review before either action. Publishing updates all resolved pins in the selected caller. If another author replaces a child while your editor is open, **Refresh preview** rechecks the contract and keeps your unsaved text. A changed explicit version must increase. With automatic local numbering, changing just the pin advances the parent to 2.0.0. See [version selection](PublishedWorkflows.md). In a shared Git workflow, use [the release ledger](Release.md).

**Draft runs** use a separate local Elsa host and the persistent `.elsa-drafts` store. It activates a private copy of the proposed executable and its pinned dependencies solely for testing. The connected publication catalog, saved file and `.elsa-runtime` histories stay separate. This separates storage, without sandboxing external side effects. Keep one process per workspace. Run history is local and can contain source, inputs and outputs.

## Export and install

Stop the authoring host. Set `workspace` to the edited Workflows directory. The following commands export three published entry points. They do not read editor drafts.

```sh
host=ElsaScript.InvoiceHost.dll
dotnet "$host" bundle "$workspace/.elsa-runtime" release.elsabundle \
  elsa.release-server elsa.release-studio elsa.release-framework
```

Record the returned `sha256` through a trusted channel. Transfer the bundle to a compatible host. Use a new destination path. The destination itself must be absent.

```sh
dotnet "$host" deploy "$destination" release.elsabundle "$sha256"
dotnet "$host" launch "$destination" elsa.release-framework
```

The bundle carries the selected roots and every reachable workflow executable, including replaced versions. Identity is by artifact, so two versions of one definition can coexist and a shared dependency is carried once. Only explicit roots are activated for discovery and direct launch. Add a child to the export list if it should also be a live entry point.

The installer verifies the expected digest, format, graph, executable content, child pins and local activity/function contracts before saving. It stages the store in a sibling directory and exposes it after activation and shutdown. Invalid input leaves the target absent. Existing destinations are refused. No execution database, recovery key, run, task or activity assembly travels in the bundle. This is a trusted local format. It includes embedded source and literals. A digest protects integrity when obtained independently and does not authenticate a publisher.

The bundle freezes an existing publication graph. Re-exporting the same graph in a different root order yields identical bytes. Independent recompilations can have different publication provenance. The proof makes no claim that rebuilding from source produces the same digest or that external services behave identically. Use the same compatible ElsaScript host, installed activities and configuration. This prototype does not upgrade stores in place.

## Reproduce the proof

From the kit root run `python3 -B deployment.py --proof /path/to/new-results`. In the innovation checkout, first build InvoiceHost in Release. The harness uses fresh temporary directories. It takes the builder offline, refuses a bad digest, a missing transitive child, changed content and an occupied target, and compares a fresh export byte for byte. It restarts between launch and approval, counts the attached children, and checks their exact parent relationships, artifact identities and outputs. The test emits the bundle, its digest, manifest and snapshots.

Selection remains a publication decision. The runtime receives concrete workflow edges. A future explicit parent-start or invocation policy would need its own persisted selection at that boundary, including reuse on retry. No such mode is enabled here.
