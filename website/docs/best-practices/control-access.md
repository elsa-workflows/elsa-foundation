# Control who may start, act, see and change

## Problem

A process is not open to everyone. An intermediary may submit an application and may not start a batch run. An assessor may approve a claim. Operations may see that a run failed and may not see the medical details inside it.

Most of this is decided at one place: the HTTP endpoint that starts the process. That setting is usually made last and copied from the nearest endpoint. A policy name is made up per operation, and the list of names grows with the list of endpoints. A name that was right for "read a policy overview" ends up guarding "start a cancellation run". One endpoint has authorization switched on and no policy, so every caller that can sign in gets through. After a year nobody can say who may do what.

## What you get without doing anything

- Permissions name a resource and a verb. Roles hold permissions, and a wildcard covers an area.
- A policy name that starts with `Elsa.Permission:` is checked against the caller's permissions. No policy has to be written in host code for it.
- What an external identity provider says about a caller becomes Elsa roles, through claim mapping and provisioning.
- A [standalone trigger](../glossary.md#standalone-trigger) for HTTP has source access "Authenticated caller" or "Anonymous", and an invocation grant per workflow.
- Reading runs, inspecting activities and inspecting values are separate permissions.
- Designing and publishing are separate permissions, for workflows and for decision tables.
- Credential headers of a request are removed before a workflow can read them.

What is not done for you: an **HTTP Endpoint** with **Authorize** off is open to everyone, and nobody decides for you which permissions exist and who holds them.

## Practice

**An endpoint is closed unless it is listed as public. Its policy is a business permission, named after what the caller may do to what. The business agrees the list of permissions; roles hold them; the workflow contains no access checks.**

For example, in an insurance company:

```mermaid
flowchart LR
    T[Caller's token:<br/>roles, scopes] --> M[Mapped to roles]
    M --> P[Roles hold permissions:<br/>applications:read, applications:submit]
    P --> E{Endpoint policy:<br/>applications:submit}
    E -->|Has it| W[Workflow starts]
    E -->|Has it not| D[Refused before<br/>any workflow runs]
```

| The endpoint | Authorize | Policy |
|---|---|---|
| Needs a permission | On | `Elsa.Permission:` followed by the permission, for example `Elsa.Permission:applications:submit` |
| Needs more than a permission, such as a client certificate | On | The name of the named policy, exactly as given |
| Is public and on the list of public endpoints | Off | Empty |

## Why

- **Access is decided before the workflow runs.** A caller without the permission is refused before any workflow starts. The workflow has no access path to draw, and none to forget.
- **A permission named after an operation multiplies.** One name per endpoint gives as many policies as endpoints, and nobody can tell what each admits.
- **A permission in business words can be agreed.** The process owner can read `applications:submit` and say who should hold it. Granting access is then a change of data, not of code.
- **Authorize on without a policy admits every caller that can sign in.** That is almost never what the business means.
- **A policy with Authorize off does nothing.** The endpoint looks guarded and is open.

## Rules

1. **Name a permission `resource:verb`, in business words**, for example `applications:read`, `applications:submit`, `claims:submit`, `documents:download`, `batch-jobs:start`. Not the name of the operation, the customer, the channel or the team.
2. **Keep the list short and agreed.** Endpoints that read the same kind of thing share one permission. A new endpoint picks from the list. A new permission is a decision of the process owner, not a by-product of building an endpoint.
3. **Every endpoint has Authorize on and a policy.** The only exception is a public endpoint.
4. **Public endpoints are few and listed**, each with the reason it is public.
5. **The policy says what the caller may do. It does not say to which item.** For example, "May this intermediary see this insurance policy" depends on data the endpoint does not have. That is a business decision inside the process, on named business facts about the caller. See [Use the caller's identity in the process](caller-identity.md).
6. **Roles stay outside the workflow.** No condition or script tests a role, a group or a permission.
7. **Give each caller the least it needs.** A machine caller that only reads gets a role with `read` permissions only.

## In the workflow

1. Before you draw the endpoint, find its row in the access matrix of the process. The business keeps one matrix per process. If there is no row, ask the process owner. Do not copy the setting of another endpoint.

   | Question | Example answer |
   |---|---|
   | Which permission does each endpoint need? | Submit application: `applications:submit`. Read status: `applications:read` |
   | Which business roles hold each permission? | Intermediary: both. Customer portal: both. Auditor: `applications:read` |
   | Which endpoints are public, and why? | None |
   | Who acts at each human step? | "Assess application": the Underwriting group |
   | Which steps must be done by different people? | Assessment and exception approval |
   | Who may see runs, and who may see the values in them? | Operations sees progress and failures. Underwriting sees values |
   | Who may change the process, and who may publish it? | Workflow engineers change. The process owner publishes |

2. On the **HTTP Endpoint**, in the advanced settings:
   - switch **Authorize** on;
   - set **Policy** to the permission from the matrix, written as `Elsa.Permission:` followed by the permission, for example `Elsa.Permission:applications:submit`.
3. If a policy has its own name because it needs more than a permission, use that name exactly as given.
4. For a public endpoint, leave Authorize off, leave Policy empty, and check that the endpoint is on the list of public endpoints. A policy on an endpoint with Authorize off is not applied.
5. For a workflow with standalone triggers, set **Source access** on each HTTP trigger to "Authenticated caller" unless the endpoint is public, and grant the trigger to the workflow.
6. Give the documentation or schema endpoint of an API the `read` permission of that API. Do not leave it without a policy.
7. Keep test, mock and tooling endpoints in workflows that are not deployed to production.
8. On every **Create User Task**, set the group from the matrix. See [Hand a case to a person and continue](people-in-the-process.md).
9. Do not test a role, a group or a permission in a condition or a script.
10. Before publishing, let the pipeline check the Authorize and Policy settings of every endpoint.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| The business permissions from the matrix, registered with the host | Permission | A workflow engineer asks which policy name to type, and the answer is "copy it from that other endpoint" |
| Roles that match the business roles, each holding its permissions | Permission | A role exists that matches no row of any matrix, or granting access needs a code change |
| The mapping from the identity provider to roles: claim mapping for callers that present a token, provisioning for people who sign in | Host setting | Group or scope names of the identity provider appear in workflows or policy names |
| A named policy in host code, only where a permission is not enough, such as a required client certificate | Permission | An endpoint needs a condition that no permission expresses |
| Authentication of callers on the host, before the endpoint is reached | Host setting | Workflows read the caller from a token |
| The list of public endpoints, each with its reason, kept with the pipeline checks | Agreement | Nobody can say whether an open endpoint is open on purpose |
| A pipeline check that refuses an endpoint with Authorize on and no Policy, with a Policy and Authorize off, with Authorize off and not on the public list, or with a Policy that is not registered | Check in the pipeline | A wrong setting is found only when a reviewer happens to see it |
| Separate tenants where two parties must not see each other's workflows, runs or connections | Host setting | A customer's name appears in a policy name |
| A published copy of what is in force: permissions, roles, who holds what | Report | Nobody on the business side has seen the list of permissions |

When you ask for a new permission, give the resource and the verb in business words, the endpoints that need it, the business roles that hold it, and the process owner who agreed it. See [Extending the toolbox](extending-the-toolbox.md).

## Elsa 4 capabilities used

- **[HTTP Endpoint authorization](../reference/activities/http/http-endpoint.md)**: with Authorize off the endpoint is open. With Authorize on and no policy any authenticated caller is admitted. With a policy the caller must satisfy it. A caller that fails gets 401. A policy the host cannot resolve makes the endpoint answer 500, with the policy name in the log. *Not yet run by the default host.*
- **Permission policies**: a policy name that starts with `Elsa.Permission:` is checked against the caller's permissions, with no policy written in host code.
- **Roles and permissions**: a permission names a resource and a verb. Roles hold permissions; a wildcard covers an area.
- **Claim mapping and provisioning**: what an external identity provider says about a caller becomes Elsa roles.
- **Standalone HTTP trigger**: an entry point managed apart from the workflow, with source access Authenticated or Anonymous and an invocation grant per workflow.
- **[Create User Task](../reference/activities/primitives/create-user-task.md)**: one assignee or one group.
- **Run inspection in tiers**: reading runs, inspecting activities and inspecting values are separate permissions.
- **Design and publishing as separate permissions**: for workflows and for decision tables.

## Checks

- [ ] Every endpoint not on the list of public endpoints has Authorize on.
- [ ] Every endpoint with Authorize on has a Policy.
- [ ] No endpoint has a Policy while Authorize is off.
- [ ] Every endpoint with Authorize off is on the list of public endpoints, with a reason.
- [ ] Every Policy is a permission registered with the host or a named policy registered with the host.
- [ ] Every permission is named `resource:verb` in business words.
- [ ] No permission or policy name contains an operation, a customer or an environment.
- [ ] An endpoint that starts or changes something does not share a permission with endpoints that only read.
- [ ] No test, mock or tooling endpoint is in a workflow that goes to production.
- [ ] Every user task has a group or an assignee.
- [ ] No condition or script tests a role, a group or a permission.
- [ ] The right to publish is held by fewer people than the right to change.
