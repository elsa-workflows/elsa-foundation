# Template of a best-practices page

The Elsa 4 documentation has three layers. Reference tells what exists. Building and running, in `website/docs/solution/`, tells how the platform team builds and operates a solution. Best practices tells how to model a business process.

A best-practices page teaches one modelling decision. The pattern comes first. The Elsa 4 capability comes after it. The page is not a manual for a screen or an activity.

`check.py` beside this file refuses a page that does not follow the template.

```markdown
# <An action, such as "Wait with a deadline">

> **In one sentence:** <the advice>

## The problem
## What to do
## When to use this
## Common mistakes
## Model it in Elsa 4
## Check yourself
## How sure are we?
## Sources
```

## The sections

**In one sentence.** The advice. A reader can stop here.

**The problem.** What goes wrong in real life, with one concrete case. No product names.

**What to do.** The practice as a business procedure. Use one example through the whole page, and at least one Mermaid diagram or table. No product names. At most three diagrams.

**When to use this.** When the practice fits, and when it does not. Advice without limits becomes dogma.

**Common mistakes.** A table: `| Mistake | What happens | Do this |`.

**Model it in Elsa 4.** Which capability plays which part of the pattern. Link each activity to the generated reference. Do not describe clicks, defaults or limits: the reference has them.
If the default host refuses a capability, write `*Not yet run by the default host.*` beside it, once per page. Then write "**Until then:**" and a form that works today. If no such form exists, say that.

End the section with `### Building blocks to ask for`: a table `| Ask for | Say in your request | Kind |`. It names the parts that engineers build in code for this problem. Link the kind to its entry in `building-blocks.md`. Do not explain the kind on the page.

**Check yourself.** Three to five questions for the modeller and the reviewer, as `- [ ]` items.

**How sure are we?** A table: `| Advice | Support | Limits |`. The support is one of these labels:

| Label | Meaning |
|---|---|
| **Measured** | Research measured the effect, or proved it for a stated model |
| **Defined** | A standard or an original paper defines it, or argues it. This does not show that it works better |
| **Established practice** | Experts or suppliers who do not depend on each other agree. Nobody measured it, as far as we know |
| **Our choice** | Our judgement. You can choose differently |

Do not give a label that is stronger than the source. Name conflicts between sources. If the evidence contradicts a rule, remove the rule.

**Sources.** Links with the kind of source. Open a source before you cite it. If only the abstract was read, write "abstract". Mark a supplier as "supplier". Do not copy text.

The research behind the pages is in `docs/analysis/best-practices-evidence.md`.

## The catalogue

`building-blocks.md` is a reference page with its own form. Each kind of building block has one entry: what it is, "Ask for it when", "Add to your request", "How you use it" and "Know this". General advice about a kind is only there. Advice for one modelling problem is only on the page of that problem.

## Language

All three layers of the documentation (Best practices, Building and running, Reference) use the same simple and canonical language. People and AI assistants both read these pages. A short sentence with one meaning per word is easier for both. The rules are based on ASD-STE100 Simplified Technical English, without its full dictionary.

### Sentences

1. **Keep sentences short.** At most 20 words in an instruction. At most 25 words in other sentences and in table cells. A code span or a link counts as one word.
2. **One instruction per sentence.** "Select a connection. Set a timeout." Not "Select a connection and set a timeout."
3. **Put the condition first.** "If the toolbox has no activity, use Send HTTP Request." Not "Use Send HTTP Request if …".
4. **Use the active voice.** Say who does it: the host, Studio, the workflow engineer, the platform team, the operator, or "you". Use the passive only when the actor is not known or does not matter.
5. **Use simple verb forms.** Present tense for facts. Imperative for instructions. No "will" for what Elsa does. No present perfect.
6. **Use one plain verb.** No phrasal verbs: "find out" becomes "know" or "see", "deal with" becomes "act on", "set up" becomes "configure", "carry on" becomes "continue", "stand in for" becomes "replace". No -ing form where a plain verb or noun works.
7. **At most three nouns in a row.** Write "the timeout of the call", not "call timeout default value".
8. **Keep the articles.** Write "the step", "a connection", not "step", "connection".
9. **One topic per paragraph.** At most six sentences. Use a list for three or more items or steps.
10. **No filler.** No "simply", "just", "basically", "note that", "it is important to".
11. **Prefer the common word.** "Happen", not "occur". "Once" and "twice", not "one time" and "two times". "May need", not "can need".

### Names

- Write an activity, input, output or outcome exactly as Studio shows it, in bold: **Send HTTP Request**, **Timeout**, **Unmatched status code**.
- Use a Studio name only for that thing. **Publish Event** is the activity. To say what it does, write "sends an event".
- Write a name from an API, a setting, a log field or a file exactly as it is, in code format, such as `idempotencyKey`. The plain word may follow: "the key for a safe repeat".
- When a term of this list needs an explanation, link it to the [glossary](../../../website/docs/glossary.md) the first time on the page.

### Words

The pattern sections of a best-practices page describe the business. There, general words such as "sub-process" and "separate process" are correct. The section "Model it in Elsa 4" uses the words of this table.

One word for one meaning, and one meaning for one word. A word in the first column may be a noun and a verb only when both have the same meaning, such as "a run" and "the host runs the workflow".

| Use | Meaning | Not |
|---|---|---|
| workflow | What the workflow engineer draws and publishes | flow, process (for the workflow itself), program |
| business process, process | The work in the business that a workflow automates | workflow (for the business work) |
| definition | The stored, versioned form of a workflow or a reusable activity. Use it only when the stored form matters | workflow definition, model, JSON |
| case | One piece of business work that a process carries out, such as one order. Use it for the business work | run (for the business work), instance |
| run | One execution of a workflow, from start to end | instance, workflow instance, execution, execute |
| step | One activity placed in a workflow | box, node, shape, task (except user task) |
| activity | A kind of step in the toolbox, built in code | component, custom activity, node type |
| reusable activity | A sub-process drawn in the designer and published with a business name | reusable workflow, sub-workflow, sub-process |
| toolbox | The list of activities that the designer offers | palette, catalog |
| integration activity | An activity that uses another system. The guide writes "integration activity". Building and running writes "connector activity" | component, plug-in |
| building block | Anything a workflow needs that is not drawn in it | extension, plug-in |
| outcome | A named answer of a step. A path leaves the step from it | result code, status, exit, port, branch |
| result | The data that a step returns | return value, response (except an HTTP response) |
| output | One named part of a result, or a value that a workflow returns | return |
| fault | The record that a step did not work. "The step faults" has the same meaning | error (except an HTTP or server error), exception, throw, crash |
| failure | The plain word for "a step did not work", before Elsa records it | error |
| refusal, rejection | A business answer "no". The guide writes "refusal". Building and running writes "rejection". It is an outcome, not a fault | error, failure |
| incident | The record of a fault on a run, for the operator | alert, issue |
| retry | Try a failed call or step again. "A retry" has the same meaning | re-execute, try again (when a term is needed) |
| call | One use of another system or of a function by a step. "The step calls the system" has the same meaning | invoke, hit, request (for the call itself) |
| request | What a caller sends to ask for work: an HTTP request, or a business request such as a change request | call (for what the caller sends) |
| connection | The named address and credentials of another system | endpoint, binding, credentials (for the whole) |
| connect | Join an outcome of a step to the next step | link, wire, attach |
| path | The line from an outcome to the next step, and the steps that follow it | branch, edge, wire |
| publish | Make a version of a workflow available to the host | deploy, release (for a workflow), activate |
| release | Ship a new version of a package, a library or the host | publish (for a package) |
| dispatch | Start another workflow as its own run | spawn, call (a workflow), fork |
| trigger | A step or a standalone trigger that starts a run | entry, hook |
| event | A named signal that a waiting run receives | signal, notification |
| message | Data that another system sends or receives | event (for that data) |
| variable | A named value that a run keeps between steps | field, state |
| setting | A value that the host or the workflow reads, set outside the diagram | config value, parameter, option (except Studio's Options) |
| host | The Elsa 4 server that runs workflows | engine, server, runtime (except in the Reference) |
| default host | The workflow engine, with the modules that the platform team composes | standard host, stock host |
| designer | The workflow editor in Studio | modeller, editor, canvas (for the editor) |
| canvas | The drawing area of the designer | diagram (for the area) |
| diagram | The drawn steps and paths of a workflow | flowchart (except the activity **Flowchart**), picture |
| workflow engineer | The person who draws the workflow | process engineer, developer, author |
| platform team | The people who maintain the host and build the building blocks | .NET engineer, developers |
| operator | The person or team who runs the host and acts on incidents | admin, administrator, ops, operations |
| system of record | The system that owns a business fact | database, history table |
| correlation id | A business key on a run | correlation key, business key |
| operation key | The fixed key of a step that makes a repeat safe | idempotency key |
| Set Correlation Id | The activity that sets the correlation id | Correlate |

Verbs to avoid, with their replacements: "handle" (act on, process, answer), "resolve" (read, find), "wrap" (contain), "fetch" (get), "ensure" (make sure), "perform" (do), "utilize" (use), "via" (through).

Keep British spelling (organisation, behaviour). It does not make the text harder to read.

## Examples

The guide is for any business. Each page uses one example. Use different domains on different pages: a shop, a town, a school, a garage, an insurer. An example must read as an example, never as the subject of the guide.

## Not on a page

- Elsa 3. A guide page never compares with Elsa 3: no mention, no link, no advice about migration. A comparison without the name is also a comparison, such as "no longer", "used to" or "the old way". Describe only how to model the process in Elsa 4.
- Gaps in the product: those go in `findings.md` beside this file.
- Steps in the designer, class names, settings of the host and other technical detail: those go in Building and running, or in the Reference.

## Keeping the guide current

- A change to a capability that a page names updates that page in the same pull request.
- When the default host starts to run a capability, remove the marker and the "Until then" text from every page. Remove its row from `findings.md`.
- Run `python tools/docs/best-practices/check.py` after every change.
