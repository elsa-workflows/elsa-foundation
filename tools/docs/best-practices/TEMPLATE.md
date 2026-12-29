# Template of a problem page

The Elsa 4 documentation has three layers: Reference (what exists), Building and running in `website/docs/solution/` (how the platform team builds building blocks and sets up and tests a solution), and Best practices (how the workflow engineer models business problems). A problem page belongs to Best practices; build detail belongs in Building and running.

Every problem page in `website/docs/best-practices/` has these sections, in this order, each as a `##` heading with exactly this text. `generate.py` refuses a page with a missing, extra or misplaced section.

```markdown
# <Title: an imperative, such as "Call another system">

## Problem

## What Elsa 4 does for you

## Practice

## Why

## Rules

## In the workflow

## Building blocks

## Elsa 4 capabilities used

## Checks
```

## The sections

**Problem.** The question the process must answer, with one concrete example from a business. Then the quick way it is usually done and what goes wrong with it. Two or three short paragraphs.

**What Elsa 4 does for you.** A bulleted list of what Elsa 4 already does or keeps for this problem, so that nobody draws it again. End with what is *not* done for you when that is the trap, for example how long run history is kept. When Elsa does nothing for the problem, say so in one sentence and name what comes closest.

**Practice.** The rule in one bold paragraph. Then a small Mermaid diagram that reads as the business procedure. Then, where the reader must choose between forms, a comparison table (`| Situation | Use |` or similar). At most one short paragraph may explain the diagram or the table.

**Why.** Short reasons for the practice: what breaks without it, what it protects. Bullets or two to four short paragraphs. No steps here.

**Rules.** A numbered list. Each item starts with the rule in bold, followed by one or two sentences. Links to other pages go here.

**In the workflow.** Numbered steps in the designer, for the workflow engineer. Name activities, inputs and outcomes in bold as Studio shows them. Name the menu or panel when a setting is not on the canvas.

**Building blocks.** What the page needs in the toolbox or around the process, as one table:

```markdown
| Building block | Kind | You need it when |
|---|---|---|
| "Get policy" and one activity per operation on a system | Connector activity | The same call is drawn twice, or a call needs more than an address and a body |
```

- *Building block*: what it is, in business words.
- *Kind*: one of the kinds on [Extending the toolbox](../../../website/docs/best-practices/extending-the-toolbox.md): Activity, Connector activity, Connection, Host function, Script library, Pick list, Decision activity, Undo activity, Trigger, Permission, Setting, Service, Host setting, Agreement, Report, Check in the pipeline.
- *You need it when*: the sign, in an existing or a new workflow, that it is missing or needed.

The table may be followed by one short paragraph that says what to specify when asking for the most important block, and by a link to the page that shows how it is built. Never name a job title: the platform team provides building blocks (see Extending the toolbox).

**Elsa 4 capabilities used.** A bulleted list: `- **Name**: what it does.` Use one to three short sentences. Do not join facts with ", and" to make one sentence. When the capability is an activity, or a setting of one, link the name to its page in the generated reference: `- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: …`. The reference holds the inputs, defaults, outcomes and limits; the page says only what the practice relies on. A capability that the default host does not run yet ends its item with exactly ` *Not yet run by the default host.*` The generator collects these into `catalogue.json`. The gap is also recorded in `findings.md`. Do not explain the gap on the page.

**Checks.** `- [ ] ` items. One condition per check, true when the practice is followed. Each must be verifiable by a reviewer looking at the workflow, its settings or its runs, or by a script over the definitions. Write it so that it also finds the problem in a workflow that already exists. No "agreed", "written down" or "matches compliance" unless the check says where it is written.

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

One word for one meaning, and one meaning for one word. A word in the first column may be a noun and a verb only when both have the same meaning, such as "a run" and "the host runs the workflow".

| Use | Meaning | Not |
|---|---|---|
| workflow | What the workflow engineer draws and publishes | flow, process (for the workflow itself), program |
| business process, process | The work in the business that a workflow automates | workflow (for the business work) |
| definition | The stored, versioned form of a workflow or a reusable activity. Use it only when the stored form matters | workflow definition, model, JSON |
| run | One execution of a workflow, from start to end | instance, workflow instance, execution, execute |
| step | One activity placed in a workflow | box, node, shape, task (except user task) |
| activity | A kind of step in the toolbox, built in code | component, custom activity, node type |
| reusable activity | A sub-process drawn in the designer and published with a business name | reusable workflow, sub-workflow, sub-process |
| toolbox | The list of activities that the designer offers | palette, catalog |
| building block | Anything a workflow needs that is not drawn in it | extension, plug-in |
| outcome | A named answer of a step. A path leaves the step from it | result code, status, exit, port, branch |
| result | The data that a step returns | return value, response (except an HTTP response) |
| output | One named part of a result, or a value that a workflow returns | return |
| fault | The record that a step did not work. "The step faults" has the same meaning | error (except an HTTP or server error), exception, throw, crash |
| failure | The plain word for "a step did not work", before Elsa records it | error |
| rejection | A business answer "no". It is an outcome, not a fault | error, failure |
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

The guide is for any business. Its examples come from one domain, an insurance company, so that they connect across pages. An example must read as an example, never as the subject of the guide.

- **Problem** tells one concrete case. It may use the example domain freely.
- **Practice**, **Why**, **Rules**, **Building blocks**, **Elsa 4 capabilities used** and **Checks** state the practice for any business. Where a concrete case helps, mark it: "for example", "such as", or a diagram introduced with "For example, in an insurance company:".
- **In the workflow** may use the example of the page, introduced as such.
- Pages that are not problem pages (principles, glossary, building capabilities, extending the toolbox) follow the same rule. Where you give instances, prefer instances from more than one domain: "an order number, a claim number or a case number".

## Not on a page

- Elsa 3. A guide page never compares with Elsa 3: no mention, no link, no advice about migration. A comparison without the name is also a comparison, such as "no longer", "used to" or "the old way". Describe only how to model the process in Elsa 4.
- Gaps in the product and ideas for engine features: those go in `findings.md`.
- Class names, attributes, templates and other build detail: those go on `website/docs/solution/building-capabilities.md`, in Building and running.

## Keeping the guide current

The guide is canonical documentation: readers and their AI assistants build skills from it. It must say what Elsa 4 offers and how it works today.

- A change to a capability that a page names updates that page in the same pull request. `pages.json` lists the capabilities each page relies on.
- A module that the host must compose, such as decisions, user tasks or connections, is a Host setting building block, not a marker. The marker is for a capability that the engine refuses even when its module is composed.
- When the default host starts to run a capability, remove its *Not yet run by the default host* marker from every page and its row from `findings.md` section 1.
- Run `python tools/docs/best-practices/generate.py` after every change, and `--check` before you push.

