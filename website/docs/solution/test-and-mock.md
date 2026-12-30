# Test a workflow and stand in for its surroundings

## Problem

A workflow engineer changes the renewal process. Before the engineer publishes the change, the engineer wants to know that the workflow still works. The workflow calls the policy administration and a calculation service. In the test environment, the calculation service is not available. Nobody wants a test to send a real letter.

The quick answers do damage. A person adds a "dry run" input to the production workflow, and each step checks it. A person builds a mock of the calculation service as a workflow and publishes it next to the real workflows. A person adds a test endpoint that runs half of the workflow. After a year, the production set contains test workflows, and production workflows contain test paths.

And a person does the test once, by hand, on the main path. After the next change, nobody tries the rejection, the deadline or the failed call again.

## What Elsa 4 does for you

- **Test Run** in the designer runs the draft as it is now. You do not publish it. The run is temporary, and the list of normal runs does not show it. For 30 minutes after it starts, you can open it from the designer.
- After a Test Run, the Timeline shows which steps ran, in which order, and the incident on a step that faulted.
- **Test Run** in the activity definition editor runs a reusable activity: its saved draft or a published version.
- **Send HTTP test request** calls a published endpoint from the designer. It shows the status, the content type and the body that a caller gets.
- A decision table keeps saved test cases. You run them from Decisions.
- A step calls another system through a [connection](../glossary.md#connection), by name. Each environment decides what is behind the name.

Elsa does not do this for you: a Test Run is a real run. Its activities call the systems that the connections of the connected environment point to. Nothing runs your scenarios again after a change. Nothing tells you which paths no test has reached.

## Practice

**Test the workflow as it is, with one repeatable scenario for each path. In a test, only the environment around the workflow is different: the connection points to a test system or a stand-in. Nothing in the diagram knows.**

For example, in an insurance company:

```mermaid
flowchart LR
    subgraph W[Workflow: the same in every environment]
        A[Get policy] --> B[Calculate premium] --> C[Record renewal]
    end
    B -.->|connection: calculation| P[Production: calculation service]
    B -.->|connection: calculation| T[Test: stand-in with fixed answers]
```

| What you test | Where | With |
|---|---|---|
| A draft, while you build it | **Test Run** in the designer | Studio connected to the test environment |
| A workflow behind an HTTP endpoint | **Send HTTP test request**, after you publish it in the test environment | The real endpoint |
| A workflow with a user task | Published in the test environment | The task completed from the inbox |
| A decision table | Its saved test cases | Decisions |
| A reusable activity | **Test Run** in the activity definition editor, on the saved draft or a published version | Fixed inputs |
| Each path, after each change | Scenarios in the pipeline | Stand-ins whose answer the test data chooses |

## Why

- **A test path is a production path.** A person can set an input that skips a check in production too, by mistake or on purpose.
- **A mock that ships is a system that nobody owns.** A workflow that acts as another system can get calls in production, often with weaker access rules.
- **The connection is the seam.** The workflow is the same in each environment. Only the system behind the connection name changes. So the workflow that you tested is the workflow that runs.
- **Test each part where its owner is.** If you test a rule through a full workflow, you need one run for each case of the rule. A decision table tests the rule directly.
- **Paths break where nobody looks.** A rejection path or a deadline path runs once a month. If no scenario tries it after each change, it fails without a warning.

## Rules

1. **A production workflow has no test inputs.** It has no "debug", "dry run" or "skip" input. It has no decision that asks if this is a test.
2. **Replace a system at the connection.** The connection has the same name in each environment. In test, it points to a test system or to a stand-in service.
3. **Test workflows and mock workflows do not ship.** A thing that exists only for tests stays in the test environment. It is not part of the set that goes to production.
4. **Test each part where its owner is.** Test a decision table with its own test cases. The platform team tests a connector activity. Test a workflow by running it. See [Keep decision rules out of the flow](../best-practices/keep-rules-out-of-the-flow.md).
5. **Each path has a scenario, and the scenarios run in the pipeline.** Write one scenario for the main path, and one for each rejection, each deadline and each failure. The measure is the share of paths that the scenarios cover, not the number of tests.
6. **The test prepares its state. The workflow does not skip.** If a test needs an entity in a specific state, it prepares that state in the test system. It does not ask the workflow to skip a check.

## In the workflow

**While you build:**

1. Connect Studio to the test environment.
2. Use **Test Run** in the designer. Give it the inputs of a real case. For a wait, send the event from the Runtime panel of the designer.
3. Select an activity on the canvas. See its recorded inputs, outputs, outcome and incidents.
4. For a workflow behind an HTTP endpoint, publish it in the test environment. Then use **Send HTTP test request**.
5. For a workflow that opens a user task, publish it in the test environment. Then complete the task from the inbox. Test Run is for workflows without user tasks. A Test Run also refuses a Dispatch Workflow that does not wait for completion or that starts a workflow version that is not pinned.
6. Before each change of a decision table, run its saved test cases. Do this for each decision table that the workflow uses.
7. To test a reusable activity, use **Test Run** in its editor with fixed inputs.
8. If a system is not available in test, ask for a stand-in behind the connection. Do not build a workflow that acts as the system.

**Scenarios, one for each path:**

1. List the paths from the diagram. Include the main path, and one path for each rejection, each deadline and each failure that a step can report. Each end and each connected outcome is on one path or more.
2. Write each scenario next to the workflow in the test set. Write the inputs and the answer of each stand-in. Write what the run receives while it waits: an event, a call-back or a completed task. Write the expected result.
3. Expect the end that the run reaches, and the result. Also expect the steps that must not run, such as "no payment request".
4. Let the test data choose the answer of a stand-in. For example, one policy number gets a rejection. For another policy number, the calculation service does not answer. The workflow stays the same.
5. Do not wait 30 days for a deadline scenario. Make the period a named setting. Give it a short value in the test environment. See [Use configuration, constants and feature flags](configuration.md).
6. Run the scenarios in the pipeline against the workflow as published in the test environment. Run them after each change. Run them before you publish to production.
7. After each run, read the coverage report: the ends, outcomes and steps that no scenario reached. Add a scenario for each. If no run can reach a path, remove it.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| The same connection names in each environment, each with its own address and credentials | Connection | A person changes a workflow when it moves between environments. Or a connector key in the configuration points to a mock |
| A stand-in service for each system that has no test system, behind the test connection | Connection | A person builds a mock of a system as a workflow with an endpoint |
| Stand-ins whose answer the test data chooses: a rejection, a slow answer and a failure | Connection | You can reach a rejection path or a failure path only if you change the workflow |
| A test environment that Studio connects to | Host setting | Workflow engineers publish to production and look at the result to test |
| Tests for each connector activity that run without a live system | Check in the pipeline | You see the mapping or the failures of a connector activity only in a run of a workflow |
| A release step that selects what goes to production | Check in the pipeline | A workflow with "Mock" or "Test" in its name is published in production |
| A scenario runner that starts each scenario, sends what the run waits for, and compares the run with the expected result | Check in the pipeline | One person tests a change and runs the main path once |
| A coverage report: the steps and outcomes of the published workflow that are in no run of a scenario | Report | A rejection path fails in production, and nobody knows when it last worked |
| Deadline periods as named settings, with short values in the test environment | Setting | A deadline scenario waits for the real period |

When you ask for a stand-in, give the system and the operations that the workflow calls. Also give the test data that must cause each answer: success, rejection, slow answer and failure. [Building capabilities](../solution/building-capabilities.md) shows how the platform team builds and tests connector activities. [Testing an Elsa 4 solution](../solution/testing.md) shows how to test the full solution against the composition in its repository.

## Elsa 4 capabilities used

- **Recorded step values and outcomes**: the outcome of each step in the inspection of a run. The inspection also shows its inputs and outputs if you turn on value recording in the **Properties** of the workflow. A Test Run records them without this setting. The host withholds secrets and sensitive values. An Ephemeral run never records inputs and outputs.
- **Test Run**: runs the draft from the designer without publication. The run is temporary and is not in the list of normal runs. You cannot schedule it or start it as a published workflow.
- **Send HTTP test request**: calls a published endpoint from the designer and shows the real response.
- **Runtime API**: starts a published workflow with inputs and an idempotency key (not for an Ephemeral workflow), and returns the id of the run. It reads the status of a run. It reads the history of the run per completed activity.
- **User task API**: completes a task of a waiting run with an action and data.
- **Decision test cases**: they are saved with the decision table. You run them from Decisions or through their API.
- **Connections**: steps refer to them by name. Each environment decides what is behind the name.
- **Delay with a computed duration**: a deadline period comes from a named setting, so the test environment can give it a short value.
- **Run history**: shows what a run did, step by step. You compare it with the expected result.

## Checks

- [ ] No workflow in the production set has a name that marks it as a test or a mock.
- [ ] No workflow in the production set has a route that marks it as a test or a mock.
- [ ] No production workflow has an input that exists for tests.
- [ ] No production workflow has a path that turns off a check, a reservation or a write for tests.
- [ ] Each system that a workflow calls is behind a named connection.
- [ ] Each connection that a workflow uses exists in the test environment.
- [ ] Each decision table has saved test cases.
- [ ] Each connector activity that the workflow uses has tests in the pipeline.
- [ ] The test set has a scenario for the main path of each workflow.
- [ ] The test set has a scenario for each rejection, each deadline and each failure that a step can report.
- [ ] The coverage report shows that one scenario or more reaches each end and each connected outcome.
- [ ] The scenarios run in the pipeline before a version is published to production.
- [ ] No scenario waits for a real deadline period.
- [ ] No scenario calls a production system.
- [ ] No endpoint runs a part of a workflow outside the normal start.
- [ ] No production trigger starts a workflow that exists for tests.
