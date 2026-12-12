# Your first workflow

Start the [local Workbench and Studio demo](quickstart.md) and sign in to Studio. You'll create a Flowchart with one Write Line activity, publish it, and inspect the run.

![Create a definition, publish an artifact, run it, then inspect its execution](../assets/first-workflow.svg)

## Create and publish

1. Open **Workflows → Definitions** and select **New workflow**.
2. Enter a display name, select **Flowchart**, and select **Create**.
3. In the activity palette, search for **Write Line** and select it. In the activity properties, give **Text** a recognizable message, such as `Hello from my first Elsa workflow`.
4. When the draft is saved, select **Review & publish**. Review the publication details, then select **Publish** in the **Publish workflow** dialog. After publishing, expand **Technical details** and note the **Executable** value.

Use **Test Run** in the editor when you want to check a draft before publishing.

## Run the published workflow

Open **Workflows → Executables** and select **Run** on the row for your artifact. Open the run from **Runs** under **Operate**. Check that the run is **Completed** and that **Details → Executable** matches the value shown after publishing. In **Activities**, select **Write Line** to inspect its result.

In your demo terminal, look for your message in the Workbench logs.

```bash
docker compose -p elsa-first-workflow -f docker-compose.images.yml logs --no-color elsa-workbench
```

Use the same Compose project name you chose in the quickstart. The message appears once per run.

The [workflow execution guide](workflow-execution.md) explains the path from an authored definition to a published artifact and a recorded run. Use the [local demo cleanup steps](quickstart.md#stop-the-demo) when you finish.

> If a publish is interrupted, retry it. An installation that runs artifact garbage collection can remove compiled material left by an incomplete publish after its creation grace period, five minutes by default. The demo Workbench leaves the garbage-collection pump disabled.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/first-workflow.md).
