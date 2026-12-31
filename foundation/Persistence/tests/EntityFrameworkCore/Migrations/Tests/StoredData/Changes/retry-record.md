## What changes and why

`Engine.txt` gets the journal kind `Retried`, with `Successor` and `Reason`. A retry of a failed activity writes one record:
the held execution, the execution that repeats it and the operator's reason. The run's details read it to resolve the incident
and to number the attempts. It replaces a text line that nothing read.

## What happens to stored data

Nothing. Older journals have no such record, so their retried incidents stay open and their attempts have no number. A host
of an earlier build can't read the history of a run that has the new record, until that host is upgraded too.
