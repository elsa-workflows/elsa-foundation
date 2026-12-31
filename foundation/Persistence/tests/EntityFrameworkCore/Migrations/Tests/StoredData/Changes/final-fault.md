## What changes and why

`Engine.txt` gets `IsFinal` on the fault of an activity. It says that the activity faulted on purpose, so that a workflow that
waits for a retry ends instead. A background activity reports its fault through a saved job result, so the mark is saved too.

## What happens to stored data

Nothing. The member is only written when it is true, and a fault without it is read as not final.
