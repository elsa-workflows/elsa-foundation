# Import an Elsa 3 workflow

Use an Elsa 3 JSON export to create editable Elsa 4 workflow definitions. The supported subset covers Sequence, Flowchart, and other mapped containers whose activities and expressions resolve in the target installation. Include the exact Elsa 3 versions of the reusable workflow definitions your workflows depend on. Review diagnostics for unsupported activities, input bindings, and missing versions before publishing. [Elsa 3 activity and expression mapping](https://github.com/elsa-workflows/elsa-foundation/blob/0c894b03895f4c54ee3c4f507dc8fd3d21165a31/extensions/Elsa3/src/Mapping/README.md)

## Enable the importer

Prepare the pinned Workbench and Studio files in [Try Elsa locally](quickstart.md). Download the import override into the same directory.

```bash
curl -fLO https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/0c894b03895f4c54ee3c4f507dc8fd3d21165a31/docker/compose/docker-compose.elsa3-import.yml
```

In `docker-compose.elsa3-import.yml`, replace the Studio image with the Studio Workbench digest in the quickstart. Start both files with the same Compose project name you use for the target installation.

```bash
docker compose -p elsa-first-workflow -f docker-compose.images.yml -f docker-compose.elsa3-import.yml config --quiet
docker compose -p elsa-first-workflow -f docker-compose.images.yml -f docker-compose.elsa3-import.yml up --detach --wait
```

Sign in and open **Library → Import from Elsa 3**. Studio shows the entry when the backend supports the import and saving drafts.

## Review and save the import

1. Choose the export files and select **Upload once**, then **Analyze collection**.
2. Check the diagnostics and select the workflow versions to import. For a missing reusable definition, select **Back**. Choose the original exports together with an export containing the reported version, then select **Upload once** and **Analyze collection** again.
3. Choose **Review exact import** and inspect the selected workflows and their dependencies.
4. Choose **Apply reviewed import**, then **Open workflow draft**.
5. Review the converted inputs, expressions, and trigger bindings. Validate and test the draft before publishing. Prove the expected business outcome using the target deployment's persistence and integrations.

The candidate test imported a Flowchart with a durable Event wait, replaced the Workbench container with its volume intact, then completed the same execution by publishing the event from another imported workflow. [Qualification record](https://github.com/elsa-workflows/elsa-foundation/issues/5633#issuecomment-7241954474)

## Cut over new executions

Test the import in an isolated Elsa 4 environment before changing any production entry points. Select which workflow publications and integrations will receive new work on Elsa 4. Switch those entry points after the new workflows pass their business checks. Let existing Elsa 3 instances finish on Elsa 3, with their original data and integrations available until they drain.

When removing the local containers, pass both Compose files to `down` and retain the data volume if you want to keep the imported workflows.

---

[Edit this page on GitHub](https://github.com/elsa-workflows/elsa-foundation/edit/main/website/docs/essentials/import-elsa-3.md).
