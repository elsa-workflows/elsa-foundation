# Migrating from Elsa 3: access to processes

The Elsa 4 practice is on [Control who may start, act, see and change](../control-access.md). This page helps you find the Elsa 3 shapes that it replaces. It also helps you plan the change.

## Typical Elsa 3 shape

In Elsa 3, the HTTP endpoint of a workflow set the access to it: the Authorize switch and a policy name typed into the activity. Host code defined the policy itself. Each endpoint got its own name, often a new name when a team built the endpoint. So the list of names became as long as the list of endpoints.

Human steps were usually outside the engine, so another system controlled who may act. Everyone with access to the designer could change and publish workflows.

In one analysed setup of 220 definitions:

- there were 94 HTTP endpoints with 33 different policy values;
- nearly every policy had the name of an operation, in the form "operation, API, RBAC";
- 22 policies each protected one endpoint. One policy protected 26 endpoints that had little in common;
- the policy for reading a policy overview protected nine endpoints that start a batch run. Somebody had copied the name, and it was no longer true;
- ten endpoints had Authorize on and no policy, so the host admitted any caller with a valid token. Eight were documentation endpoints and two were test endpoints. One of the test endpoints took the name of a database procedure from the request;
- one endpoint had a policy and Authorize off. Elsa 3 does not apply the policy then, so the endpoint was open;
- 4 endpoints had Authorize off. One of them ran a script from the request;
- seven policy names contained the name of one customer. So the same definitions could not serve another customer;
- two policies were scripts that returned a fixed text.

Nobody had a list of what each of the 33 policies allowed.

## How to recognise it

Search your export for:

- HTTP endpoints, with the values of Authorize and Policy. List the distinct policy names and count the endpoints for each name.
- Endpoints with Authorize off. For each, check whether somebody intended this.
- Endpoints with Authorize on and no policy: any signed-in caller may use them.
- Endpoints with a policy and Authorize off: they look protected, but they are open.
- Policies that one endpoint uses, and policies that endpoints with nothing in common use.
- Endpoints that start or change something under a policy whose name is about reading.
- Policies written as an expression instead of a fixed text.
- Policy names that contain the name of a customer, an environment or a person.
- Test, mock and tool endpoints in the same set as production endpoints.

Then read the host code for the definition of each policy. For each policy, write down which callers it admits. That list is the start of the access matrix. For most setups, this is the first time that the matrix exists.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| A policy named after an operation | A business permission named `resource:verb`, from a short agreed list |
| Authorize and Policy on the HTTP endpoint | The same two inputs on HTTP Endpoint, with the policy written as `Elsa.Permission:` followed by the permission |
| A policy definition in host code for every name | Roles that hold permissions. Host code only for the rare policy that needs more than a permission |
| Authorize on without a policy | Not accepted. Every endpoint has a policy or is on the list of public endpoints |
| Elsa 3 roles with Elsa 3 permission names | Elsa 4 roles. The permission names keep the same resource-and-verb shape, and a documented table maps them |
| Human steps and their access outside the engine | User tasks with an assignee or group |
| One right to use the designer | Separate rights to change, to publish, to operate triggers, to read runs and to inspect values |
| Customer names in policy names | Separate tenants for each party, with the same role names in each |

Expect fewer policies. In the analysed setup, the 33 names became about a dozen permissions:

- one `read` permission for each kind of resource;
- one permission to submit each kind of transaction;
- one permission to download documents;
- one permission to start batch runs.

To change the old names into permissions, make a table with one row for each endpoint: path, method, what it does to what, old policy. Group the rows by "what it does to what". Each group is one permission. Do not group by old policy name.

## What the converter does

- The converter keeps Authorize and Policy on an HTTP endpoint with no change and with no finding. The Elsa 4 practice keeps them on the endpoint, with a business permission as the policy. The default host does not run them yet. It refuses to publish an endpoint that has Authorize on or a Policy set. Until the default host runs them, clear them. Then use a standalone HTTP trigger with source access "Authenticated caller" and a grant. Check that the host that you publish to defines each policy name.
- The converter does not create roles, policies, triggers or grants.
- The converter does not report an endpoint that has authorization switched off. Find those endpoints yourself, before you migrate.
- The converter changes activities under their own import permissions. The move of users and roles is a step separate from the conversion of workflows.

## Plan items

| Item | Owner |
|---|---|
| List every endpoint with its Authorize and Policy values | Workflow engineer |
| From the host code, write down what each policy admits | Platform team |
| Before the migration, close or remove endpoints that are open by accident | Platform team and workflow engineer |
| Complete the access matrix for each process, in business roles | Workflow engineer, with a domain expert |
| Make the endpoint table and group it into `resource:verb` permissions. Get the agreement of the process owner on the list | Workflow engineer, with the process owner |
| Register the permissions. Replace each old policy name on each endpoint | Platform team and workflow engineer |
| Give every endpoint that had no policy the `read` permission of its API, or put it on the list of public endpoints | Workflow engineer |
| Put the mechanical checks on Authorize and Policy in the pipeline | Platform team |
| Create roles, map the identity provider to them, grant permissions | Platform team |
| For each entry point, decide: HTTP Endpoint with a policy, or a standalone trigger with a grant | Platform team and workflow engineer |
| Decide who may publish, and who may inspect values | Process owner |
| Move test and tool endpoints out of the production set | Workflow engineer |

A sound order is:

1. Close what is open by accident, because this work does not wait for a migration.
2. The access matrix.
3. Roles and grants.
4. The entry points.
