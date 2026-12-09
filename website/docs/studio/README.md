# Elsa Studio

Elsa Studio is the visual client you use with an Elsa server: you design workflows, publish them, run them and inspect what happened.

To try a published Workbench and Studio image pair, follow [Try Elsa locally](../essentials/quickstart.md). Those images are pinned by digest and are not built from current `main`. To run Studio from this repository, use the [Studio source quickstart](https://github.com/elsa-workflows/elsa-foundation/blob/main/studio/docs/contributing/studio-source-quickstart.md) with a source-built Workbench.

Studio's source lives in the [`studio/` folder](https://github.com/elsa-workflows/elsa-foundation/tree/main/studio) of the Foundation repository. See the [Studio overview](https://github.com/elsa-workflows/elsa-foundation/blob/main/studio/README.md) and [Studio contribution guide](https://github.com/elsa-workflows/elsa-foundation/blob/main/studio/CONTRIBUTING.md). Older issues remain in the former [Elsa Foundation Studio repository](https://github.com/elsa-workflows/elsa-foundation-studio).

Use [folders, tags and saved views](organizing-workflows.md) to organize a large workflow library.

## Run and inspect in the editor

Use **Test Run** in a workflow definition to execute the captured draft in the connected environment. The run appears on the editor's canvas, where you can select an activity and inspect its recorded inputs, outputs, outcomes and incidents. Test Runs are temporary executions; their activities can still produce real side effects. **Runs** does not list Test Runs: open one with **Open run** in the editor's **Runtime** panel, for 30 minutes after you start it. After that Studio no longer finds it.

If an activity ran more than once, choose the exact occurrence in its execution browser. Keep that occurrence selected while following later updates, or pause following to inspect the last confirmed evidence. **Pause following** pauses observation; the workflow keeps running.

The **Runtime** panel offers the supported waits and Stop control for the attached Test Run. Delivering an event targets the selected active wait. A Stop receipt remains pending until Runtime confirms the execution's terminal state. When the connection is unavailable, Studio labels retained evidence and disables commands that cannot be verified.

Choose **Return to editing** to resume the separate draft. Later edits do not change the executed snapshot. **Inspect captured snapshot** opens that snapshot read only and retains your draft for your return. After a page reload, **Restore Test Run** rechecks the saved design, access and run expiry. If the design no longer matches, open the existing run instead. If that Test Run has expired, Studio offers only **Dismiss**; start a new Test Run instead.

## Follow an existing run

Open a workflow instance from **Runs** to inspect its current status and follow subsequent execution on the same canvas, including when the instance was already running before you opened it. Activity selection, nested scope and viewport remain stable during updates and connection recovery.

Both views show brief visual cues for newly recorded activity changes. Sequence connectors and supported Flowchart connections animate only when the recorded evidence establishes that route. Updates can arrive together, and missing evidence does not imply that an activity or connection never executed. Other structures retain their supported activity-state cues. Reduced-motion preferences suppress the new motion; status text and inspection remain available.

BPMN connections and external execution boundaries do not gain inferred traversal animation. A dispatched child workflow is a separate execution; inspect its own run for the evidence it exposes. Custom activities and external providers retain their existing pinned structure and available evidence, without expanding their internal execution onto the parent canvas.

Captured values depend on the server's capture policy and your access. Missing, unavailable or redacted values stay explicitly identified. Following a run does not enable additional data capture or provide engine pause or rewind.

## Cancel a run

A run that is **Running** or **Suspended** can be cancelled. In **Runs**, open the run's actions (⋯) and choose **Cancel run**; on the run's own page, the same action is under **More run actions** (⋯) in the header. Studio asks you to confirm. The run then stops and shows **Cancelled**, and activities that had not finished do not run. Work an activity had already started, such as an HTTP request that was sent, may still complete on the other side. Cancelling cannot be undone. To list cancelled runs, filter **Runs** by **Status** › **Cancelled**.

**Cancel run** appears only when the server offers it. The server checks that you may manage the run; if you may not, or the run ended in the meantime, Studio shows why and refreshes the run's status. Runs that already completed, faulted or were cancelled do not offer it.

## Step through recorded activities

Open an existing run from **Runs**. When its server provides activity recording, **Activity playback** lets you inspect recorded activity occurrences while keeping your chosen **Timeline** or **Diagram** view. Selecting a timeline entry keeps Timeline open. Choose **Inspect owning execution →** when you want the selected occurrence's Activity details.

Use **Previous** and **Next** to move one occurrence at a time, or drag **Activity position** to seek. Focus the position control and use the arrow keys to step with the keyboard. Repeated activities and retries have separate execution identities; the selected occurrence determines the details you inspect.

Choose **Play** to advance automatically and **Pause** to stop. **Presentation pace** offers 0.5×, 1×, 2× and 4×; 1× shows one activity step per second. The original timestamps and recorded waits remain unchanged. Manual navigation, explicit Activity inspection and switching away from the run pause playback. At the end of an available segment, **Replay** starts again only when you choose it.

Playback keeps its recorded range while a live run continues. Pause and choose **Include new history** to include subsequent observations. **Refresh playback** checks the available range again. Playback does not execute activities or change the running workflow.

The controls describe missing, partial or unavailable recording and stop at known gaps. Direct scrubbing needs a known, supported position range. Missing diagram material does not remove readable timeline facts. Recorded order alone does not establish a causal route or reconstruct earlier workflow state; captured values still depend on recording policy and your current access.

## What Studio looks like

<img src="../assets/elsa4/elsa4-04-designer_studio-7cb2f2c2_act-4.0.5-preview.png" alt="Studio designer with activity palette, Flowchart canvas and inspector panel" width="800">

*The workflow designer.*

<img src="../assets/elsa4/elsa4-07-run-timeline_studio-7cb2f2c2_act-4.0.5-preview.png" alt="Studio run view with a completed Write Line activity and execution timeline" width="800">

*Inspecting a completed run.*

Screenshots taken with Studio rev `7cb2f2c2`, Write Line `4.0.5-preview` and Flowchart `4.0.3-preview` (run `14J7GJS3fOg`).

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/studio/README.md).
