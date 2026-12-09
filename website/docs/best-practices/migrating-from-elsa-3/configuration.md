---
id: migrate-configuration
title: "Migrating from Elsa 3: configuration, constants and feature flags"
practice: configuration
---

# Migrating from Elsa 3: configuration, constants and feature flags

The Elsa 4 practice is on [Use configuration, constants and feature flags](../configuration.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 scripts could read host configuration with `getConfiguration` when the host allowed it. The function returned a configuration section, so every script that needed one value took the section apart and walked to its field. Four places held configuration:

1. Workflow variables with default values: schema keys, connector keys, product codes.
2. One large settings section, parsed in a script at every use.
3. A registry of definitions (schemas, mappings, connection descriptions) fetched by key with a custom activity.
4. Literal ids in the diagram: a workflow to dispatch to, a tenant, a party.

Feature flags were fields of the settings section, read in the condition of a decision.

In one analysed setup of 220 definitions:

- 106 definitions read configuration;
- 155 scripts called the configuration function, 172 times in all, and only two section names were ever read;
- 136 of those scripts read one settings section. 77 parsed it as JSON and 59 did not;
- the lines that find an entry by key occurred 52 times, in 38 scripts, and every one held the same literal version number;
- 141 activities fetched a registry definition by key;
- 249 variables in 107 definitions had a constant as default;
- one flag for a four-eyes check was read, and a `return true` on the next line made it dead;
- one scheduled job read its schedule under the key of another job, and one under a key that differed in letter case from the key it started the job with;
- one product code was spelled three ways across diagrams;
- one scheduled trigger dispatched to a workflow with "Test" in its name, by a literal id.

## How to recognise it

Search your export for:

- `getConfiguration(` and `getConfig(`. List the section names and the paths read from each.
- `JSON.parse(` directly around such a call.
- `.find(` on a list from configuration. Count the distinct look-ups.
- Variables with a non-empty default. Sort them into: key of a schema or mapping, key of a system, code of a product, id, and real constant.
- Literal ids in dispatch activities.
- Conditions that read a flag. List the flags and what each switches.
- Cron expressions that come from a script.
- The custom registry look-up activity, by kind of definition fetched.

The list of paths read from the settings section is the list of settings functions to provide. The list of flags is a list of decisions.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| `getConfiguration` and parsing in each script | A named settings function registered by the host, or a workflow input |
| Find-by-key lines in many scripts | One function, or gone when the activity owns the look-up |
| Variable default with a schema or mapping key | A name selected from a pick list on the activity |
| Variable default with a connector key | A connection selected on the activity |
| Variable default with a product code | A pick list, or data in a decision table |
| Literal id of a workflow | A workflow selected in Dispatch Workflow |
| Flag read in a condition | A decision table or decision activity with a named question |
| Schedule read from configuration by a script | The schedule on a standalone trigger |
| Registry definition fetched by key | The activity that uses it selects it by name |

## What the converter does

- A script that calls `getConfig` or `getConfiguration` is refused (`ELS3-JS-HOST-FUNCTION-MISSING`). When the host registers a function of the same name under a namespace, the call converts to that function. The refusal names the function, never a value.
- Any other custom function is treated the same way. A function that came from a script file the Elsa 3 host loaded into every script can be supplied as a script library; the call then converts to the namespace and the function name.
- Variable defaults convert with the variable. A default that cannot be converted to the variable's type is refused (`ELS3-ACTIVITY-VARIABLE-VALUE-UNCONVERTIBLE`).
- A custom registry look-up is refused (`ELS3-ACTIVITY-UNMAPPED-TYPE`) until an Elsa 4 activity declares that it replaces it.
- A dispatch whose workflow is chosen by an expression converts with a warning that nothing about the target is checked at publication (`ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`).
- Registering the old function under a namespace makes the definitions convert. It keeps the parsing in every script. Converting does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List every path read from configuration and every flag | Process engineer |
| Agree the namespace and the names of the settings functions | .NET engineer and process engineer, with operations |
| Register the old configuration function under the namespace, as a bridge for conversion | .NET engineer |
| Provide the named settings functions and publish their list | .NET engineer |
| Sort the variable defaults and provide pick lists and connections for the keys | .NET engineer |
| Per flag: decide whether it is still needed, and model it as a decision | Process engineer, with a domain expert |
| Replace parsing scripts by calls to the named functions | Process engineer |
| Move schedules to triggers and remove literal ids | Process engineer, with operations |
| Remove the bridge function when no script calls it | .NET engineer |

A sound order is: the bridge first, so that definitions convert; then the named functions and pick lists; then the scripts, most-copied look-up first.
