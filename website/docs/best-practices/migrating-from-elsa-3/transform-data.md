---
id: migrate-transform-data
title: "Migrating from Elsa 3: data mapping"
practice: transform-data
---

# Migrating from Elsa 3: data mapping

The Elsa 4 practice is on [Map data between shapes](../transform-data.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3 most variables were declared as Object, and a script read them through generated accessors. Nothing checked a shape before the workflow ran, so mapping spread over several forms:

- a custom transformation activity with the mapping looked up by key;
- a mapping script fetched from a registry and run in place;
- a mapping written inline in an activity input;
- JavaScript in Run JavaScript and Set Variable steps;
- a mapping service called per product.

Around these came repair steps: fix a key, fix a structure, turn a single object into a list, turn empty objects into null, turn a number into a text. Scripts copied values by serializing and parsing them, because an object handed to a script was live and a change reached the variable.

In one analysed setup of 220 definitions:

- 1,169 of 1,686 variables were declared as Object;
- there were 4,278 scripts with 946,402 characters. Of the 1,713 scripts of 100 characters or more, 659 were exact copies of another;
- 51 definitions ran 94 transformations, and 33 more called a wrapper around the transformation;
- 94 definitions ran 273 scripts as steps, and 110 definitions set 352 variables;
- 39 definitions held scripts that deep-copy a value by serializing and parsing it;
- one inline mapping was 2,899 characters long, and one step ran five scripts in a row;
- one script assigned the result of a `forEach` to the variable that the next step iterates, and one filter used an assignment where a comparison was meant.

## How to recognise it

Search your export for:

- Variables, inputs and outputs of type Object. Count them per definition.
- `JSON.parse(JSON.stringify(` and `JSON.parse(toJson(`.
- Activity names that start with Fix, Convert, Temp or Set.
- Run JavaScript and Set Variable steps: the count per definition, and the length of each script.
- Scripts that occur more than once after you remove whitespace.
- Loops whose body appends to a variable.
- The custom transformation activity: inline mappings against mappings by key.
- Functions that are defined at the top of many scripts.

Group the copied scripts by what they do. Each group is one library function, one activity, or nothing at all once the data is typed.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Object variables read through accessors | Typed variables, inputs and outputs |
| Set Variable that copies one field | An expression on the input that needs the field |
| Loop that appends to a list variable | One expression that returns the list |
| Deep copy by serializing and parsing | Gone; an expression on an input cannot change a variable |
| Inline mapping in an activity input | A mapping activity with the mapping selected by name |
| Mapping script fetched from a registry and run | The same mapping activity |
| Function pasted into many scripts | A function in a script library or a host function |
| Repair step after a call | An activity that returns the right shape |

## What the converter does

- Generated accessors such as `getOrder()` and `getVariable("Order")` convert to a read of the variable by name.
- `toJson(x)` converts to `JSON.stringify(x)` with a warning (`ELS3-BEHAVIOUR-TOJSON-STRINGIFY`), because the two escape differently.
- An input expression that changes a value it read from a variable is refused (`ELS3-INPUT-CHANGES-VARIABLE`). Move the change into a Run JavaScript step before the input, or change a local copy.
- A call to a custom function is refused unless the host registers a host function or a script library with that function (`ELS3-JS-HOST-FUNCTION-MISSING`). The call then converts to the name with its namespace.
- A custom transformation activity is refused (`ELS3-ACTIVITY-UNMAPPED-TYPE`) until an Elsa 4 activity declares that it replaces that Elsa 3 type.
- A variable of a custom type that Elsa 4 does not know converts as a free-form value, with a note (`ELS3-VARIABLE-TYPE-UNREGISTERED`), until a host feature registers the type.
- A script that uses a value as a live .NET object, or a .NET type, is refused. Values in an Elsa 4 script are JSON.
- Scripts, repair steps and Object variables convert as they are. Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Group the copied scripts and name the function behind each group | Process engineer and .NET engineer |
| Provide the script library and the host functions under an agreed namespace | .NET engineer, with operations |
| Build the mapping activity and move mappings to the place where they are kept by name | .NET engineer |
| List the messages that workflows exchange and register their types | .NET engineer, with an architect |
| Per reusable definition: type the inputs and outputs, then remove copies and repair steps at its call sites | Process engineer |
| Replace loops that build a list by an expression | Process engineer |
| Review each remaining Run JavaScript step: workflow-specific logic, or a missing function or activity | Process engineer |

A sound order is: the library and the mapping activity first, so that definitions convert; then types, bottom-up from the most-called reusable definitions; repair steps last, because most of them disappear with the types.
