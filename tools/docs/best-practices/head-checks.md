---
id: review-checklist
title: Review checklist
---

# Review checklist

Use this list to review a workflow before it is published. It collects the checks of every page in this guide. Each check is a statement that is true when the practice is followed. A check that fails links back to the page that explains what to do.

You do not need every section for every workflow. Start with the five checks below, then use the sections that match what the workflow does.

## Five checks for every workflow

- [ ] A person who knows the business can read the diagram and recognise the procedure. The number of boxes is close to the number of steps the business would name.
- [ ] Every decision is labelled as a question and every branch as an answer.
- [ ] No box exists only to find out whether the previous step worked.
- [ ] No credential, address or identifier of another workflow is written as text in the workflow.
- [ ] No script does work that a domain expert needs to read.

## Checks a tool can apply

Some checks need no judgement. A script over the definitions can find:

- an outcome that a reusable activity declares and no path ever completes with;
- an outcome that a caller leaves unconnected;
- a script that reads a variable the workflow does not declare;
- a response whose status contradicts its body;
- a variable whose name or default value looks like a credential;
- the same script, or the same call with the same settings, in more than one workflow;
- a reusable activity that contains one call and no decision.

