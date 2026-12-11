# Implementation Plan: Event correlation, match deadline and local events on the kernel host

**Spec**: [spec.md](spec.md) · **Branch**: `agent/claude/kernel-event-inputs`

## Summary

The Native `Event` and `PublishEvent` get the four inputs. The Native model turns them into kernel keys and saved wait
state. The kernel host drops the four refusals, so the inputs pass to Native by name.

## Constitution and constraints

- No new module, feature, dependency edge or extension point. Changes stay in `Elsa.Workflows.Runtime.Native.Model`,
  `Elsa.Workflows.Runtime.Native.Activities` (the same assembly folder pair as today's `Event`) and
  `Elsa.Workflows.Runtime.KernelHost`.
- No change to the actor foundation or its store: the design uses only `Subscribe`, `Unsubscribe`, `Publish` and
  `SendToSelf`.
- Pre-stable: the saved `WaitEntry` gains optional fields, written only when set, so saved states without them read as
  before.
- Tests are xunit only, in `Elsa.Workflows.Runtime.KernelHost.Tests`, on the existing `NativeTurn` test turn. No
  integration or whole-host runs locally.

## Design

### Kernel keys

| Key | Who listens | Who publishes |
|---|---|---|
| `event:<name>` (today's) | Event start registrations, every Event wait, external `Target.Event` ingress | a publish with no correlation id |
| `event-correlation:<sha256(length(name) ":" name correlation)>` (new) | Event waits with that correlation id | a publish with that correlation id |

Name and correlation id are hashed together, the name prefixed by its length so no two pairs read alike. The key has
one fixed length, so a long event name cannot push it past the kernel's 1024-byte key limit. The new key does not start
with `event:`, so the standalone event relay and the event start store do not see it.

- A wait without a correlation id subscribes `event:<name>` only (unchanged).
- A wait with correlation `c` subscribes `event:<name>` and the correlation key. An uncorrelated publish reaches it on
  the first; a publish with `c` on the second; a publish with another correlation id on neither.
- A publish with `c` publishes the correlation key only. Starts and uncorrelated waits do not hear it (spec FR-004).

### Native activities

- `Event`: `[Input] string? CorrelationId`, `[Input] JsonNode? ExpiresAt`, read by the activity so that a value that is
  not a date and time faults it (`event.deadline-invalid`) and does not break the turn. The deadline is rounded up to
  the whole millisecond. The trigger becomes
  `EventTrigger(Name) { CorrelationId, ExpiresAt }`, with a blank correlation id normalized to null and the value
  trimmed.
- `PublishEvent`: `[Input] string? CorrelationId`, `[Input] bool IsLocalEvent`. The effect becomes
  `PublishEffect(Event, Payload) { CorrelationId, Local }`.

### Native model

- `WaitEntry` gains `CorrelationKey` (string?) and `Expires` (Unix ms, long?), both omitted from JSON when null.
- `Register(EventTrigger)`: store both; subscribe the correlation key too when set.
- `Unregister` for `event`: unsubscribe the correlation key too.
- `RestoreWaits`: restore the correlation key subscription too (spec FR-007).
- Delivery (`Contract.Kinds.Event`, `NativeKinds.Resume`, local event, test-run delivery): a wait whose `Expires` is at or before
  `turn.Now` is not resumed (spec FR-005). The kernel delivery names the wait; a delivery on either of its keys
  matches, since the key already carries the correlation rule.
- `Do(PublishEffect)`: a local publish sends the instance a `native.local-event` message with the name, correlation id
  and payload, instead of a kernel publish. Its receipt resumes every `event` wait of the instance whose key is
  `event:<name>` and that matches the publish correlation rule (no correlation id: all; `c`: those whose correlation
  key is `c`'s), and whose deadline has not passed. The message is sent to self, so it is delivered after the
  publishing turn commits and is part of the durable inbox (spec FR-006).

### Kernel host

- `NativeActivityShapes`: remove the four `Unmodelled` rules; the inputs pass by name to the new Native inputs. The
  limits remark states that a correlated publish starts no run on this host.

## Risks

- Option B of the clarification, if chosen, adds a second start key per Event start node in
  `KernelEventPublicationRelay` and the store's event starts. This design leaves room for it: the correlation key is
  separate.
- Other sessions edit `NativeActivityShapes.cs`; expect merge conflicts there only.
