# User tasks

The Create User Task activity asks a person for an answer and lets the workflow continue with it. The task itself is kept in a
durable journal, so an answer is not lost when a host stops.

| Step | Where |
| --- | --- |
| The activity suspends and asks for the task to be opened. | `CreateUserTask` |
| The task is checked and written to the journal, once for each workflow step. | `OpenUserTaskHandler`, `UserTaskCreationRules` |
| A person answers through the API. The journal accepts the answer. | outside this project |
| The answer is delivered as an event that resumes the activity. | `UserTaskReconciler` |
| The activity reads the accepted answer from the journal and completes. | `SettleUserTaskHandler` |
| The journal marks the task completed, and the engine may forget the event. | `UserTaskReconciler` |

Every second, on every host, `UserTaskRelay` runs the reconciler for the next page of unfinished tasks, so a step that was
interrupted is picked up later. A task whose workflow no longer waits is cancelled.

The feature `UserTasksRuntime` registers all of this. It needs the durable task journal of
`WorkflowsRuntimeUserTaskArchiveEntityFrameworkCore`. The shell does not start without it.
