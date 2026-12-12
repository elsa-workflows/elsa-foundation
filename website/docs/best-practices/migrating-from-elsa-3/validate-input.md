# Migrating from Elsa 3: input validation

The Elsa 4 practice is on [Validate input and report errors](../validate-input.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 had no validation activity of its own. So setups added a custom one and made the rest around it. One validation usually had four parts:

1. Read the schema by key from a registry.
2. Answer "schema not found" with a response.
3. Validate, with a Success and a Fail outcome.
4. Map the errors to the error body in a script, and write a 400.

When a request had several items, a loop validated each item and collected the errors in a variable. Some rules were not possible in a schema. Those rules went into a script written by hand, or into an external rules service. That service returned its status in a message text.

In one analysed setup of 220 definitions:

- 52 definitions had 58 validations;
- each use took three activities and an error-mapping script. The script for the error body appeared in 42 places;
- 11 definitions had the schema written inline, in the activity or in a variable;
- one intake existed a second time "without validation". In that copy, an empty object replaced each schema;
- one intake looped over an empty list. So its validation and the seven activities after it never ran;
- a rule script written by hand existed twice, as a near copy for each domain;
- two intakes answered 200 when they could not get the schema.

## How to recognise it

Search your export for:

- The custom validation activity, and the steps directly before and after it.
- Registry or configuration reads whose result the workflow uses only as a schema.
- Schema text in activity inputs and variable defaults: search for `"$schema"`, `"properties"` and `"required"`.
- Loops whose body is a validation and an addition to an error list.
- Scripts that make an error list or contain the text of a validation message.
- Definitions with "validation" in the name that contain only scripts.
- Pairs of definitions where one has "without validation" in its name.
- Validations that are not at the start of an endpoint workflow.

For each validation, record what it validates, against which schema, and who receives the findings. Some validations are deep in the workflow. When the inputs have types, you can possibly remove those validations.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Schema read, not-found branch, validation, error-mapping script | One validation activity, with the schema selected by name |
| Success and Fail outcomes | The outcomes Valid and Invalid |
| Error list made in a script | A typed list of findings that the activity returns |
| "Schema not found" answered by hand | A fault; the endpoint answers for it |
| Schema pasted inline | A schema in the schema store, referenced by name |
| Loop that validates items and collects errors | One validation of the whole list |
| Rule script | A decision table, or a rule set on the validation activity |
| Validation repeated in inner workflows | Typed and required inputs |
| Copy of a workflow without validation | Gone; a test uses the same workflow |

## What the converter does

- The map of the converter does not contain a custom validation activity. The converter refuses it (`ELS3-ACTIVITY-UNMAPPED-TYPE`). The refusal stays until an Elsa 4 activity declares that it replaces that Elsa 3 type. The same is true for a custom registry read.
- When a replacement exists, its inputs must match the Elsa 3 members (`ELS3-ACTIVITY-UNKNOWN-MEMBER`). The converter refuses a connection from an outcome that the Elsa 4 activity does not have (`ELS3-ACTIVITY-GRAPH-OUTCOME-UNMAPPED`).
- Scripts that map errors convert as scripts. The converter refuses a script that reads configuration, if the host does not register the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- Workflow inputs convert with their types. The converter refuses an optional input if Elsa 4 cannot give a default for its type (`ELS3-INPUT-DEFAULT-REQUIRED`).
- The converter refuses a dispatch that gives an input that the target does not declare (`ELS3-ACTIVITY-DISPATCH-INPUT-UNDECLARED`). Elsa 3 ignored such an input.
- The conversion does not apply the practice. If a replacement keeps the Elsa 3 outcomes and inputs, the old shape with four parts converts without change.

## Plan items

| Item | Owner |
|---|---|
| List each validation: what, which schema, who gets the findings | Workflow engineer |
| Select the shape of a finding and of the "not valid" answer | Architect, with the owners of the API |
| Make the validation activity with Valid and Invalid, a pick list for the schema, and a fault for a missing schema | Platform team |
| Move inline schemas to the schema store | Workflow engineer |
| Decide for each rule script: decision table, rule set, or part of the schema | Workflow engineer, with a domain expert |
| Replace each four-part validation with the one activity | Workflow engineer |
| Give the inputs of inner workflows types, and remove their validations | Workflow engineer |
| Remove the copies without validation | Workflow engineer |

A sound order is:

1. Agree the shape of a finding.
2. Make the activity as a replacement, so that the definitions convert.
3. Simplify the intakes, one at a time.
