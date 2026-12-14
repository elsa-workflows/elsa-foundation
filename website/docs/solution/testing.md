# Testing an Elsa 4 solution

The platform team tests everything in the repository of a solution. That is each feature that you build, each workflow that you keep, and how they work together. The tests run against the composition in `shells.json`. The host for the tests starts from the same files that run in production. A tagged commit then proves that exactly this composition passes exactly these tests.

This page is for the platform team and for the AI skills that the platform team gives to workflow engineers. A workflow engineer tests a single workflow in the designer. [Test a workflow and stand in for its surroundings](../best-practices/test-and-mock.md) tells how.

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
- `workflows/`, if you keep workflows as files. The host imports and publishes them when it starts.

There is no separate test composition. A test changes only what an environment overlay or an environment variable can change. These are the addresses behind the names of connections, and the secrets. Start the host with `docker-compose.yml`. Wait until `/health/ready` returns 200. Then run the workflow tests and the integration tests against the host.

## Unit tests of custom components

- Every project in `features/` has a test project in `tests/`.
- Where possible, a test covers every line and every branch of each feature. The pipeline measures the coverage. If no test can reach some code, mark that code as excluded, with the reason next to it.
- Test what the component promises: its inputs, its result, each declared outcome and each fault with its code. Also test that a repeat with the same operation key does not write twice.
- Test a connector activity without a live system. Use in-memory connections and secrets. See [Building capabilities](building-capabilities.md).

## Workflow tests

Each workflow, reusable activity and decision table has tests that cover:

- **Every branch.** At least one test reaches each connected outcome of each step, each end, and each path of the diagram, except a deadline path while the default host does not run a Delay with a computed duration.
- **Every dependency.** At least one test uses each activity, reusable activity, decision table, connection, setting, script library, event and dispatched workflow of the workflow. A test reaches another system through its connection. A stand-in is behind the name of the connection.

A workflow test starts a published workflow through the runtime API with inputs. It gives the run what the run waits for: an HTTP request, a completed user task, or an event from a test workflow with **Publish Event** or from the event producer of the application. Then it compares the run with the expected run. It compares the end that the run reaches, the result, the steps that ran and the steps that must not run. Never use real waits. The default host does not run a Delay with a computed duration yet, so a deadline path cannot get a short period from a setting. Until it can, a deadline path is outside the branch rule.

## Integration tests

The platform team and the user of the solution agree on the integration tests for each custom feature. Ask:

- How does this feature work with the Elsa features selected in `shells.json`? For example, with persistence, with HTTP endpoints, with the identity features, with scheduling.
- How do the custom features work with each other?

Write the answers as test cases in `tests/`. Run them against the same composition as the workflow tests.

## In the pipeline

1. Build the packages from `features/`. Run the unit tests with line coverage and branch coverage. If a line or a branch has no coverage and no exclusion with a reason, stop.
2. Publish the packages to the feed that `appsettings.json` names for this build.
3. Start the host with `docker-compose.yml`. Wait until `/health/ready` returns 200.
4. Run the workflow tests and the integration tests.
5. Release only a commit whose tests all passed. Release it with the composition in `shells.json` that the tests used.

## Checks

- [ ] Every project in `features/` has a test project in `tests/`.
- [ ] The pipeline fails when a line or branch of a feature is neither covered nor excluded with a reason.
- [ ] Every exclusion from coverage states its reason.
- [ ] Every workflow kept in the repository has tests.
- [ ] A test reaches every connected outcome and every end of each workflow, except a deadline path while the default host does not run a Delay with a computed duration.
- [ ] A test uses every dependency of each workflow.
- [ ] Every custom feature has integration tests agreed with the user.
- [ ] The workflow and integration tests run against the host started from the repository's `docker-compose.yml`, `appsettings.json` and `shells.json`.
- [ ] No test uses a composition other than `shells.json`.
- [ ] No test calls a production system.
- [ ] No test waits for a real deadline period.
