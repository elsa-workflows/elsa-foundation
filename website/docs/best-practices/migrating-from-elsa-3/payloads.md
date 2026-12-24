# Migrating from Elsa 3: large and sensitive values

The Elsa 4 practice is on [Keep large and sensitive values safe](../payloads.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3, each variable, input and output named a storage driver. The default driver kept the value with the workflow instance. A Memory driver never persisted the value. A custom driver kept it in another place, for example in blob storage. In practice, almost all values stayed on the default driver. Teams solved size and secrecy by hand:

- a "save payload" workflow that writes a message to a vault at named points of the workflow, and other workflows that read it back;
- opaque document ids that a compress-and-encrypt step makes;
- calls to blob storage with an access token at the end of the address;
- a token activity whose result a variable keeps for the next call;
- a connection description, credentials included, that a step loads from a registry into a variable.

The workflow variables also kept the full messages. So the vault did not make the instance smaller.

In one analysed setup of 220 definitions:

- about 20 definitions stored or read payloads in a vault;
- 1,679 of 1,686 variables used the default storage, 5 used a custom blob driver, and 2 used the Memory driver;
- 52 definitions kept a connection description or a token in a workflow variable. So the host stored it with each run;
- 25 requests to blob storage in 10 definitions had an access token in the address;
- one call to an external service put an API key in the address;
- one definition declared a user name and a password as variables with literal defaults. No step used them.

## How to recognise it

Search your export for:

- `storageDriverTypeName` and `storageDriverType` with a value other than the default driver.
- Variables whose name contains token, secret, password, key, credentials or connector.
- Variable defaults that look like a credential. Treat each hit as leaked, and rotate it.
- Addresses that a script makes from a part that comes from configuration or a token.
- Definitions that save or read a payload, and the steps that call them.
- Compress, encrypt and decrypt activities.
- Variables of a file or byte type.
- Upload limits on HTTP endpoints.

For each variable on a driver that is not the default, ask the owner about the purpose of the driver. The possible purposes are: keep a secret out of storage, keep bulky data out of storage, or keep the value in another store. The answer decides the Elsa 4 shape.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| Token in a variable | A connection on the activity; nothing in the run |
| Connection description in a variable | A named connection |
| Secret in a Memory variable | A secret bound to the activity input that uses it |
| Bulky value in a Memory variable | An activity that gets the value, uses it and drops it |
| Value on a custom storage driver | A reference in the variable, and store activities that read and write |
| Save-payload workflow called at several points | A store activity, used where the workflow needs the record |
| Access token in an address | A connection that authenticates the call |
| Full message in a variable next to the vault | The reference only |

## What the converter does

- Each storage driver becomes the default storage, so the host stores the value with the run. The default driver converts without a message.
- A Memory driver converts with a warning (`ELS3-BEHAVIOUR-MEMORY-STORAGE-PERSISTED`). Elsa 3 never persisted that value, and Elsa 4 now persists it.
- All other drivers convert with a warning (`ELS3-BEHAVIOUR-CUSTOM-STORAGE-DRIVER-REPLACED`). Elsa 3 kept that value in another place, and Elsa 4 now stores it with the run. Both warnings name the member and the driver type.
- The converter does not copy a literal Authorization value on Send HTTP Request (`ELS3-ACTIVITY-HTTP-AUTHORIZATION-LITERAL`). The converter moves a value computed at run time into the request headers, with the advice to use a connection (`ELS3-BEHAVIOUR-HTTP-AUTHORIZATION-CONNECTION`).
- An endpoint that takes files can have a size limit above 1 MiB. Then the endpoint keeps its limit and converts with a warning (`ELS3-BEHAVIOUR-UPLOAD-ABOVE-INLINE`). The run state grows by the size of each such upload.
- A token or a connection description in a variable converts as a variable. The converter does not find credentials and does not move them to a secret.
- The converter refuses a custom token, vault or encryption activity (`ELS3-ACTIVITY-UNMAPPED-TYPE`). The refusal stays until an Elsa 4 activity declares that it replaces that activity.

## Plan items

| Item | Owner |
|---|---|
| List each variable on a driver that is not the default, and ask its owner about the purpose of the driver | Workflow engineer |
| List each variable that keeps a token, a key or a connection description | Workflow engineer |
| Rotate each credential that is in a definition or in stored runs | Operator |
| Make connections and secrets for the systems behind those variables | Platform team, with the operator |
| Make the store activities, and decide retention and deletion for the store | Platform team, with an architect |
| Replace token steps and connection variables with a connection on the activity | Workflow engineer |
| Replace payload workflows with the store activities, and give references | Workflow engineer |
| Remove full messages from variables where a reference is enough | Workflow engineer |
| Review the upload limits on endpoints that take files | Workflow engineer |

A sound order is:

1. Rotate the leaked credentials.
2. Make the connections and secrets.
3. Make the store activities.
4. Change the workflows with the largest messages.
