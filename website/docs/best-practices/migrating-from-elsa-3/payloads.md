---
id: migrate-payloads
title: "Migrating from Elsa 3: large and sensitive values"
practice: payloads
---

# Migrating from Elsa 3: large and sensitive values

The Elsa 4 practice is on [Handle large or sensitive values](../payloads.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3 each variable, input and output named a storage driver. The default kept the value with the workflow instance. A Memory driver never persisted it. A custom driver kept it somewhere else, for example in blob storage. In practice almost everything stayed on the default, and teams solved size and secrecy by hand:

- a "save payload" workflow that writes a message to a vault at named points of the process, and others that read it back;
- opaque document ids produced by a compress-and-encrypt step;
- calls to blob storage with an access token appended to the address;
- a token activity whose result is kept in a variable for the next call;
- a connection description, credentials included, loaded from a registry into a variable.

The full messages travelled as workflow variables as well, so the vault did not make the instance smaller.

In one analysed setup of 220 definitions:

- about 20 definitions stored or read payloads in a vault;
- 1,679 of 1,686 variables used the default storage, 5 used a custom blob driver, and 2 used the Memory driver;
- 52 definitions held a connection description or a token in a workflow variable, so it was stored with each run;
- 25 requests to blob storage in 10 definitions carried an access token in the address;
- one call to an external service put an API key in the address;
- one definition declared a user name and a password as variables with literal defaults. Nothing used them.

## How to recognise it

Search your export for:

- `storageDriverTypeName` and `storageDriverType` with a value other than the default driver.
- Variables whose name contains token, secret, password, key, credentials or connector.
- Variable defaults that look like a credential. Treat any hit as leaked and rotate it.
- Addresses built in a script from a part that comes from configuration or a token.
- Definitions that save or read a payload, and their call sites.
- Compress, encrypt and decrypt activities.
- Variables of a file or byte type.
- Upload limits on HTTP endpoints.

For every variable on a non-default driver, ask the owner what the driver was for: keep a secret out of storage, keep bulky data out of storage, or keep the value in another store. The answer decides the Elsa 4 shape.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Token in a variable | A connection on the activity; nothing in the run |
| Connection description in a variable | A named connection |
| Secret in a Memory variable | A secret bound to the activity input that uses it |
| Bulky value in a Memory variable | An activity that fetches, uses and drops it |
| Value on a custom storage driver | A reference in the variable and store activities that read and write |
| Save-payload workflow called at several points | A store activity, used where the process needs the record |
| Access token in an address | A connection that authenticates the call |
| Full message in a variable next to the vault | The reference only |

## What the converter does

- Every storage driver becomes the default storage, so the value is stored with the run. The default driver converts without a message.
- A Memory driver converts with a warning (`ELS3-BEHAVIOUR-MEMORY-STORAGE-PERSISTED`): a value that was never persisted now is.
- Any other driver converts with a warning (`ELS3-BEHAVIOUR-CUSTOM-STORAGE-DRIVER-REPLACED`): a value that was kept elsewhere is now stored with the run. Both warnings name the member and the driver type.
- A literal Authorization value on Send HTTP Request is not carried over (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`). One computed at run time is moved into the request headers with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`).
- An endpoint that takes files with a size limit above 1 MiB keeps its limit and converts with a warning (`ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE`): uploads of that size become that much run state.
- A token or a connection description in a variable converts as a variable. The converter does not find credentials and does not move them to a secret.
- A custom token, vault or encryption activity is refused (`ELS3-ACTIVITY-UNMAPPED-TYPE`) until an Elsa 4 activity declares that it replaces it.

## Plan items

| Item | Owner |
|---|---|
| List every variable on a non-default driver and ask its owner what the driver was for | Process engineer |
| List every variable that holds a token, a key or a connection description | Process engineer |
| Rotate every credential found in a definition or kept in stored runs | Operations |
| Create connections and secrets for the systems behind those variables | .NET engineer, with operations |
| Build the store activities, and decide retention and deletion for the store | .NET engineer, with an architect |
| Replace token steps and connection variables by a connection on the activity | Process engineer |
| Replace payload workflows by the store activities and pass references | Process engineer |
| Remove full messages from variables where a reference is enough | Process engineer |
| Review upload limits on endpoints that take files | Process engineer |

A sound order is: rotate what has leaked, then connections and secrets, then the store activities, then the workflows with the largest messages.
