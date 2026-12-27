# Elsa.Actors.Core

Implement `IActorType` to handle messages, change state, schedule work and restore waits. Each call to
`TurnAsync` receives an `IActorTurn`. Use the supplied actor reference and clock. The host owns delivery,
persistence and recovery.

This package contains the contracts only. An ordinary actor needs no workflow package or contribution
sink. See the [extension points](https://github.com/elsa-workflows/elsa-foundation/blob/main/foundation/Actors/src/Core/EXTENSION_POINTS.md)
for the optional capabilities.
