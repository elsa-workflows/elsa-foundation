# Verification contract

Provide a change comparison with `--base <revision> --head <revision>` and a full review with `--full --head <revision>`. Reject ambiguous combinations and unreadable revisions. Keep stable ordering in human and machine-readable reports. Include mode, revisions, checks, coverage gaps, owner and evidence per subject.

Use distinct outcomes for complete with no unresolved findings, complete with open findings, and incomplete execution. Only the first is clean. A disposition needs either a verified fix or a reviewed reason that still applies. Required evidence cannot be waived by an exclusion, baseline, missing result or empty suite. A report never publishes a release.

A group record names the retired behavior, enumerates removed cases and links each distinct regression risk to surviving evidence or a deliberate retirement decision. One link may serve several cases. Report missing cases and unproven risks. A file count or wildcard alone is insufficient. Retained tests need no justification.
