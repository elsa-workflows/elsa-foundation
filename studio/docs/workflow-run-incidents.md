# Workflow run incidents in Studio

This guide covers incident and activity evidence in the Workflows module's run history and run inspector. The cross-repository product contract is maintained in [Foundation spec 192](https://github.com/elsa-workflows/elsa-foundation/tree/main/specs/192-incident-troubleshooting), tracked by [Foundation program 2334](https://github.com/elsa-workflows/elsa-foundation/issues/2334).

## Runs that need attention

The **Needs attention** view of the Runs page answers one question: which runs are waiting for a person. The server decides this, and it lists two kinds of runs:

- runs that faulted;
- runs that are still running, with a failed activity that somebody can retry. These carry **Retry needed** beside their status.

A run that completed despite an incident is finished, so the view leaves it out. Its incidents stay visible in the run's details.

In the run's details, incident health and the reported lifecycle status are separate evidence. A node can still be reported as `Faulted` after an incident is resolved or suppressed; that status remains visible as reported, while the health cues reflect only active incidents.

## Following an incident to runtime evidence

Open **Issues** from the run header or select an incident marker on the canvas. Studio associates incidents with their exact activity execution when the Runtime provides that identity, so repeated executions of the same activity remain distinct. Selecting an affected activity opens its incident; **View input evidence** opens the input snapshot for that execution when one was recorded.

When an affected activity is nested inside a visible container, the container shows an **inside** cue that opens the child incident. The cue preserves the container's own runtime status and does not describe the container as failed.

An input can have a recorded evaluation failure, a recorded successful evaluation, or no evaluation evidence. When no snapshot was recorded, Studio says so and does not imply that the input was evaluated. Technical failure details are available in the incident's expandable details.

Runtime summaries are paged. Studio loads a bounded batch of exact activity associations for active incidents and offers **Load more affected activities** when additional associations remain. Until those are loaded, the canvas shows that affected activities are still being resolved. Hosts that do not expose exact activity inspection show an unavailable-evidence state. Selecting an older incident can request its exact activity inspection separately.

## Choosing a next step

Incident details show a short **Next step** before the technical message, metadata, and stack trace. The guidance keeps the selected incident tied to the current run and distinguishes active blocking, active non-blocking, and historical incidents. When the exact compensation journal reports an automatic retry and its due time, Studio tells the operator to wait rather than offer a duplicate retry. Missing, partial, or unavailable evidence does not prove that a retry or handler is absent.

The existing run actions remain the only recovery controls. Their server-advertised capability, run-management check, target, confirmation, and pending-action handling continue to govern whether they appear. A followed action for another incident is called out as belonging to that incident; a known canceled requester is not offered as actionable.

The dialog may show **Review workflow definition** after a read of the exact definition ID pinned by the open run succeeds and the returned definition ID matches. This confirms that the definition can be inspected; it does not establish permission to edit or publish. A failed, denied, unsupported, or mismatched read stays unconfirmed without assigning a cause. The run continues to use its pinned executable; definition edits affect future executions. The exact definition ID remains copyable when its route is unavailable.

The BPMN run canvas uses the pinned executable’s compact element/flow topology and exact child bindings. Layout and activity labels stay separate from execution evidence. Older hosts that omit BPMN topology cannot supply a complete BPMN canvas; Studio does not invent activity associations from names or identifiers.
