---
id: test-and-mock
title: Test a workflow and stand in for its surroundings
principles: [diagram-is-the-procedure, configuration-is-named, no-process-no-workflow, activity-is-a-technical-capability]
capabilities: [test-run, test-http-request, decision-test-cases, connections, connector-harness, run-history]
evidence: field
---

# Test a workflow and stand in for its surroundings

## Problem

A process engineer changes the renewal process and wants to know that it still works before it is published. The process calls the policy administration and a calculation service. In the test environment the calculation service is not available, and nobody wants a test to send a real letter.

The quick answers do damage. A "dry run" input is added to the production workflow and every step checks it. A mock of the calculation service is built as a workflow and published next to the real ones. A test endpoint is added that runs half of the process. After a year the production set contains test workflows, and production workflows contain test branches.

## Practice

**Test the workflow as it is. What differs in a test is the environment around it: the connection points to a test system or a stand-in, and nothing in the diagram knows.**

```mermaid
flowchart LR
    subgraph W[Workflow: the same in every environment]
        A[Get policy] --> B[Calculate premium] --> C[Record renewal]
    end
    B -.->|connection: calculation| P[Production: calculation service]
    B -.->|connection: calculation| T[Test: stand-in with fixed answers]
```

Four rules follow:

1. **A production workflow has no test inputs.** No "debug", "dry run" or "skip" input, and no branch that asks whether this is a test.
2. **A system is replaced at the connection.** The connection has the same name in every environment. In test it leads to a test system or to a stand-in service.
3. **Test and mock workflows do not ship.** What exists only for testing lives in the test environment and is not part of the set that goes to production.
4. **Each part is tested where it is owned.** A decision table by its own test cases, a connector activity by its unit tests, a workflow by running it.

## In the workflow

1. While you build, use **Test Run** in the workflow editor. It runs the draft as it is now, without publishing. Select an activity on the canvas to see its recorded inputs, outputs, outcome and incidents.
2. Connect Studio to a test environment when you do this. A Test Run is a real execution: its activities call the systems that the connections of that environment lead to.
3. Give the Test Run the inputs of a real case. For a wait, deliver the event from the Runtime panel of the editor.
4. For a workflow behind an HTTP endpoint, publish it in the test environment and use **Test HTTP request**. It calls the published endpoint and shows the status, the content type and the body that a caller gets.
5. Test a workflow that opens a user task by publishing it in the test environment and completing the task from the inbox. Test Run is meant for workflows without user tasks.
6. Test rules where they live. A decision table has saved test cases; run them before every change of the table. See [Make a business decision](decide.md). Do not test rules by running whole processes.
7. Test a reusable activity through a small workflow in the test environment that calls it with fixed inputs. Keep that workflow out of the production set.
8. For a system that is not available in test, ask for a stand-in behind the connection. Do not build a workflow that pretends to be the system.
9. Keep a list of cases with their expected result for each process: one per business path, including the rejections. Run them in the test environment after every change and compare the outcome of each run.

A test that needs an entity in a certain state prepares that state in the test system. It does not ask the workflow to skip a check.

## Provided by the .NET engineer

| What | Why |
|---|---|
| Unit tests for every connector activity, with `ConnectorHarness` | So the call, the mapping and the failure behaviour are proven without a running system. The harness gives in-memory secrets and connections and records the requests |
| The same connection names in every environment, each with its own address and credentials | So a workflow moves between environments unchanged |
| A stand-in service for each system that has no test instance, reached through the test connection | So a missing system is replaced outside the workflow set |
| A test environment that the process engineers' Studio connects to | So a Test Run never touches production systems |
| A release step that selects what goes to production | So test workflows and stand-ins stay behind |
| A runner that starts the listed cases through the runtime API and reads the result and history of each run, when cases must run automatically | So a regression is found before publication |

Signs that something is missing:

- A workflow with "Mock" or "Test" in its name is published in production.
- A production workflow has an input that is used only in tests.
- Process engineers test by publishing to production and watching.
- An endpoint exists that runs part of a process "without consequences".

## Elsa 4 capabilities used

- **Test Run**: runs the draft from the editor without publishing; the run is temporary, is not listed with the normal runs, and cannot be scheduled or started as a published workflow.
- **Test HTTP request**: calls a published endpoint from the editor and shows the real response.
- **Decision test cases**, saved with the decision table.
- **Connections**: referenced by name; each environment decides what stands behind the name.
- **Connector SDK**: `ConnectorHarness` in the test project that the connector template creates.
- **Run history**, to compare what a test case did with what was expected.

A Test Run stays available from the editor for 30 minutes after it starts.

## Signs it is going wrong

- An input named "debug", "dry run" or "bypass" on a workflow that runs in production.
- A branch that turns off a check, a reservation or a write "for testing".
- A mock of a system built as a workflow with an endpoint.
- Test endpoints next to the production endpoints, with weaker access rules.
- A scheduled job in production that starts a workflow named "Test".
- A copy of a workflow with the validation removed, used for tests and bulk loads.

## Checks

- [ ] No workflow in the production set has a name or a route that marks it as a test or a mock.
- [ ] No production workflow has an input, variable or branch that exists for testing.
- [ ] Every system a workflow calls is reached through a named connection that exists in the test environment.
- [ ] Every decision table has saved test cases.
- [ ] Every connector activity has unit tests.
- [ ] Every process has a list of test cases that covers each business path.
- [ ] No endpoint runs a part of a process outside the normal entry.
