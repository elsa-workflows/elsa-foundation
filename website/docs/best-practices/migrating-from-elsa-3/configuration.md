# Migrating from Elsa 3: configuration, constants and feature flags

The Elsa 4 practice is on [Use configuration, constants and feature flags](../configuration.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

If the host allowed it, Elsa 3 scripts could read host configuration with `getConfiguration`. The function returned a configuration section. So every script that needed one value split the section and went down to its field. Configuration was in four places:

1. Workflow variables with default values: schema keys, connector keys, product codes.
2. One large settings section, which a script parsed at every use.
3. A registry of definitions (schemas, mappings, connection descriptions). A custom activity got them by key.
4. Literal ids in the diagram: a workflow to dispatch to, a tenant, a party.

Feature flags were fields of the settings section. The condition of a decision read them.

In one analysed setup of 220 definitions:

- 106 definitions read configuration;
- 155 scripts called the configuration function, 172 times in total. The scripts read only two section names;
- 136 of those scripts read one settings section. 77 parsed it as JSON and 59 did not;
- the lines that find an entry by key appeared 52 times, in 38 scripts. Every one of them contained the same literal version number;
- 141 activities got a registry definition by key;
- 249 variables in 107 definitions had a constant as default;
- a workflow read one flag for a four-eyes check. A `return true` on the next line made the flag dead;
- one scheduled job read its schedule under the key of another job. One job read its schedule under a key with a different letter case from the key that it used to start the job;
- the diagrams spelled one product code in three ways;
- one scheduled trigger dispatched to a workflow with "Test" in its name, by a literal id.

## How to recognise it

Search your export for:

- `getConfiguration(` and `getConfig(`. List the section names and the paths that scripts read from each.
- `JSON.parse(` directly around such a call.
- `.find(` on a list from configuration. Count the distinct look-ups.
- Variables with a default that is not empty. Sort them into: key of a schema or mapping, key of a system, code of a product, id, and real constant.
- Literal ids in dispatch activities.
- Conditions that read a flag. List the flags and what each flag switches.
- Cron expressions that come from a script.
- The custom registry look-up activity, by the kind of definition that it gets.

The list of paths that scripts read from the settings section is the list of settings functions to supply. The list of flags is a list of decisions.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| `getConfiguration` and parsing in each script | A named settings function that the host registers, or a workflow input |
| Find-by-key lines in many scripts | One function, or gone when the activity owns the look-up |
| Variable default with a schema or mapping key | A name selected from a pick list on the activity |
| Variable default with a connector key | A connection selected on the activity |
| Variable default with a product code | A pick list, or data in a decision table |
| Literal id of a workflow | A workflow selected in Dispatch Workflow |
| Flag read in a condition | A decision table or decision activity with a named question |
| Schedule read from configuration by a script | The schedule on a standalone trigger |
| Registry definition read by key | The activity that uses it selects it by name |

## What the converter does

- The converter refuses a script that calls `getConfig` or `getConfiguration` (`ELS3-JS-HOST-FUNCTION-MISSING`). If the host registers a function with the same name under a namespace, the converter changes the call to that function. The refusal names the function, never a value.
- The converter acts the same way on every other custom function. A function can come from a script file that the Elsa 3 host loaded into every script. Then you can supply that function as a script library. The converter then changes the call to the namespace and the function name.
- Variable defaults convert with the variable. If the converter cannot change a default to the type of the variable, it refuses it (`ELS3-ACTIVITY-VARIABLE-VALUE-UNCONVERTIBLE`).
- The converter refuses a custom registry look-up (`ELS3-ACTIVITY-UNMAPPED-TYPE`), until an Elsa 4 activity declares that it replaces it.
- An expression can select the workflow of a dispatch. Then the converter changes the dispatch and gives a warning: the host checks nothing about the target at publication (`ELS3-BEHAVIOUR-DISPATCH-TARGET-COMPUTED`).
- If you register the old function under a namespace, the definitions convert. But the parsing stays in every script. The conversion does not apply the practice.

## Plan items

| Item | Owner |
|---|---|
| List every path that scripts read from configuration, and every flag | Workflow engineer |
| Agree the namespace and the names of the settings functions | Platform team and workflow engineer, with the operator |
| Register the old configuration function under the namespace, as a bridge for the conversion | Platform team |
| Supply the named settings functions. Share their list | Platform team |
| Sort the variable defaults. Supply pick lists and connections for the keys | Platform team |
| For each flag: decide whether it is still necessary, and model it as a decision | Workflow engineer, with a domain expert |
| Replace parsing scripts with calls to the named functions | Workflow engineer |
| Move schedules to triggers. Remove literal ids | Workflow engineer, with the operator |
| When no script calls the bridge function, remove it | Platform team |

A sound order is:

1. The bridge, so that definitions convert.
2. The named functions and pick lists.
3. The scripts. Do first the look-up with the most copies.
