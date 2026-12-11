# Template of a problem page

The Elsa 4 documentation has three layers: Reference (what exists), Building and running in `website/docs/solution/` (how the platform team builds building blocks and sets up and tests a solution), and Best practices (how the workflow engineer models business problems). A problem page belongs to Best practices; build detail belongs in Building and running.

Every problem page in `website/docs/best-practices/` has these sections, in this order, each as a `##` heading with exactly this text. `generate.py` refuses a page with a missing, extra or misplaced section.

```markdown
# <Title: an imperative, such as "Call another system">

## Problem

## What you get without doing anything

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

**What you get without doing anything.** A bulleted list of what Elsa 4 already does or keeps for this problem, so that nobody draws it again. End with what is *not* done for you when that is the trap, for example how long run history is kept. When Elsa does nothing for the problem, say so in one sentence and name what comes closest.

**Practice.** The rule in one bold paragraph. Then a small Mermaid diagram that reads as the business procedure. Then, where the reader must choose between forms, a comparison table (`| Situation | Use |` or similar). No other prose.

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

**Elsa 4 capabilities used.** A bulleted list: `- **Name**: what it does, in one sentence.` When the capability is an activity, or a setting of one, link the name to its page in the generated reference: `- **[Send HTTP Request](../reference/activities/http/send-http-request.md)**: …`. The reference holds the inputs, defaults, outcomes and limits; the page says only what the practice relies on. A capability that the default host does not run yet ends its item with exactly ` *Not yet run by the default host.*` The generator collects these into `catalogue.json`. The gap is also recorded in `findings.md`. Do not explain the gap on the page.

**Checks.** `- [ ] ` items. One condition per check, true when the practice is followed. Each must be verifiable by a reviewer looking at the workflow, its settings or its runs, or by a script over the definitions. Write it so that it also finds the fault in a workflow that already exists. No "agreed", "written down" or "matches compliance" unless the check says where it is written.

## Words

| Use | Not |
|---|---|
| workflow engineer | process engineer |
| the platform team | the .NET engineer |
| reusable activity (drawn, a sub-process with a business name) | reusable workflow, sub-workflow |
| activity (built in code) | custom activity, component |
| Set Correlation Id | Correlate |
| fault (a step did not work) | error, exception, throw |
| outcome (a named answer of a step) | result code, status |
| system of record | database, history table |

Write simple technical English: one claim per sentence, short sentences, no filler. Plain words before engine words. When an engine word is needed (operation key, incident, correlation id), link it to the [glossary](../../../website/docs/glossary.md) the first time on the page.

## Examples

The guide is for any business. Its examples come from one domain, an insurance company, so that they connect across pages. An example must read as an example, never as the subject of the guide.

- **Problem** tells one concrete case. It may use the example domain freely.
- **Practice**, **Why**, **Rules**, **Building blocks**, **Elsa 4 capabilities used** and **Checks** state the practice for any business. Where a concrete case helps, mark it: "for example", "such as", or a diagram introduced with "For example, in an insurance company:".
- **In the workflow** may use the example of the page, introduced as such.
- Pages that are not problem pages (principles, glossary, building capabilities, extending the toolbox) follow the same rule. Where you give instances, prefer instances from more than one domain: "an order number, a claim number or a case number".

## Not on a page

- Elsa 3 shapes, figures from the analysed Elsa 3 setup, converter behaviour: those go on the page's mirror in `migrating-from-elsa-3/`.
- Gaps in the product and ideas for engine features: those go in `findings.md`.
- Class names, attributes, templates and other build detail: those go on `website/docs/solution/building-capabilities.md`, in Building and running.

## Keeping the guide current

The guide is canonical documentation: readers and their AI assistants build skills from it. It must say what Elsa 4 offers and how it works today.

- A change to a capability that a page names updates that page in the same pull request. `pages.json` lists the capabilities each page relies on.
- When the default host starts to run a capability, remove its *Not yet run by the default host* marker from every page and its row from `findings.md` section 1.
- Run `python tools/docs/best-practices/generate.py` after every change, and `--check` before you push.

