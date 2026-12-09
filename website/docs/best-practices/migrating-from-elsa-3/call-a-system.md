---
id: migrate-call-a-system
title: "Migrating from Elsa 3: calls to other systems"
practice: call-a-system
---

# Migrating from Elsa 3: calls to other systems

The Elsa 4 practice is on [Call another system](../call-a-system.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

Elsa 3 had no named connections, so a call was usually built from parts:

1. Look up the address and credentials of the target system in configuration or a registry.
2. Request an access token.
3. Send the HTTP request, with the token placed in a header by a script.
4. Check the status and set a result.

To avoid repeating those steps, teams wrapped them in a workflow that is usable as an activity, one per target system: a "query executor", a "plugin executor", a "stored procedure executor". Callers pass the name of the system as a constant.

In one analysed setup of 220 definitions:

- about 20 definitions were wrappers of this kind, 9 to 18 activities each;
- 47 definitions sent HTTP requests and 31 requested a token;
- one wrapper had 60 call sites, and every one passed the same system name;
- 52 definitions held a connection description or a token in a workflow variable, so it was stored with each run;
- two wrappers existed twice, once with outcomes and once without.

## How to recognise it

Search your export for:

- Definitions that are usable as an activity, contain one Send HTTP Request, and contain no decision on business data.
- Inputs with names such as connector key, URL, path or method.
- Call sites that pass the same literal into the same input every time.
- Scripts that read an address or credentials from configuration.
- Variables whose name contains token, secret, password or credentials.
- Pairs of definitions with the same name and a suffix such as "with outcomes" or "v2".

Count the call sites per wrapper. The count tells you which activity to build first.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Address and credentials looked up in the workflow | A named connection, selected on the activity |
| Token request activity and header script | Handled by the connection |
| Wrapper workflow per target system | A connector activity per business operation |
| Constant "system name" input on every call | Gone; the activity owns its connection |
| "With outcomes" twin | One activity with declared outcomes |
| Credentials in variables | A secret store; nothing in the run |

One wrapper often becomes more than one activity. A generic "query executor" with 60 call sites may hide ten business operations, each of which deserves its own name.

## What the converter does

- A wrapper workflow converts to a reusable activity. It keeps working, and it keeps its shape. Converting does not apply the practice.
- A literal Authorization value on Send HTTP Request is not carried over (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`); the converter advises a connection.
- A script that calls a configuration function is refused unless the host registers that function (`ELS3-JS-HOST-FUNCTION-MISSING`).
- A custom token activity has no counterpart unless you supply one.

## Plan items

| Item | Owner |
|---|---|
| List the target systems and create a connection for each | .NET engineer, with operations |
| Move credentials to the secret store and rotate any that were stored in definitions or runs | Operations |
| For each wrapper, list the business operations behind its call sites | Process engineer |
| Build a connector activity per operation, most-called first | .NET engineer |
| Replace the call sites; remove the wrapper when the last one is gone | Process engineer |
| Decide per remaining single call: Send HTTP Request with a connection, or an activity | Process engineer |

A sound order is: connections and secrets first, so converted workflows run; activities next, most-called first; call sites last.
