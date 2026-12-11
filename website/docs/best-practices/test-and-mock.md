# Test a workflow and stand in for its surroundings

## Problem

A workflow engineer changes the renewal process and wants to know that it still works before it is published. The process calls the policy administration and a calculation service. In the test environment the calculation service is not available, and nobody wants a test to send a real letter.

The quick answers do damage. A "dry run" input is added to the production workflow and every step checks it. A mock of the calculation service is built as a workflow and published next to the real ones. A test endpoint is added that runs half of the process. After a year the production set contains test workflows, and production workflows contain test branches.

And the test itself is done once, by hand, on the main path. Nobody tries the rejection, the deadline or the failed call again after the next change.

## What you get without doing anything

- **Test Run** in the workflow editor runs the draft as it is now, without publishing. The run is temporary and is not listed with the normal runs. It stays available from the editor for 30 minutes after it starts.
- After a Test Run, you select an activity on the canvas to see its recorded inputs, outputs, outcome and incidents.
- **Test HTTP request** calls a published endpoint from the editor and shows the status, the content type and the body that a caller gets.
- A decision table keeps saved test cases, which you run from Decisions.
- A step reaches another system through a [connection](../glossary.md#connection) by name. Each environment decides what stands behind the name.

What is *not* done for you: a Test Run is a real execution. Its activities call the systems that the connections of the connected environment lead to. Nothing runs your scenarios again after a change, and nothing tells you which paths no test has reached.

## Practice

**Test the workflow as it is, with one repeatable scenario per path. What differs in a test is the environment around it: the connection points to a test system or a stand-in, and nothing in the diagram knows.**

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
| A draft while you build it | **Test Run** in the editor | Studio connected to the test environment |
| A workflow behind an HTTP endpoint | **Test HTTP request**, after publishing in the test environment | The real endpoint |
| A workflow with a user task | Published in the test environment | The task completed from the inbox |
| A decision table | Its saved test cases | Decisions |
| A reusable activity | A small workflow in the test environment that calls it with fixed inputs | Test Run |
| Every path, after every change | Scenarios in the pipeline | Stand-ins whose answer the test data chooses |

## Why

- **A test branch is a production branch.** An input that skips a check can be set in production too, by mistake or on purpose.
- **A mock that ships is a system nobody owns.** A workflow that pretends to be another system can be called in production, often with weaker access rules.
- **The connection is the seam.** The workflow is the same in every environment. Only what stands behind the connection name changes, so the workflow that was tested is the workflow that runs.
- **Each part is tested best where it is owned.** A rule tested through a whole process needs a process run for every rule case. A decision table tests it directly.
- **Paths break where nobody looks.** A rejection or deadline path that runs once a month fails without warning when no scenario tries it after each change.

## Rules

1. **A production workflow has no test inputs.** No "debug", "dry run" or "skip" input, and no branch that asks whether this is a test.
2. **A system is replaced at the connection.** The connection has the same name in every environment. In test it leads to a test system or to a stand-in service.
3. **Test and mock workflows do not ship.** What exists only for testing lives in the test environment and is not part of the set that goes to production.
4. **Each part is tested where it is owned.** A decision table by its own test cases, a connector activity by the platform team's tests, a workflow by running it. See [Make a business decision](decide.md).
5. **Every path has a scenario, and the scenarios run in the pipeline.** One for the main path, one for each rejection, each deadline and each failure. The measure is the share of paths that a scenario covers, not the number of tests.
6. **A test prepares its state; the workflow does not skip.** A test that needs an entity in a certain state prepares that state in the test system. It does not ask the workflow to skip a check.

## In the workflow

**While you build:**

1. Connect Studio to the test environment.
2. Use **Test Run** in the workflow editor. Give it the inputs of a real case. For a wait, deliver the event from the Runtime panel of the editor.
3. Select an activity on the canvas to see its recorded inputs, outputs, outcome and incidents.
4. For a workflow behind an HTTP endpoint, publish it in the test environment and use **Test HTTP request**.
5. For a workflow that opens a user task, publish it in the test environment and complete the task from the inbox. Test Run is meant for workflows without user tasks.
6. Run the saved test cases of every decision table the workflow uses, before every change of the table.
7. Test a reusable activity through a small workflow in the test environment that calls it with fixed inputs. Keep that workflow out of the production set.
8. For a system that is not available in test, ask for a stand-in behind the connection. Do not build a workflow that pretends to be the system.

**Scenarios, one per path:**

1. List the paths from the diagram: the main path, one per rejection, one per deadline path, one per failure that a step can report. Every end and every connected outcome is on at least one path.
2. Write each scenario down next to the workflow in the test set: the inputs, what each stand-in answers, what is delivered while the run waits (an event, a call-back, a completed task), and what is expected. Expect the end that is reached, the result, and the steps that must not have run, such as "no payment was requested".
3. Let the test data choose the answer of a stand-in: one policy number that is rejected, one for which the calculation service gives no answer. The workflow stays the same.
4. Do not wait 30 days for a deadline scenario. Make the period a named setting and give it a short value in the test environment. See [Use configuration, constants and feature flags](configuration.md).
5. Let the scenarios run in the pipeline against the workflow as it is published in the test environment, after every change and before publication to production.
6. Read the coverage report after each run: the ends, outcomes and steps that no scenario reached. Add a scenario for each, or remove a path that cannot be reached.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| The same connection names in every environment, each with its own address and credentials | Connection | A workflow is changed when it moves between environments, or a connector key in configuration points to a mock |
| A stand-in service for each system that has no test instance, reached through the test connection | Connection | A mock of a system is built as a workflow with an endpoint |
| Stand-ins whose answer is chosen by the test data, including a rejection, a slow answer and a failure | Connection | A rejection or failure path can only be reached by changing the workflow |
| A test environment that Studio connects to | Host setting | Workflow engineers test by publishing to production and watching |
| Tests for every connector activity, run without a live system | Check in the pipeline | A connector activity's mapping or failure behaviour is only seen in a workflow run |
| A release step that selects what goes to production | Check in the pipeline | A workflow with "Mock" or "Test" in its name is published in production |
| A scenario runner that starts each scenario, delivers what the run waits for, and compares the run with the expectation | Check in the pipeline | A change is tested by one person who runs the main path once |
| A coverage report: the steps and outcomes of the published workflow that are in no scenario's run | Report | A rejection path fails in production and nobody can say when it last worked |
| Deadline periods as named settings, with short values in the test environment | Setting | A deadline scenario waits for the real period |

When you ask for a stand-in, give the system, the operations the workflow calls, and the test data that must lead to each answer: success, rejection, slow answer and failure. How the platform team builds and tests connector activities is on [Building capabilities](../solution/building-capabilities.md). How the whole solution is tested, against the composition in its repository, is on [Testing an Elsa 4 solution](../solution/testing.md).

## Elsa 4 capabilities used

- **Test Run**: runs the draft from the editor without publishing; the run is temporary, is not listed with the normal runs, and cannot be scheduled or started as a published workflow.
- **Test HTTP request**: calls a published endpoint from the editor and shows the real response.
- **Runtime API**: starts a published workflow with inputs and an idempotency key and returns the id of the run; reads the status of a run; reads its history per completed activity.
- **User task API**: completes a task of a waiting run with an action and data.
- **Decision test cases**: saved with the decision table and run from Decisions or through its API.
- **Connections**: referenced by name; each environment decides what stands behind the name.
- **Run history**: what a run did, step by step, to compare with what was expected.

## Checks

- [ ] No workflow in the production set has a name that marks it as a test or a mock.
- [ ] No workflow in the production set has a route that marks it as a test or a mock.
- [ ] No production workflow has an input that exists for testing.
- [ ] No production workflow has a branch that turns off a check, a reservation or a write for testing.
- [ ] Every system a workflow calls is reached through a named connection.
- [ ] Every connection a workflow uses exists in the test environment.
- [ ] Every decision table has saved test cases.
- [ ] Every connector activity the workflow uses has tests in the pipeline.
- [ ] The test set has a scenario for the main path of every process.
- [ ] The test set has a scenario for each rejection, each deadline and each failure a step can report.
- [ ] The coverage report shows every end and every connected outcome reached by at least one scenario.
- [ ] The scenarios run in the pipeline before a version is published to production.
- [ ] No scenario waits for a real deadline period.
- [ ] No scenario calls a production system.
- [ ] No endpoint runs a part of a process outside the normal entry.
- [ ] No production trigger starts a workflow that exists for testing.
