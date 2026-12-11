# Testing an Elsa 4 solution

Everything in the repository of a solution is tested: every feature you build, every workflow you keep, and the way they work together. The tests run against the composition in `shells.json`, started from the same files that run in production. A tagged commit then proves that exactly this composition passes exactly these tests.

This page is for the platform team and for the AI skills they give workflow engineers. How a workflow engineer tests a single workflow while drawing it is on [Test a workflow and stand in for its surroundings](../best-practices/test-and-mock.md).

## Three kinds of test

| Kind | What it tests | Where it runs | Required |
|---|---|---|---|
| Unit tests | Each custom component in `features/`: activities, connector activities, host functions, pick lists | In the build, without a host | Every line and every branch, where possible |
| Workflow tests | Each workflow kept in the repository: every branch and every dependency | Against the host started from the repository's composition | Every branch and every dependency |
| Integration tests | How your features work with the selected Elsa features, and with each other | Against the host started from the repository's composition | The cases agreed with the user |

## The composition under test

The tests start the host the way production starts it:

- the Foundation host image at the tag pinned in `docker-compose.yml`;
- `appsettings.json` mounted as `/app/appsettings.json`: the feeds with pinned versions, the feed with the packages just built from `features/`, and your own settings;
- `shells.json` mounted as `/app/shells.json`: the Elsa features and your own features, with their settings;
- `workflows/`, when workflows are kept as files, imported and published when the host starts.

There is no separate test composition. What differs in a test is only what an environment overlay or an environment variable may change: the addresses behind connection names, secrets, and short values for periods. Start the host with `docker-compose.yml`, wait until `/health/ready` answers, then run the workflow and integration tests against it.

## Unit tests of custom components

- Every project in `features/` has a test project in `tests/`.
- Every line and every branch of each feature is covered by a test, where possible, measured in the pipeline. Code that cannot be reached from a test is marked as excluded, with the reason next to it.
- Test what the component promises: its inputs, its result, each declared outcome, each fault with its code, and that a repeat with the same operation key does not write twice.
- A connector activity is tested without a live system: with in-memory connections and secrets. See [Building capabilities](../best-practices/building-capabilities.md).

## Workflow tests

Each workflow, reusable activity and decision table kept in the repository has tests that cover:

- **Every branch.** Every outcome that a step can give and the workflow connects, every end, and every path of the diagram is reached by at least one test.
- **Every dependency.** Every activity, reusable activity, decision table, connection, setting, script library, event and dispatched workflow the workflow uses is exercised by at least one test. A dependency on another system is reached through its connection, with a stand-in behind the connection name.

A workflow test starts a published workflow through the runtime API with inputs, delivers what the run waits for (an event, an HTTP call, a completed user task), and compares the run with what is expected: the end that is reached, the result, the steps that ran and the steps that must not have run. Use short periods for deadlines through settings, never real waits.

## Integration tests

Integration tests are defined together with the user of the solution, for each custom feature. Ask:

- How does this feature work with the Elsa features selected in `shells.json`? For example, with persistence, with HTTP endpoints, with the identity features, with scheduling.
- How do the custom features work with each other?

Write down the answers as test cases in `tests/`, and run them against the same composition as the workflow tests.

## In the pipeline

1. Build the packages from `features/` and run the unit tests with line and branch coverage. Stop when a line or branch is neither covered nor excluded with a reason.
2. Publish the packages to the feed that `appsettings.json` names for this build.
3. Start the host with `docker-compose.yml` and wait for `/health/ready`.
4. Run the workflow tests and the integration tests.
5. Release only the commit whose tests all passed, with the composition in `shells.json` it was tested with.

## Checks

- [ ] Every project in `features/` has a test project in `tests/`.
- [ ] The pipeline fails when a line or branch of a feature is neither covered nor excluded with a reason.
- [ ] Every exclusion from coverage states its reason.
- [ ] Every workflow kept in the repository has tests.
- [ ] Every connected outcome and every end of each workflow is reached by a test.
- [ ] Every dependency of each workflow is exercised by a test.
- [ ] Every custom feature has integration tests agreed with the user.
- [ ] The workflow and integration tests run against the host started from the repository's `docker-compose.yml`, `appsettings.json` and `shells.json`.
- [ ] No test uses a composition other than `shells.json`.
- [ ] No test calls a production system.
- [ ] No test waits for a real deadline period.
