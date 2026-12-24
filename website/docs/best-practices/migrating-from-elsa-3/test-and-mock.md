# Migrating from Elsa 3: tests and mocks

The Elsa 4 practice is on [Test a workflow and stand in for its surroundings](../test-and-mock.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

An Elsa 3 set of workflows that has no place for tests keeps them among the production definitions:

- **Test endpoints.** Endpoints under a test path run the real first half of a workflow, such as preparation and calculation. They store the result of each stage in a file store, so that people can inspect it.
- **A dry-run context.** The shared context object gets a "dry run" marker and a "locking off" marker. Production sub-workflows read them and skip their writes.
- **A job without consequences.** A variant of the workflow that runs only the steps that do not write.
- **Mocks as workflows.** A workflow with an HTTP endpoint acts as another system. In test, a connector key in configuration points to it.
- **Debug inputs.** A production workflow has an input that makes it skip a call.
- **A copy without checks.** A clone of an entry workflow without working validation, used for tests and bulk loads.

In one analysed setup of 220 definitions:

- about 12 definitions existed for tests or mocks;
- two mocks were published as workflows. One had an endpoint with authorization off. The other answered 200 with a body that says 500;
- one test endpoint took the name of a database procedure from the request body. It needed a login, but had no access policy;
- a scheduled production trigger started a workflow whose name begins with "Test";
- one production workflow had an input that skipped a calculator during debugging;
- one clone of an entry workflow replaced each validation schema with an empty object;
- 32 definitions had stored test values for their variables.

## How to recognise it

Search your export for:

- Names and routes that contain test, mock, validate, dummy or "without".
- Inputs and fields with the name debug, dry run, bypass or skip.
- Conditions that read such a field before a write or a reservation.
- Endpoints with authorization off, or with login and no policy.
- Triggers whose target has a test name.
- Definitions that differ from another definition only by removed checks.
- `VariableTestValues` in the custom properties of definitions.

Mark each hit as one of three kinds: a workflow test, a replacement for a system, or a production feature with an unlucky name. Migrate only the last kind without change.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Test endpoint that runs half a workflow | Test Run of the draft, or of the reusable activity through a small test workflow that stays in the test environment |
| Dry-run marker that production workflows read | Gone; the connections of the test environment lead to test systems |
| Mock as a workflow with an endpoint | A stand-in service behind the test connection |
| Connector key in configuration that points to the mock | The same connection name in each environment |
| Debug input | Gone |
| Clone without validation | Gone; one entry workflow, tested with valid cases |
| Calculation tests connected to a job trigger | Test cases of the decision table, or unit tests of the activity that calls the calculation engine |
| Stored variable test values | Inputs of a Test Run |

## What the converter does

- The converter does not separate test definitions from production definitions. It converts all that is in the export, endpoints and triggers included.
- The converter refuses a script that reads configuration, such as a connector key, if the host does not register the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- The converter does not copy a literal credential on an HTTP call (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`). A computed credential converts with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`).
- The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Mark each test, mock and debug hit as test, stand-in or production | Workflow engineer |
| Do not put test and mock definitions in the import | Workflow engineer |
| Configure the test environment and its connections | Platform team |
| Make stand-in services for systems without a test installation | Platform team |
| Remove dry-run and debug inputs, and the branches that read them | Workflow engineer |
| Change the cases behind the old test endpoints into a list of test cases with expected results | Workflow engineer, with a domain expert |
| Move calculation and rule tests to decision test cases or unit tests | Domain expert and platform team |
| In the old setup, close the test endpoints that are open to more callers than the workflow that they test | Operator |

A sound order is:

1. Sort the hits, so that you do not migrate a test item by accident.
2. Keep the old test cases as the acceptance set for the migrated workflows.
