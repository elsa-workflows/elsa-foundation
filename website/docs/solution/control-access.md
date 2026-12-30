# Control who may start, act, see and change

## Problem

A process is not open to everyone. For example, an intermediary may submit an application but may not start a batch run. An assessor may approve a claim. An operator may see that a run failed but may not see the medical details inside it.

One place decides most of this: the HTTP endpoint that starts the process. The workflow engineer usually sets it last and copies it from the nearest endpoint. Each operation gets a new policy name, and the list of names grows with the list of endpoints. A name that was correct for "read a policy overview" later guards "start a cancellation run". One endpoint has authorization on and no policy, so every caller that can sign in gets through. After a year, nobody can say who may do what.

## What Elsa 4 does for you

- Permissions name a resource and a verb. Roles hold permissions, and a wildcard covers an area.
- The host checks a policy name that starts with `Elsa.Permission:` against the permissions of the caller. The platform team does not write a policy in host code for it.
- What an external identity provider says about a caller becomes Elsa roles, through claim mapping and provisioning.
- A [standalone trigger](../glossary.md#standalone-trigger) for HTTP has **Source access** "Authenticated caller", the default, or "Public endpoint", and an invocation grant per workflow.
- To read runs, to inspect activities and to inspect values are separate permissions.
- To design and to publish are separate permissions, for workflows and for decision tables.
- The host removes the credential headers of a request before a workflow can read them.

What Elsa does not do for you: an **HTTP Endpoint** is open until you turn on **Authorize** or set a **Policy**. A standalone HTTP trigger with **Source access** "Authenticated caller" admits only signed-in callers. And nobody decides for you which permissions exist and who holds them.

## Practice

**Keep every endpoint closed, except the endpoints on the list of public endpoints. The policy of an endpoint is a business permission, named after what the caller may do to what. The business agrees the list of permissions. Roles hold them. The workflow contains no access checks.**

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

- **The host decides access before the workflow runs.** The host refuses a caller without the permission before any workflow starts. The workflow has no access path to draw, and none to forget.
- **A permission named after an operation multiplies.** One name per endpoint gives as many policies as endpoints. Nobody can tell what each policy admits.
- **The business can agree a permission in business words.** The process owner can read `applications:submit` and say who must hold it. Then a grant of access is a change of data, not of code.
- **Authorize on without a policy admits every caller that can sign in.** That is almost never what the business means.
- **A policy with Authorize off still protects the endpoint, but it confuses the reader.** The host applies the policy. The reviewer sees Authorize off and cannot tell what the author meant. Set both.

## Rules

1. **Name a permission `resource:verb`, in business words**, for example `applications:read`, `applications:submit`, `claims:submit`, `documents:download`, `batch-jobs:start`. Not the name of the operation, the customer, the channel or the team.
2. **Keep the list short and agreed.** Endpoints that read the same kind of thing share one permission. A new endpoint uses a permission from the list. A new permission is a decision of the process owner, not a by-product of a new endpoint.
3. **Every endpoint has Authorize on and a policy.** The only exception is a public endpoint.
4. **Public endpoints are few and on a list**, each with the reason it is public.
5. **The policy says what the caller may do. It does not say to which item.** For example, "May this intermediary see this insurance policy" depends on data that the endpoint does not have. That is a business decision inside the process, on named business facts about the caller. See [Use the caller's identity in the process](caller-identity.md).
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
   | Which steps must different people do? | Assessment and exception approval |
   | Who may see runs, and who may see the values in them? | The operator sees progress and failures. Underwriting sees values |
   | Who may change the process, and who may publish it? | Workflow engineers change. The process owner publishes |

2. On the **HTTP Endpoint**, in the advanced settings:
   - switch **Authorize** on;
   - set **Policy** to the permission from the matrix, written as `Elsa.Permission:` followed by the permission, for example `Elsa.Permission:applications:submit`.
3. If a policy has its own name because it needs more than a permission, use that name exactly as given.
4. For a public endpoint, leave Authorize off. Leave Policy empty. Check that the endpoint is on the list of public endpoints.
5. For a workflow with standalone triggers, set **Source access** on each HTTP trigger to "Authenticated caller". The only exception is a public endpoint. Grant the trigger to the workflow.
6. Give the documentation or schema endpoint of an API the `read` permission of that API. Do not leave it without a policy.
7. Keep test, mock and tool endpoints in workflows that you do not publish to production.
8. On every **Create User Task**, set the group from the matrix. See [Give work to people](../best-practices/give-work-to-people.md).
9. Do not test a role, a group or a permission in a condition or a script.
10. Before you publish, let the pipeline check the Authorize and Policy settings of every endpoint.

## Building blocks

| Building block | Kind | You need it when |
|---|---|---|
| The business permissions from the matrix, registered with the host | Permission | A workflow engineer asks which policy name to type, and the answer is "copy it from that other endpoint" |
| Roles that match the business roles, each with its permissions | Permission | A role exists that matches no row of any matrix, or a grant of access needs a change of code |
| The mapping from the identity provider to roles: claim mapping for callers that present a token, provisioning for people who sign in | Host setting | Group or scope names of the identity provider appear in workflows or policy names |
| A named policy in host code, only where a permission is not enough, such as a client certificate that the endpoint needs | Permission | An endpoint needs a condition that no permission expresses |
| Authentication of callers on the host, before the request reaches the endpoint | Host setting | Workflows read the caller from a token |
| The list of public endpoints, each with its reason, kept with the pipeline checks | Agreement | Nobody can say whether an open endpoint is open on purpose |
| A pipeline check that refuses a wrong setting of Authorize and Policy. It refuses Authorize on and no Policy, and a Policy with Authorize off. It also refuses Authorize off on an endpoint that is not on the public list | Check in the pipeline | Only a reviewer who sees a wrong setting by chance finds it |
| Separate tenants where two parties must not see the workflows, runs or connections of the other party | Host setting | The name of a customer appears in a policy name |
| A published copy of what is in force: permissions, roles, who holds what | Report | Nobody on the business side has seen the list of permissions |

If you ask for a new permission, give these facts:

- the resource and the verb in business words;
- the endpoints that need it;
- the business roles that hold it;
- the process owner who agreed it.

See [Catalogue of building blocks](../best-practices/building-blocks.md).

## Elsa 4 capabilities used

- **[HTTP Endpoint authorization](../reference/activities/http/http-endpoint.md)**: with Authorize off and no policy, the endpoint is open. With Authorize on and no policy, the endpoint admits any signed-in caller who meets the default policy of the host. With a policy, the caller must be signed in and satisfy it, also when Authorize is off. A caller who is not signed in gets 401. A signed-in caller who may not call the endpoint gets 403. The host refuses to publish a workflow with a policy that it does not have. See [Protect HTTP endpoints](../essentials/protect-http-endpoints.md).
- **Permission policies**: the host checks a policy name that starts with `Elsa.Permission:` against the permissions of the caller, with no policy in host code. A workflow uses it on the Policy of an HTTP Endpoint.
- **Roles and permissions**: a permission names a resource and a verb. Roles hold permissions. A wildcard covers an area.
- **Claim mapping and provisioning**: what an external identity provider says about a caller becomes Elsa roles.
- **Standalone HTTP trigger**: a trigger that you manage apart from the workflow. Its **Source access** is "Authenticated caller", the default, or "Public endpoint". Each workflow has its own invocation grant.
- **[Create User Task](../reference/activities/user-tasks/create-user-task.md)**: one assignee or one group.
- **Run inspection in tiers**: the permissions to read runs, to inspect activities and to inspect values are separate.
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
- [ ] No test, mock or tool endpoint is in a workflow that goes to production.
- [ ] Every user task has a group or an assignee.
- [ ] No condition or script tests a role, a group or a permission.
- [ ] Fewer people hold the right to publish than the right to change.
