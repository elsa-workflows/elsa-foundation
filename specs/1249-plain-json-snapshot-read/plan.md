# Implementation Plan: Provisional plain-JSON read of a completely captured value

**Branch**: `agent/claude/3052-plain-json-snapshot-read` | **Date**: 2026-11-29 | **Spec**: [spec.md](spec.md)

## Summary

Add a `format=plain` query option to three existing runtime reads. With it, a stored diagnostic snapshot tree is turned
back into the JSON value it describes, or refused when any node marks a loss. One converter, used in three places. No
store, capture, policy or permission changes.

## Technical Context

**Language/Version**: C# / .NET (repo `global.json`)
**Primary Dependencies**: System.Text.Json (`Utf8JsonWriter`), MinimalEndpoints, `Elsa.Serialization.Core` baseline
**Storage**: none touched
**Testing**: xunit only (`Essentials/tests/.../Elsa.Workflows.Runtime.Api.Tests` and the runtime API integration tests)
**Project Type**: web service module (`Essentials/src/Workflows/Runtime/Api`)
**Constraints**: pre-stable, no shims; the default response of each read stays byte-identical

## Constitution Check

- Duplication beats dependency: the converter lives in the Api project, the only consumer. No new package reference.
- No new extension point, replacement contract or event: `EXTENSION_POINTS.md` unchanged.
- Feature registration unchanged (no new service; the converter is a static helper).
- Tests: unit tests for the converter (every node kind, every loss marker at root and nested) and for the three reads
  (plain, incomplete, unchanged default, gating/audit unchanged).

## Design

### Converter — `Api/Services/DiagnosticSnapshotPlainJson.cs` (internal static)

`bool TryConvert(JsonElement tree, out JsonElement plain)`: walks the tree once with a `Utf8JsonWriter`.

| Node | Writes |
|---|---|
| `null` | `null` |
| `scalar` | its `value` (boolean) |
| `number` | `WriteRawValue(value.GetRawText())` |
| `string` with `truncated` false or absent | `preview` |
| `object` with no truncated flag | `properties` in order (`WritePropertyName(name)` + value) |
| `array` with no truncated flag | `items` in order |
| anything else (`truncated`, `redacted`, `error`, `unsupported`, unknown kind, truncated string/object/array, malformed node) | stop, return false |

### Format option — `Api/Requests/ValueFormat.cs`

`ValueFormat { Snapshot, Plain }`, parsed from the `format` query string by hand (as `activityPageSize` is). It reads
case-insensitively, and an unknown value is refused with 400 (`RuntimeAlterationRequestRejectedSignal`-style problem
via a small `InvalidValueFormatSignal`, or the existing validation problem path).

### Value-evidence payload read

- `GetActivityExecutionValuePayload` gains `Format`; `IActivityExecutionValuePayloadReader.ReadAsync` gains
  `ValueFormat format = ValueFormat.Snapshot`.
- In `ActivityExecutionValuePayloadReader`, after the existing withheld/unavailable checks and before the "resolved"
  audit: when `format` is Plain and `CaptureMode` is `DiagnosticSnapshot`, convert. On failure, audit `unavailable` and
  return the new outcome `Incomplete`. On success, return the plain value in `Payload` and `Format = "plain"`.
- The endpoint maps `Incomplete` to a 409 problem with code `snapshotIncomplete` (a new `ActivityValueSnapshotIncompleteSignal`
  rendered by the activity-inspection problem renderer).

### Variable-write payload read

Same pattern in `VariableLifecycleInspectionService.ReadPayloadAsync`: only the `Written` value can be a tree
(`captureMode == DiagnosticSnapshot`); overwritten/refused values are inline JSON and pass unchanged. A new outcome
`VariableWritePayloadOutcome.Incomplete` maps to the same 409 problem.

### Workflow instance read

`GetWorkflowInstance` gains `Format`. In `WorkflowInstanceDetailsService`, when Plain and the caller may see sensitive
values: for each non-redacted output whose `CaptureMode` is `DiagnosticSnapshot`, convert; on failure the view has
`Value = null` and `SnapshotIncomplete = true`. `WorkflowOutputView` gains `bool? SnapshotIncomplete` (omitted when null) so
the default response is unchanged.

### Views

`ActivityExecutionValuePayloadView` and `VariableWritePayloadView` gain `string? Format` (omitted when null; set to
`"plain"` only for a converted value), so a client can tell which shape it got. Default responses are unchanged.

### Capabilities

No capability id (spec FR-009): capability ids are stable and coarse-grained, the option is provisional.

### Docs

The endpoint XML docs and the module's API reference (if it lists the reads) mention the option and that it is
provisional until the value-capture initiative's audited JSON read-back.

## Template change (handed to S-15, not in this PR)

The Elsa 4 templates live on S-15's branch. The diff:
- `elsa-activity-instance-get`: after the GET, loop over `valueSnapshots` with an `evidenceId` and capture state
  `captured`, read `.../value-evidence/{evidenceId}/payload?format=plain`, and save into `activityState[name]` (subject
  input) or `outputs[name]` (subject output); output both. `elsa-activity-instance-find` passes them on.
- `elsa-get-workflow-instance-variables`: list `/variables`, read each `payloadRef` with `format=plain`, save keyed by
  variable key.
- `elsa-get-workflow-instance-input-output`: read the instance with `format=plain` and return its `outputs` as `output`.
  JTest's JSONPath (RFC 9535) has no key selector and its `for` step does not iterate an object, so the template cannot
  re-key the outputs: each output's plain value is under `.value` (`output.Result.value.message`). `input` stays
  unsupplied (no read).

## Project Structure

```text
Essentials/src/Workflows/Runtime/Api/
  Services/DiagnosticSnapshotPlainJson.cs        (new)
  Requests/ValueFormat.cs                         (new)
  Services/ActivityExecutionValuePayloadReader.cs (format)
  Contracts/IActivityExecutionValuePayloadReader.cs, ActivityExecutionValuePayloadView.cs
  Handlers/VariableLifecycleInspectionService.cs, WorkflowInstanceDetailsService.cs
  Endpoints/ActivityExecutions/ValuePayload/Endpoint.cs, Instances/Get/Endpoint.cs, Instances/VariableLifecycle/Endpoints.cs
  Endpoints/RuntimeEndpointSignals.cs + problem renderer
  Models/WorkflowExecutionViews.cs, VariableLifecycleViews.cs
```
