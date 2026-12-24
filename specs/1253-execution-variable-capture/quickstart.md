# Validation

Use the composed Workbench host and a disposable shipped SQLite or PostgreSQL store. Configure one allowed
shape and publish a synthetic workflow with one selected declaration. Commit assignments of 110, 125, and 120,
restart and read the ordered occurrences and their original JSON. Verify activity execution IDs, audit and
normal denial. Exercise budget exhaustion, captured null, expiry and erasure. Run the existing packaged
terminal output witness with capture disabled. See the [specification](spec.md) for the acceptance matrix.

On the shipped Kernel hosting feature, set `AssignmentCaptureDefinition` to the approved definition ID and
`AssignmentCaptureVariable` to the exact root declaration key. Select `AssignmentCaptureShape` from `Number`,
`String`, and `Boolean`. An approved shape also permits JSON null. Set a positive
`AssignmentCaptureTurnBytes` up to 65,536 and `AssignmentCaptureRetentionSeconds` up to 31,536,000.
Leaving the byte budget unset disables new capture. Author the approved declaration with
`"captureAssignments": true` and publish the version.

A store created by an earlier preview cannot be updated. Start with an empty store.
