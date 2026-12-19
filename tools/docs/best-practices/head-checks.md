# Review checklist

Use this list to review a workflow before you publish it. Also use it to find the problems in workflows that already exist. The list collects the checks of every page in this guide. Each check is a statement that is true when the workflow follows the practice. Each check links back to the page that tells what to do when the check fails.

You do not need every section for every workflow. Start with the five checks below. Then use the sections that match what the workflow does.

## Five checks for every workflow

- [ ] A person who knows the business can read the diagram and recognise the procedure. The number of steps is close to the number of steps that the business names.
- [ ] The label of every decision is a question, and the label of every branch is an answer.
- [ ] No step exists only to see whether the previous step worked.
- [ ] The workflow contains no credential, address or identifier of another workflow as text.
- [ ] No script does work that a domain expert needs to read.

## Checks a tool can apply

Some checks need no judgement. A script that reads the definitions can find:

- an outcome that a reusable activity declares and that no path ever completes with;
- an outcome that a caller leaves unconnected;
- a script that reads a variable the workflow does not declare;
- a response whose status contradicts its body;
- a variable whose name or default value looks like a credential;
- the same script, or the same call with the same settings, in more than one workflow;
- a reusable activity that contains one call and no decision;
- a step whose name is the name of its activity type, or two steps in one diagram with the same name;
- an **If** or **Switch** whose name does not end with a question mark, or a branch named "True", "False", "Default" or a bare code;
- an end, or an outcome of an activity or reusable activity you build or draw, named "Done", "End", "OK", "Fail" or "Error";
- a diagram with more than one start, or with more than 50 steps;
- a chain of reusable activities under a workflow deeper than three;
- a name that contains the name of a system, a table or a technical type.

[Draw a diagram people can read](readable-diagram.md) explains the diagram rules in this list.

