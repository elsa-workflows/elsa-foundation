---
id: migrate-validate-input
title: "Migrating from Elsa 3: input validation"
practice: validate-input
---

# Migrating from Elsa 3: input validation

The Elsa 4 practice is on [Validate input and report errors](../validate-input.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 had no validation activity of its own, so setups brought a custom one and built the rest around it. One validation was usually four parts:

1. Look up the schema by key in a registry.
2. Handle "schema not found" with a response.
3. Validate, with a Success and a Fail port.
4. Map the errors to the error body in a script and write a 400.

Where a request held several items, a loop validated each one and collected the errors in a variable. Rules that a schema could not express went into a hand-written script, or into an external rules service that returned its status inside a message text.

In one analysed setup of 220 definitions:

- 52 definitions held 58 validations;
- each use took three activities and an error-mapping script, and the script for the error body was found in 42 places;
- 11 definitions had the schema written inline, in the activity or in a variable;
- one intake existed a second time "without validation", with every schema replaced by an empty object;
- one intake looped over an empty list, so its validation and the seven activities behind it never ran;
- a hand-written rule script existed twice, as a near copy per domain;
- two intakes answered 200 when the schema could not be fetched.

## How to recognise it

Search your export for:

- The custom validation activity, and what stands directly before and after it.
- Registry or configuration look-ups whose result is only used as a schema.
- Schema text in activity inputs and variable defaults: look for `"$schema"`, `"properties"` and `"required"`.
- Loops whose body is a validation and an append to an error list.
- Scripts that build an error list or contain the text of a validation message.
- Definitions with "validation" in the name that contain only scripts.
- Pairs of definitions where one has "without validation" in its name.
- Validations that are not at the start of an endpoint workflow.

For each validation, record what is validated, against which schema, and who receives the findings. Validations deep inside the process are candidates for removal once the inputs are typed.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Schema look-up, not-found branch, validation, error-mapping script | One validation activity with the schema selected by name |
| Success and Fail ports | The outcomes Valid and Invalid |
| Error list built in a script | A typed list of findings returned by the activity |
| "Schema not found" answered by hand | A fault; the endpoint answers for it |
| Schema pasted inline | A schema in the schema store, referenced by name |
| Loop that validates items and collects errors | One validation of the whole list |
| Rule script | A decision table, or a rule set on the validation activity |
| Validation repeated in inner workflows | Typed and required inputs |
| Copy of a workflow without validation | Gone; a test uses the same workflow |

## What the converter does

- A custom validation activity is not in the converter's map. It is refused (`ELS3-ACTIVITY-UNMAPPED-TYPE`) until an Elsa 4 activity declares that it replaces that Elsa 3 type. The same holds for a custom registry look-up.
- When a replacement exists, its inputs must match the Elsa 3 members (`ELS3-ACTIVITY-UNKNOWN-MEMBER`), and a connection from a port the Elsa 4 activity does not have is refused (`ELS3-ACTIVITY-GRAPH-OUTCOME-UNMAPPED`).
- Scripts that map errors convert as scripts. A script that reads configuration is refused unless the host registers the function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- Workflow inputs convert with their types. An optional input whose type has no default that Elsa 4 can supply is refused (`ELS3-INPUT-DEFAULT-REQUIRED`).
- A dispatch that passes an input the target does not declare is refused (`ELS3-ACTIVITY-DISPATCH-INPUT-UNDECLARED`); Elsa 3 ignored such an input.
- Converting does not apply the practice. A replacement that keeps the Elsa 3 ports and inputs converts the old four-part shape as it is.

## Plan items

| Item | Owner |
|---|---|
| List every validation: what, which schema, who gets the findings | Process engineer |
| Choose the shape of a finding and of the "not valid" answer | Architect, with the owners of the API |
| Build the validation activity with Valid and Invalid, a schema pick list and a fault for a missing schema | .NET engineer |
| Move inline schemas to the schema store | Process engineer |
| Decide per rule script: decision table, rule set, or part of the schema | Process engineer, with a domain expert |
| Replace each four-part validation by the one activity | Process engineer |
| Type the inputs of inner workflows and remove their validations | Process engineer |
| Remove the copies without validation | Process engineer |

A sound order is: agree the shape of a finding, build the activity as a replacement so that definitions convert, then simplify the intakes one by one.
