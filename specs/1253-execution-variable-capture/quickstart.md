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

When updating an existing shipped store, use the existing stopped-store `UpgradeActorStoreFormat` operation.
A current store has message protocol 40. The migration keeps the released SQLite predecessor and protocol 39
upgrade paths. Remove the upgrade switch after the provider reports the store is current.
