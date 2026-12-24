# Feature Specification: An honest refusal when a run is not admitted to the host's connections

**Feature Branch**: `claude/testrun-connection-feedback-e730c4`

**Created**: 2026-12-11

**Status**: Implemented

**Input**: #6396 (merged as #6861) lets the default kernel host run installed .NET activities with a connection input
(`[ActivityConnection]` on a `ConnectionReference` property). A host applies its connections only to runs of its own
tenant: for a run of any other tenant it closes the run scope's `WorkflowConnectionAdmission`, and the connection is
refused. The owner reviewed the feedback an author gets for that refusal and found it weak, and approved fixing the
feedback while keeping the behaviour.

## Problem

Example. A workflow has two steps that use the connection `crm`: Read Customer, an installed activity whose `connection`
input is bound to `crm`, and Send Mail, a connector that applies `crm` itself. A run of another tenant reaches them.

Today:

1. **One path reads like a broken connection.** Send Mail's applicator throws `ConnectionUnavailableException` with
   `ConnectionUnavailable`. A missing connection or a missing secret raises the same code. The kernel then records it as
   a generic `exception` fault whose message starts with the exception's type name.
2. **The two paths disagree.** Read Customer faults with `hosted.connection-unavailable` and a different message.
3. **"Unavailable" is the wrong frame.** The refusal is not about `crm`. This run just is not admitted to it.

## Behaviour that stays

A run whose admission is closed still gets no connection, whether its activity binds a connection input or builds the
reference itself. Which runs are admitted is not decided here (a Test Run is decided separately).

## Requirements

- **FR-001 One code.** Both refusals carry one dedicated fault code, `ConnectionNotAdmitted`:
  - a bound connection input of an installed activity, refused before the activity runs;
  - a connection applicator that refuses because the run's connection admission is closed.
  Workflows Runtime Core owns the value (`WorkflowConnectionAdmission.NotAdmittedCode`), because the kernel host cannot
  reference Connections; `ConnectionFaultCodes.NotAdmitted` names it for the Connections module.
- **FR-002 One honest message.** Both paths use one message builder
  (`WorkflowConnectionAdmission.NotAdmittedMessage(subject)`). It says that the refusal is about the run, not the connection (which was not looked up), that the
  host applies its connections only to runs of its own tenant and this run's tenant is not admitted to them, and what the
  author can do: run the workflow in the host's tenant, or run the step without the connection. The bound-input subject names the
  activity and the input; the applicator subject names the connection.
- **FR-003 The code reaches the step fault.** An installed activity that throws a classified exception
  (`IRuntimeFaultClassification`) with this code, in a run whose admission the host closed, faults with that code and the
  exception's message, not with `exception` and the exception's type name. The message is masked as any fault text is, before it is cut to length. No
  other thrown exception changes how it is recorded.
- **FR-004 Nothing else changes.** `ConnectionUnavailable` keeps its meaning and its throw sites. Code that branches on
  `ConnectionUnavailableException` (the connection manager's test, OAuth2 client secret resolution, the Connections API's
  `Forbidden` mapping) never sees the new code, because only the workflow applicator throws it, before it resolves
  anything.

## Out of scope

- A warning before a run starts. It was dropped because Test Runs are to get the shell's connections (#6868).
- Which runs are admitted to the host's connections.
- Native `Send HTTP Request` on the kernel host, which applies a connection only to a protected job of the host's tenant
  through its own path.

## Success criteria

- **SC-001** Both refusal paths record `ConnectionNotAdmitted` and the FR-002 message on the step fault. Unit tests pin
  each, and they fail when the fix is undone.
- **SC-002** A connector activity whose applicator refuses throws the code unchanged.
- **SC-003** Any other thrown exception, and the same code in a run whose admission is open, is recorded as before.
