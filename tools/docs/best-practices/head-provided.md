---
id: providing-capabilities
title: Providing capabilities
---

# Providing capabilities

This page is for the .NET engineers who support process engineers. Process engineers draw the business procedure. They can only do that when the technical capabilities they need are in the toolbox. This page says how to recognise that one is missing, what kinds of component you can provide, and what each page of this guide asks of you.

## When a capability is missing

Process engineers rarely ask for an activity. They build what they need from what they have. Look at their workflows for these signs:

- **A reusable activity with a technical name and no business decision in it.** It has a fixed input and output, many callers, and callers pass it the same constant every time. It is standing in for an activity.
- **The same script in several workflows.** It is standing in for a shared function.
- **A script that reads settings and takes them apart.** It is standing in for a named setting.
- **An address, a token or a password in a variable.** It is standing in for a connection.
- **A decision that reads a flag a script produced.** It is standing in for a decision table or a decision activity.
- **A block that is copied after every step.** It is standing in for something the engine or a scope should do once.

Review the workflows for these signs regularly. Each one you remove takes boxes out of every diagram that had it.

## What you can provide

| Component | Use it for | How |
|---|---|---|
| Activity | One technical capability with typed inputs, a typed result and declared outcomes | A class based on `Activity<TResult>`, with attributes for its inputs and outcomes. Activities in a loaded assembly are discovered and appear in the toolbox |
| Connector activity | An activity that calls another system | The connector template (`dotnet new elsa-connector`), based on `ConnectorActivity<TResult>`. It declares its connection and comes with a test harness |
| Connection | The address and credentials of a system, by name | A named connection in the host, with its credentials in a secret store |
| Host function | A named value or a small pure function for expressions, such as a setting | A host function declaration with a namespace prefix. It takes and returns plain data |
| Script library | Shared functions that process engineers call from expressions | A file of functions registered under a namespace in the host's settings |
| Pick list on an input | A fixed set of valid values, such as product codes or connection names | Options on the activity input, or an option provider when the list comes from data |
| Decision activity | A decision that a table cannot hold | An activity whose outcomes are the business answers |
| Undo activity | The reverse of an activity that writes | A second activity, designed together with the first |

## Rules for every activity you build

1. **Name it after what the business gets.** "Get policy", not "Run query".
2. **Take business values as inputs.** No address, no credential, no name of a system. Put the common inputs in the essential tier and the rest in the optional tiers.
3. **Declare the answers the business acts on as outcomes.** Translate codes into names inside the activity.
4. **Report a failure as a fault** with a stable code, a category and a clear message. Do not return a success flag and do not throw.
5. **Return a typed result** with the fields the process uses.
6. **Make a repeat harmless.** Use the operation key the engine gives the activity, so that a step that runs again after a crash does not write twice.
7. **Ship tests with it.** A process engineer cannot debug your activity.

## What each page asks of you

The tables below are taken from the pages of this guide. Each links to the page that explains why.

