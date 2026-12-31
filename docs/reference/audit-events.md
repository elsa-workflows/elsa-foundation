# Audit events

Elsa writes an audit event for each sign-in, each change to an identity, sign-in connection or session, and each time
someone is shown workflow values, retries a failed activity or intervenes in paced calls. An event says who did what, to
which target, when and with which outcome. It never holds the value, a password, a token or another credential.

## Where they go

Audit events are ordinary log entries of the category `Elsa.Audit`, level `Information`. Each part is an attribute of its
own, so every logging provider of the host can export and filter them. To send JSON to the console and keep the rest of
the log to warnings:

```bash
Logging__Console__FormatterName=json
Logging__LogLevel__Default=Warning
Logging__LogLevel__Elsa.Audit=Information
```

Without the last line, a default level above `Information` turns the audit events off.

To send them somewhere else as well, register an `IAuditEventSink`. The request waits for it, so a slow destination needs
a queue. When a sink fails, the host logs a warning and the sign-in or the read goes on. Reading a recorded value also
writes an audit record in the engine's database, and that read is refused when the record can't be written.

## Attributes

| Attribute | Meaning |
|---|---|
| `AuditEventId` | Unique id of the event. |
| `Timestamp` | When it happened, in UTC. |
| `AuditCategory` | `Authentication`, `IdentityChange`, `CredentialLifecycle`, `DataAccess` or `WorkflowOperation`. |
| `Action` | What was done, see below. |
| `Outcome` | `Success`, `Denied` or `Failure`. |
| `Actor` | Id of the user who did it. `anonymous` before a sign-in succeeds, `unidentified` when a later request has no subject. For a caller with a token of another identity provider, data access and workflow operation events hold the subject of that token and identity events hold `external`. |
| `Target` | Id of the user, run, connection or call, or the name of a paced endpoint. `unknown` when a password sign-in names no existing user. |
| `TenantId` | The tenant. |
| `Result`, `Provider`, `SessionId` | On identity events, where they apply: the reason, the sign-in provider and the session. |
| `SessionRoles` | On `signin.complete`: ids of the roles that the identity provider brought for this session. |
| `ActivityExecutionId`, `EvidenceId`, `WorkflowExecutionIds`, `RequestId` | On data access and workflow operation events, where they apply. |
| `WorkflowExecutionId`, `Endpoint` | On `paced-calls` events, where they apply. |
| `OperationId` | On `workflow-run.retry-activity`: the id that the caller gave the retry. |

Users appear by id, because a name can change and people type passwords in the name field. Look the id up in the identity
store. A name that no user has is left out for the same reason.

## Actions

| Action | When |
|---|---|
| `signin.complete` | Any sign-in ended, with a password or an external provider. `Result` gives the reason, such as `signed-in`, `wrong-password`, `unknown-user`, `locked-out` or `user-disabled`. When the host could not finish the sign-in, the outcome is `Failure`. The caller only learns that the sign-in failed. |
| `signin.start`, `signin.admit` | An external sign-in was refused before it began, or its user was admitted. |
| `workflow-values.run` | The values of a run were shown: variables, inputs, outputs, correlation id, instance name or failure messages. |
| `workflow-values.step` | The details of a step were shown to someone who may see values. |
| `workflow-values.payload` | A recorded value was read (`Success`) or refused (`Denied`). |
| `workflow-values.list` | A page of runs showed correlation ids or instance names. One event names all those runs in `WorkflowExecutionIds`. |
| `workflow-run.retry-activity` | The host took someone's request to retry a failed activity. A request that is sent again writes no second event. The run can still turn it down, for example when somebody else retried the activity first; its details show the retry that ran. The reason they gave is free text, so the event leaves it out. The details of the new attempt show the reason to someone who may see values. |
| `paced-calls.pause`, `paced-calls.resume` | Someone held or released the calls to an external endpoint. |
| `paced-calls.retry`, `paced-calls.reject` | Someone made a waiting call due now, or ended it. The reason they gave goes to the workflow and is not in the event. For all four, `Failure` means that the database failed, so the change may or may not have been made. |

`preview.*`, `connection.*`, `link.*` and `session.*` cover the administration of external sign-in. A reader who gets only
the structure of a run, with every value redacted, causes no data access event.

## Roles for people who look into runs

| Role | Permissions |
|---|---|
| Investigator | `api-capabilities:read`, `workflows/runtime:read`, `workflows/activity-executions:inspect` |
| Data investigator | Investigator, `workflows/activity-executions:inspect-values`, `workflows/activity-executions:resolve-value-payloads` |
| Operator | Investigator, `workflows/runtime:manage` |

Put them in the [settings of the host](identity-configuration.md#roles-in-the-settings).

- An investigator sees structure, status, incidents and history. Values, correlation ids, instance names and failure
  messages are redacted. An operator sees the same and can also cancel, recover and delete runs, and erase
  recorded values without seeing them. Of those actions, only the retry of a failed activity writes an audit event.
- Studio needs `api-capabilities:read` to find out what the server offers. Without it, Studio shows no screens.
- None of these roles can author or publish workflows.
- Without `workflows/design:read`, Studio shows a workflow's id instead of its name. That permission shows the names, and
  also every definition with the literal values in it.

## What this does not cover

- A workflow can write values to the log or the console itself, for example with Write Line. Those lines hold the value,
  and whoever can read the host's log can read them. The log and diagnostics screens in Studio have their own permissions.
- A sign-in is an event, and each request after it is not. A request that is refused because its credentials are missing or
  invalid gets a `401` and no event. Take those from the access log in front of the host.
- User tasks show the data of their form to the people who handle them, under the user task permissions. Audit events do not
  cover that.
