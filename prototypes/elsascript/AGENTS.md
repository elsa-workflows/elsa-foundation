# ElsaScript development

Apply the repository's contributor guidance and keep the innovation prototype separate from GA.

For every ElsaScript pull request, including updates before merge:

1. Fetch the latest `origin/main`. Integrate outstanding changes into the innovation branch without rewriting shared history. Check the resulting diff against main and resolve integration issues before reporting readiness.
2. Review the change for clear names, focused responsibilities and explicit dependencies. Keep the language and compiler independent of UI, persistence and host concerns. Share behavior that has the same owner and reason to change. Remove duplication, obsolete paths and unnecessary abstractions within the change.
3. Exercise the affected workflows on the integrated revision. For Studio, verify the served shell, editor and execution in a browser. For durable behavior, include recovery and preservation of existing runs.
4. Check `git diff --check`, the complete PR diff and working tree. Keep local stores, credentials, generated builds, package caches and screenshots out of source control. Preserve other contributors' changes. Record the main revision, verification and outstanding limitations.
