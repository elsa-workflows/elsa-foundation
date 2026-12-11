# Migrating from Elsa 3: access to processes

The Elsa 4 practice is on [Control who may start, act, see and change](../control-access.md). This page helps you find the Elsa 3 shapes that it replaces and plan the change.

## Typical Elsa 3 shape

In Elsa 3, access to a process was set on its HTTP endpoint: the Authorize switch and a policy name typed into the activity. The policy itself was defined in host code. Each endpoint got its own name, often made up when the endpoint was built, and the list of names grew with the list of endpoints.

Human steps were usually outside the engine, so who may act was arranged in another system. Who may change and publish workflows was whoever had access to the designer.

In one analysed setup of 220 definitions:

- there were 94 HTTP endpoints with 33 different policy values between them;
- nearly every policy was named after an operation, in the form "operation, API, RBAC";
- 22 policies guarded one endpoint each, and one policy guarded 26 endpoints that had little in common;
- nine endpoints that start a batch run were guarded by the policy for reading a policy overview: the name had been copied and was no longer true;
- ten endpoints had Authorize on and no policy, so any caller with a valid token was admitted: eight documentation endpoints and two test endpoints, one of which took the name of a database procedure from the request;
- one endpoint had a policy filled in and Authorize off. Elsa 3 does not apply the policy then, so the endpoint was open;
- 4 endpoints had Authorize off, among them one that ran a script sent in the request;
- seven policy names contained the name of one customer, so the same definitions could not serve another;
- two policies were written as a script that returned a fixed text.

Nobody had a list of what each of the 33 policies allowed.

## How to recognise it

Search your export for:

- HTTP endpoints, with the values of Authorize and Policy. List the distinct policy names and count the endpoints per name.
- Endpoints with Authorize off. For each, find out whether that is intended.
- Endpoints with Authorize on and no policy: any signed-in caller may use them.
- Endpoints with a policy and Authorize off: they look guarded and are open.
- Policies used by one endpoint, and policies used by endpoints that have nothing in common.
- Endpoints that start or change something under a policy whose name is about reading.
- Policies written as an expression instead of a fixed text.
- Policy names that contain the name of a customer, an environment or a person.
- Test, mock and tooling endpoints in the same set as production endpoints.

Then read the host code for the definition of each policy. Write down, per policy, which callers it admits. That list is the start of the access matrix, and for most setups it is the first time it exists.

## What it becomes in Elsa 4

| Elsa 3 | Elsa 4 |
|---|---|
| A policy named after an operation | A business permission named `resource:verb`, from a short agreed list |
| Authorize and Policy on the HTTP endpoint | The same two inputs on HTTP Endpoint, with the policy written as `Elsa.Permission:` followed by the permission |
| A policy definition in host code for every name | Roles that hold permissions; host code only for the rare policy that needs more than a permission |
| Authorize on without a policy | Not accepted: every endpoint has a policy or is listed as public |
| Elsa 3 roles with Elsa 3 permission names | Elsa 4 roles; the permission names keep the same resource-and-verb shape and are mapped by a published table |
| Human steps and their access outside the engine | User tasks with an assignee or group |
| One right to use the designer | Separate rights to change, to publish, to operate triggers, to read runs and to inspect values |
| Customer names in policy names | Separate tenants per party, with the same role names in each |

Expect the number of policies to drop. In the analysed setup the 33 names came down to about a dozen permissions: one `read` permission per kind of resource, one for submitting each kind of transaction, one for downloading documents, and one for starting batch runs.

To get from the old names to permissions, make a table with one row per endpoint: path, method, what it does to what, old policy. Group the rows by "what it does to what". Each group is one permission. Do not group by old policy name.

## What the converter does

- Authorize and Policy on an HTTP endpoint are carried over unchanged, with no finding. The Elsa 4 practice keeps them on the endpoint, with the policy a business permission. The default host does not run them yet and refuses to publish an endpoint that has Authorize on or a Policy set. Until it does, clear them and use a standalone HTTP trigger with source access "Authenticated caller" and a grant. Check that the host you publish to defines each policy name.
- The converter does not create roles, policies, triggers or grants.
- It does not report an endpoint that has authorization switched off. Find those yourself, before you migrate.
- Activities are converted under their own import permissions; bringing users and roles across is a separate step from converting workflows.

## Plan items

| Item | Owner |
|---|---|
| List every endpoint with its Authorize and Policy values | Workflow engineer |
| Write down what each policy admits, from the host code | Platform team |
| Close or remove endpoints that are open by accident, before migrating | Platform team and workflow engineer |
| Fill in the access matrix per process, in business roles | Workflow engineer, with a domain expert |
| Make the endpoint table and group it into `resource:verb` permissions; have the process owner agree the list | Workflow engineer, with the process owner |
| Register the permissions; replace each old policy name on each endpoint | Platform team and workflow engineer |
| Give every endpoint that had no policy the `read` permission of its API, or list it as public | Workflow engineer |
| Put the mechanical checks on Authorize and Policy in the pipeline | Platform team |
| Create roles, map the identity provider to them, grant permissions | Platform team |
| Decide per entry point: HTTP Endpoint with a policy, or a standalone trigger with a grant | Platform team and workflow engineer |
| Decide who may publish, and who may inspect values | Process owner |
| Move test and tooling endpoints out of the production set | Workflow engineer |

A sound order is: close what is open by accident first, because that does not wait for a migration. Then the matrix, then roles and grants, then the entry points.
