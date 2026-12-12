# Migrating from Elsa 3: calls to other systems

The Elsa 4 practice is on [Call another system](../call-a-system.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

Elsa 3 had no named connections. So a workflow usually built a call from parts:

1. Find the address and the credentials of the target system in configuration or a registry.
2. Get an access token.
3. Send the HTTP request. A script puts the token in a header.
4. Check the status and set a result.

Teams did not want to repeat these steps. So they put them in a workflow that is usable as an activity, one for each target system. Examples are a "query executor", a "plugin executor" and a "stored procedure executor". Callers give the name of the system as a constant.

In one analysed setup of 220 definitions:

- about 20 definitions were wrappers of this kind, with 9 to 18 activities each;
- 47 definitions sent HTTP requests, and 31 got a token;
- one wrapper had 60 call sites, and every call site gave the same system name;
- 52 definitions kept a connection description or a token in a workflow variable, so the host stored it with each run;
- two wrappers existed twice, once with outcomes and once without outcomes.

## How to recognise it

Search your export for:

- Definitions that are usable as an activity, contain one Send HTTP Request, and contain no decision on business data.
- Inputs with names such as connector key, URL, path or method.
- Call sites that give the same literal to the same input every time.
- Scripts that read an address or credentials from configuration.
- Variables whose name contains token, secret, password or credentials.
- Pairs of definitions with the same name and a suffix such as "with outcomes" or "v2".

Count the call sites for each wrapper. The count shows which activity to build first.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Address and credentials read in the workflow | A named connection, selected on the activity |
| Token request activity and header script | The connection does this work |
| Wrapper workflow per target system | A connector activity for each business operation |
| Constant "system name" input on every call | Gone. The activity owns its connection |
| "With outcomes" twin | One activity with declared outcomes |
| Credentials in variables | A secret store. Nothing in the run |

One wrapper often becomes more than one activity. A generic "query executor" with 60 call sites can contain ten business operations. Each of these operations should have its own name.

## What the converter does

- The converter changes a wrapper workflow into a reusable activity. It continues to work, and it keeps its shape. The conversion does not apply the practice.
- The converter does not keep a literal Authorization value on Send HTTP Request (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`). It advises a connection.
- If the host does not register a configuration function, the converter refuses a script that calls it (`ELS3-JS-HOST-FUNCTION-MISSING`).
- A custom token activity has no counterpart, unless you supply one.

## Plan items

| Item | Owner |
|---|---|
| List the target systems and create a connection for each | Platform team, with the operator |
| Move credentials to the secret store. Rotate the credentials that definitions or runs stored | Operator |
| For each wrapper, list the business operations behind its call sites | Workflow engineer |
| Build a connector activity for each operation. Do the most-called first | Platform team |
| Replace the call sites. Remove the wrapper when it has no call sites | Workflow engineer |
| For each single call that remains, decide: Send HTTP Request with a connection, or an activity | Workflow engineer |

A sound order is:

1. Connections and secrets, so that converted workflows run.
2. Activities. Do the most-called first.
3. Call sites.
