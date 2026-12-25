# Elsa 4 StateMachine

- **Status:** Deferred until after 4.0 ([owner decision](https://github.com/elsa-workflows/elsa-foundation/issues/4229#issuecomment-7142657677), 24 November 2026). No StateMachine code is on main.
- **Area:** Generic StateMachine authoring, runtime integration and Studio inspection in Foundation.
- **Steward:** Sipke.
- **Product decisions:** [#3815](https://github.com/elsa-workflows/elsa-foundation/issues/3815#accepted-owner-decisions-4-november-2026) (OD1 to OD49).
- **Kernel design:** [StateMachine on the kernel](../architecture/statemachine-on-the-kernel.md).
- **Open work:** #3821 (execution), #3822 (hierarchy), #3823 (parallel), #3824 (Studio).

## Purpose and scope

Users author and run state machines as a workflow root or nested activity, composing ordinary Elsa activities. It
includes hierarchical states and parallel regions, with a dedicated Studio designer, causal inspection and durable
execution. Approval, revision and withdrawal are sample application concepts, not StateMachine domain types. Full
SCXML compatibility, migration/import and history states have no implied commitment.

The experimental engine and its specification were removed from main; the
[specification](https://github.com/elsa-workflows/elsa-foundation/tree/7c54776354d1fcc9eac912937693c39ee1bf6a56/specs/1210-state-machine) stays in Git history.
