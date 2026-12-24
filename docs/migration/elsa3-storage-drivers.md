# Elsa 3 storage drivers: what to do after conversion

In Elsa 3, each workflow variable, input and output named a storage driver: where its value lived while the workflow
ran. Elsa 4 has the same choice, by the driver's key:

- **`elsa.json`**, the default, stores the value with the workflow instance.
- **`elsa.memory`** never stores it. The value lasts until the workflow waits; see
  [Memory only](#elsa-4s-memory-only-storage).
- **A driver that your host registers** keeps the value where the driver puts it, for example in a blob container; see
  [Port a custom driver](#port-a-custom-driver).

The converter does not make that choice yet: it refuses a workflow that used Memory or a custom driver. This guide helps
the workflow's owner decide what each driver was for, and what to use in Elsa 4.

## What the converter does

| Elsa 3 driver | Elsa 4 result | Diagnostic |
|---|---|---|
| None, `WorkflowInstanceStorageDriver` (the default) or the obsolete `WorkflowStorageDriver` | default storage (`elsa.json`) | none |
| `MemoryStorageDriver` | refused | `ELS3-MEMORY-STORAGE-UNSUPPORTED` (error) |
| any other driver | refused | `ELS3-CUSTOM-STORAGE-DRIVER-UNSUPPORTED` (error) |

The same rule applies to workflow variables, container variables, inputs and outputs, in reusable workflows (usable as
activity) and in other workflows alike. A reusable workflow's contract publishes the member as `elsa.json`.

Each finding carries structured metadata, so tools never parse the message:

- `VariableName`, `InputName` or `OutputName`: the member;
- `StorageDriverType`: the Elsa 3 driver type as exported, trimmed (for example `Acme.BlobStorageDriver, Acme`);
- `ComponentKind`: `storage-driver`, and `ComponentName`: the same driver type, so a tool can list storage drivers,
  Memory and custom alike, as components.

Such a workflow converts after a change in Elsa 3: select the Workflow Instance driver for the member when its value may
be stored with the instance, or change the workflow so that no variable, input or output holds the value.

## When to start the conversation

Start once per driver, not once per member: list every member that the report flags for the same `StorageDriverType`
and go through them together. Members on one driver usually share a reason.

## The conversation

### 1. What did the driver do for you?

Ask the owner why they chose this driver, in their own words, then match the answer to one of these goals. More than
one can apply.

- **A. Never persist a secret.** Example: an API token or password held in a variable for a few steps.
- **B. Never persist bulky or short-lived data.** Example: a downloaded document, a large API response, an
  intermediate result that only one step needs.
- **C. Keep the value in another store.** Example: a blob container, for size, retention, compliance or because other
  systems read it.
- **D. No particular reason.** Example: copied from another workflow, or the driver was a team default.

For goal D, the default storage is fine: select the Workflow Instance driver in Elsa 3, and stop.

### 2. Goal A: a secret

A memory-only variable keeps the secret out of the instance, but the workflow has to fetch it again after each wait, and
an activity that receives it as an input may store that input. A secret reference has neither problem, so prefer it:

- Store the secret with the Secrets module and bind the activity input that needs it to a `Secret` reference. The
  `SecretsWorkflows` feature resolves the reference each time the activity is activated. The instance keeps only a
  withheld marker, never the value. See [Elsa.Secrets.Workflows](../../extensions/Secrets/src/Workflows/README.md) and
  [spec 188](../../specs/188-workflow-secret-safety/).
- Only an input that accepts a secret reference can take one. Publication refuses a secret on an input that could
  echo, copy or compute with it (VF-ACT-012), such as a script, a log line or Set Variable, and a credential input
  cannot be bound to an expression. A script therefore cannot read the secret or combine it, as in `"Bearer " + token`.
- A secret cannot be a variable's starting value. If several activities need it, bind each of them to the same
  reference.
- If the workflow combined the secret with other values, move that into a custom activity whose credential input takes
  the secret reference and which builds the combined value itself.

Marking an input `IsSensitive` hides the value in views and logs, but it is still persisted. On its own it does not
meet goal A.

### 3. Goal B: bulky or short-lived data

- If only the steps before the next wait need the data, use `elsa.memory`.
- If one step needs it, a custom activity that fetches and uses the data is simpler still: what stays inside an activity
  is never stored.
- If steps after a wait need it, port a driver (goal C), or keep a reference to the data in the variable, such as a URL.

Ask how large the value gets and how often the workflow waits. A small value may be fine in the default storage. Then
select the Workflow Instance driver in Elsa 3.

### 4. Goal C: another store

Port the driver. Before you do, agree on:

1. **Who else reads the store.** Elsa gives the driver every changed value and never asks it to delete one.
2. **Retention.** Deleting an instance does not delete what a driver stored, so the store needs its own expiry rule.
   It must be longer than the longest wait of a workflow.
3. **Security**: the store's credentials, encryption and access rights.
4. **Running Elsa 3 instances.** Elsa 4 does not read what an Elsa 3 driver wrote. Let those instances finish on Elsa 3.

### 5. Record the outcome

For each driver, record the goal, the decision and the follow-up (none, a change to the workflow, or a plan or spec to
write). Then convert the workflow again after any change to the Elsa 3 definition.

## Elsa 4's memory-only storage

A variable, input or output on `elsa.memory` keeps its value from the moment the workflow starts or resumes until it
waits or ends. A background activity is a wait too. After a wait, a variable or input starts again from its declared
default, also when the same process resumes the workflow. No checkpoint, history record or snapshot holds the value.

Three things to know:

- A value that you pass on follows the rules of what receives it. An activity's input, an event's payload or a job's
  arguments can be stored, even when the value came from a memory-only variable.
- An input's value travels to the engine in the start message, which is stored until the first step has run.
- A memory-only output reaches a parent workflow. The run's details name the output but cannot show it.

## Port a custom driver

Implement `IRuntimeDurableValueStorageDriver` (package `Elsa.Workflows.Runtime.Core`) and register it on **every** host
that publishes or runs the workflows:

```csharp
public sealed class BlobStorageDriver(BlobContainerClient container) : IRuntimeDurableValueStorageDriver
{
    // The Elsa 3 driver's type name, without its assembly.
    public string DriverKey => "Acme.BlobStorageDriver";

    public async ValueTask<JsonElement> EncodeAsync(JsonElement value, RuntimeStoredValueContext context, CancellationToken cancellationToken)
    {
        // A new blob for each value: work that could not be saved runs again, and the earlier blob may still be in use.
        var name = $"{context.WorkflowExecutionId}/{Guid.NewGuid():N}.json";
        await container.UploadBlobAsync(name, BinaryData.FromString(value.GetRawText()), cancellationToken);
        return JsonSerializer.SerializeToElement(name);
    }

    public async ValueTask<JsonElement> DecodeAsync(JsonElement encoding, RuntimeStoredValueContext context, CancellationToken cancellationToken)
    {
        var blob = await container.GetBlobClient(encoding.GetString()).DownloadContentAsync(cancellationToken);
        return blob.Value.Content.ToObjectFromJson<JsonElement>();
    }
}

services.AddSingleton<IRuntimeDurableValueStorageDriver, BlobStorageDriver>();
```

The workflow instance stores the driver's key and what `EncodeAsync` returned, here the blob's name. Override `Stores`
when the driver cannot keep every type. A variable that captures an activity's result keeps that result with its driver
too, so the driver must store the result's type, also when the capture converts it. A workflow that names a driver this
host does not have, or one that does not store the type, is refused when it is published, with the member and the driver
in the message.
