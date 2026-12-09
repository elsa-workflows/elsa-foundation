---
id: migrate-test-and-mock
title: "Migrating from Elsa 3: tests and mocks"
practice: test-and-mock
---

# Migrating from Elsa 3: tests and mocks

The Elsa 4 practice is on [Test a workflow and stand in for its surroundings](../test-and-mock.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

An Elsa 3 set that has no place for tests keeps them among the production definitions:

- **Test endpoints.** Endpoints under a test path run the real first half of a process, such as preparation and calculation, and store each stage's result in a file store for inspection.
- **A dry-run context.** The shared context object gets a "dry run" marker and a "locking off" marker. Production sub-workflows read them and skip their writes.
- **A job without consequences.** A variant of the process that runs only the steps that do not write.
- **Mocks as workflows.** A workflow with an HTTP endpoint pretends to be another system, and a connector key in configuration points to it in test.
- **Debug inputs.** A production workflow has an input that makes it skip a call.
- **A copy without checks.** A clone of an entry workflow with validation neutralised, used for tests and bulk loads.

In one analysed setup of 220 definitions:

- about 12 definitions existed for testing or mocking;
- two mocks were published as workflows. One had an endpoint with authorization switched off, and one answered 200 with a body that says 500;
- one test endpoint took the name of a database procedure from the request body, with login required and no access policy;
- a scheduled production trigger started a workflow whose name begins with "Test";
- one production workflow had an input for bypassing a calculator while debugging;
- one clone of an entry workflow replaced every validation schema by an empty object;
- 32 definitions carried stored test values for their variables.

## How to recognise it

Search your export for:

- Names and routes that contain test, mock, validate, dummy or "without".
- Inputs and fields named debug, dry run, bypass or skip.
- Conditions that read such a field before a write or a reservation.
- Endpoints with authorization off, or with login and no policy.
- Triggers whose target has a test name.
- Definitions that differ from another only by removed checks.
- `VariableTestValues` in the custom properties of definitions.

Mark every hit as one of three: a test of a process, a stand-in for a system, or a production feature with an unlucky name. Only the last kind is migrated as it is.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Test endpoint that runs half a process | Test Run of the draft, or of the reusable activity through a small test workflow that stays in the test environment |
| Dry-run marker read by production workflows | Gone; the test environment's connections lead to test systems |
| Mock as a workflow with an endpoint | A stand-in service behind the test connection |
| Connector key in configuration that points to the mock | The same connection name in every environment |
| Debug input | Gone |
| Clone without validation | Gone; one entry workflow, tested with valid cases |
| Calculation tests wired to a job trigger | Test cases of the decision table, or unit tests of the activity that calls the engine |
| Stored variable test values | Inputs of a Test Run |

## What the converter does

- The converter does not tell test definitions from production definitions. It converts what is in the export, endpoints and triggers included.
- A script that reads configuration, such as a connector key, is refused unless the host registers the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- A literal credential on an HTTP call is not carried over (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`); a computed one converts with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`).
- Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Mark every test, mock and debug hit as test, stand-in or production | Process engineer |
| Leave test and mock definitions out of the import | Process engineer |
| Set up the test environment and its connections | .NET engineer |
| Build stand-in services for systems without a test instance | .NET engineer |
| Remove dry-run and debug inputs and the branches that read them | Process engineer |
| Turn the cases behind the old test endpoints into a list of test cases with expected results | Process engineer, with a domain expert |
| Move calculation and rule tests to decision test cases or unit tests | Domain expert and .NET engineer |
| Close test endpoints in the old setup that are open more widely than the process they test | Operations |

A sound order is: sort the hits first, so that nothing for testing is migrated by accident, and keep the old test cases as the acceptance set for the migrated processes.
