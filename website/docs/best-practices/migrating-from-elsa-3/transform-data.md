# Migrating from Elsa 3: data mapping

The Elsa 4 practice is on [Map data between shapes](../transform-data.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3, most variables had the type Object, and a script read them through generated accessors. Nothing checked a shape before the workflow ran. So the mapping was in several forms:

- a custom transformation activity that reads the mapping by key;
- a mapping script that a step gets from a registry and runs in place;
- a mapping written inline in an activity input;
- JavaScript in Run JavaScript and Set Variable steps;
- a mapping service, called for each product.

Around these forms were repair steps. They fixed a key or a structure. They changed a single object into a list, empty objects into null, or a number into a text. Scripts copied values: they serialized a value and parsed it again. The reason: an object that a script received was live, and a change to it reached the variable.

In one analysed setup of 220 definitions:

- 1,169 of 1,686 variables had the type Object;
- there were 4,278 scripts with 946,402 characters. Of the 1,713 scripts of 100 characters or more, 659 were exact copies of another script;
- 51 definitions ran 94 transformations, and 33 more definitions called a wrapper around the transformation;
- 94 definitions ran 273 scripts as steps, and 110 definitions set 352 variables;
- 39 definitions had scripts that make a deep copy of a value: they serialize it and parse it again;
- one inline mapping was 2,899 characters long, and one step ran five scripts in a row;
- one script assigned the result of a `forEach` to the variable that the next step iterates over. One filter used an assignment where it meant a comparison.

## How to recognise it

Search your export for:

- Variables, inputs and outputs of type Object. Count them for each definition.
- `JSON.parse(JSON.stringify(` and `JSON.parse(toJson(`.
- Activity names that start with Fix, Convert, Temp or Set.
- Run JavaScript and Set Variable steps: the count for each definition, and the length of each script.
- Scripts that appear more than once after you remove whitespace.
- Loops whose body adds to a variable.
- The custom transformation activity: inline mappings against mappings by key.
- Functions at the top of many scripts.

Group the copied scripts by what they do. Each group becomes one library function or one activity. Or the group becomes unnecessary when the data has types.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Object variables read through accessors | Typed variables, inputs and outputs |
| Set Variable that copies one field | An expression on the input that needs the field |
| Loop that adds to a list variable | One expression that returns the list |
| Deep copy by serializing and parsing | Gone; an expression on an input cannot change a variable |
| Inline mapping in an activity input | A mapping activity, with the mapping selected by name |
| Mapping script that a step gets from a registry and runs | The same mapping activity |
| Function pasted into many scripts | A function in a script library, or a host function |
| Repair step after a call | An activity that returns the correct shape |

## What the converter does

- Generated accessors such as `getOrder()` and `getVariable("Order")` convert to a read of the variable by name.
- `toJson(x)` converts to `JSON.stringify(x)` with a warning (`ELS3-BEHAVIOUR-TOJSON-STRINGIFY`). The reason: the two functions escape characters differently.
- The converter refuses an input expression that changes a value that it read from a variable (`ELS3-INPUT-CHANGES-VARIABLE`). Then do one of these:
  - Move the change into a Run JavaScript step before the input. That step takes the value through its Arguments and returns the changed value as its Result.
  - Change a local copy.
- The converter refuses a call to a custom function (`ELS3-JS-HOST-FUNCTION-MISSING`). The refusal stays if the host does not register a host function or a script library with that function. When the host registers it, the call converts to the name with its namespace.
- The converter refuses a custom transformation activity (`ELS3-ACTIVITY-UNMAPPED-TYPE`). The refusal stays until an Elsa 4 activity declares that it replaces that Elsa 3 type.
- A variable of a custom type that Elsa 4 does not know converts as a free-form value, with a note (`ELS3-VARIABLE-TYPE-UNREGISTERED`). This stays so until a host feature registers the type.
- The converter refuses a script that uses a value as a live .NET object, or that uses a .NET type. Values in an Elsa 4 script are JSON.
- Scripts, repair steps and Object variables convert without change. The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| Group the copied scripts, and name the function behind each group | Workflow engineer and the platform team |
| Supply the script library and the host functions under an agreed namespace | Platform team, with the operator |
| Make the mapping activity, and move the mappings to the place that keeps them by name | Platform team |
| List the messages that workflows exchange, and register their types | Platform team, with an architect |
| For each reusable definition: give the inputs and outputs types. Then remove copies and repair steps where workflows call it | Workflow engineer |
| Replace the loops that make a list with an expression | Workflow engineer |
| Review each remaining Run JavaScript step: logic for this workflow only, or a missing function or activity | Workflow engineer |

A sound order is:

1. Make the library and the mapping activity, so that the definitions convert.
2. Add the types, bottom-up, from the reusable definitions with the most callers.
3. Remove the repair steps last. Most of them become unnecessary with the types.
