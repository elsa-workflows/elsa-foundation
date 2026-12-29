# ElsaScript 0.9 · Publish a child workflow

Publish the child on its own. A parent can import the child's typed contract and call it like a function. Elsa starts an attached run when execution reaches the call. The caller waits for its result. Each run has an ID, a history and its own pinned executable. A helper declared in the same file still runs inside the caller.

## Try it in Studio

1. Open **Try Connected.command** in the kit. Use a fresh 0.9 workspace. On other platforms use [the isolated folder commands](Connected.md).
2. Open **CheckPlatforms.elsa** and choose **Publish**. This publishes version 1.2.0 without starting it. Before publication the import in **VersionedRelease.elsa** is unresolved.
3. Choose **VersionedRelease.elsa**. The preview shows the resolved dependency. To try automatic imports, remove the workflow import, type `CheckP` in place of the call name and press Control+Space. Choose the workflow suggestion and save.
4. Choose **Publish and run**. Leave the approval unanswered. The parent has pinned the child before a child run exists.
5. Return to the editor. In **CheckPlatforms.elsa**, replace `Windows` with `macOS` and `1.2.0` with `1.3.0`. Save and **Publish**. Stop the host with Control+C. Reopen it with the same workspace.
6. In **Runs**, approve the original parent. Open the linked child and inspect its version and source. Return to the parent. The result is Linux and Windows.
7. Reopen the unchanged parent file. The preview now shows 1.3.0. Choose **Publish and run**, review both pins, choose **Publish update and run** and approve. This parent returns Linux and macOS.

The platform checks and manager are local simulations. No release leaves your machine. Run one host per store and use fictitious data.

## Selection and identity

```elsascript
import { CheckPlatforms as check } from "workflow:elsa.check-platforms@1.2.0"

@id("example.release")
workflow Release(version: String): String[] {
    return check(version)
}
```

| Import suffix | Eligible at publication |
| --- | --- |
| `@1.2.0` | At least 1.2.0 within major 1. Automatic imports use this form. |
| `@=1.2.0` | Exactly 1.2.0 |
| Omitted | The unambiguous exposed publication. A later publication of the parent could adopt a new major. |

The connected host offers one live artifact per exposed definition. Replaced versions remain usable by pinned callers. They disappear from new selections. If only 1.3.0 is live, an exact request for 1.2.0 fails. Ambiguous or unavailable targets, direct self-calls and incompatible types fail before publication. A compatible version number expresses the publisher's intent. The caller is type-checked again. Behavioral compatibility is up to the publisher.

A preview is provisional. Studio checks the saved revision and compiled artifact at publication. Refresh a stale preview before proceeding. The compiled parent records the resolved child identity, hash and source reference. **Starting another instance of this published parent also uses its original child.** Republish the parent to adopt an upgrade. No selector runs at invocation. Any future late binding would require an explicit choice and a persisted resolution for that call.

On this local host, an omitted `@version` starts at 1.0.0. An identical artifact reuses its version. A different compiled artifact takes the next major, including a changed pin or a change to retained source. Explicit versions must increase on change. This local convention uses the visible publication in the single-user workspace. For shared releases, [Git history](Release.md) assigns the version using a semantic fingerprint.

## Run the proofs

From the kit root with .NET 10, Python 3 and Git available, run the following in a terminal. In the checkout build Studio and InvoiceHost in Release first.

```sh
out=$(mktemp -d)
python3 -B versioned.py --proof "$out/runs"
python3 -B dependency_smoke.py "$out/git"
```

Each operation uses a new process. Pass `--case pin`, `--case cancel`, `--case failure` or `--case interop` to isolate a scenario. The pin test counts actual children, checks both directions of the relationship, and checks platform receipts. It resumes the held parent, starts a fresh instance of the same publication, then republishes unchanged source. Other cases cancel a parent while its child waits, propagate an unhandled child fault, reject bad arguments and versions, and call a [C#-authored Elsa executable](InvoiceHost/ReleasePolicy.cs) that returns a typed record.

To launch a published entry without recompiling source, stop Studio first, then use the same state directory with the kit CLI.

```sh
dotnet ElsaScript.InvoiceHost.dll launch "$state" elsa.versioned-release '{"version":"4.0"}'
```

## Embedding boundaries

- Register `WorkflowExposure` to opt in and restrict definition IDs. Load the scoped catalog once per authoring request with `ScriptDirectory.LoadWorkflowsAsync`. Only live, allowed publications with the expected input contract version and explicit `WorkflowApi` metadata participate. The demo trusts its local publishers. Production hosts need their own tenant and access controls.
- A compatible external executable accepts the `arguments` object and supplies the declared `result`. The C# example uses Elsa's output intrinsic. It has no ElsaScript source. Arbitrary C# or JSON definitions still need a compatible contract.
- The [call activity](Hosting/WorkflowCalls.cs) delegates durable attachment and waiting to Elsa. A failed or cancelled child produces a script fault for the caller. Parent cancellation reaches the attached child. Preserve referenced artifacts and matching activity implementations. The proof covers process boundaries and normal restart. It makes no distributed exactly-once or storage reclamation guarantee.
- This experiment excludes historical browsing, detached dispatch, invocation-time selection and migration of earlier prototype stores. Use a clean workspace per prototype version.
