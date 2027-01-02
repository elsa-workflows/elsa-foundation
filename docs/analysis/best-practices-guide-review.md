# Review of the Elsa 4 best-practices guide

Date: 2026-12-29. Issue #6804, PR #6805. Reviewed after commit `d26de3e0df`, which removed Elsa 3 and migration from the guide.

**Status: closed on 2026-12-30.** Joey chose another base for the rewrite: the proposal of an independent researcher, who did not know this guide. The guide now has 19 pages and a start page. So the structure, the template and the sample page in this review are history. The errors and the evidence still count. File names below are the names before the rewrite.

The first version of this review judged the patterns mostly from general knowledge. An independent researcher then tested the practices against published evidence. The researcher did not see the guide or this review. The full report is [best-practices-evidence.md](best-practices-evidence.md). [What the evidence says](#what-the-evidence-says) gives the result.

## Conclusion

The guide does not serve its new purpose yet. The subjects are mostly right. The pages are not.

- **The modelling is the smallest part.** A page has about 1,800 words. "Problem" and "Practice" are about 17% of them. Designer steps, building blocks and capability lists are about 46%.
- **Nine of the 32 pages are not about orchestration.** They are about HTTP, access, mapping, configuration, storage, testing and operations.
- **Some patterns are wrong or incomplete.** The most important cases are undo, reservations and deadlines. See [Errors to correct](#errors-to-correct).
- **Important patterns are missing.** Examples are the point of no return and "the first answer wins". Others are withdrawal of a case, and the choice of who coordinates.

- **Most advice sounds more certain than it is.** No page gives a source. Some rules and numbers have no evidence, and a few go against it.

I propose 23 pages: keep 7, rewrite 13, add 3. Three pages merge into others, and nine move out.

## How I judged

For each page I asked three questions. Is it a modelling problem of orchestration? Is the pattern sound and complete? Can a person who models processes use it?

I read the guide pages, and compared the claims that carry a pattern with the source on this branch. I ran no workflow and did not open Studio. [What I did not verify](#what-i-did-not-verify) lists the rest.

## Errors to correct

These errors matter in any structure. The first five change the advice.

| # | Page | The page says | What is true | Evidence |
|---|---|---|---|---|
| 1 | `deadlines.md`, `findings.md` | Nothing lets the first of two paths cancel the other. So each path sets a variable and checks the variable of the other path | A reusable activity can do this today. Put the wait and the **Delay** on two paths, and end each with **Complete** and its own outcome. The first Complete ends the activity and cancels the rest | `docs/reference/complete-activity.md`, "Run-time semantics"; `Exit` in `engine/src/Model/NativeModel.cs` |
| 2 | `protect-an-entity.md` | "No path leaves the scope with the policy still reserved", with Release as the last step of the scope | If Release fails, the scope starts to undo. "Apply change" has no undo in the diagram. The process then reports "change not applied", but the change is there. A cancelled run also keeps the reservation until it expires | Scope contract, spec 250: a fault of the current step starts recovery |
| 3 | `undo-partial-work.md` | A scope undoes "exactly what completed" | A write that timed out may have happened. By design, the scope also undoes such a step. If the step has no undo, the scope waits for a person | Spec 251, FR-205 and FR-206 |
| 4 | `undo-partial-work.md` | A reusable activity that writes needs its own scope | That is not enough. If the activity completes and a later step fails, the outer scope cannot reach the work inside. The activity also needs an undo as a step of the outer scope | Spec 258, FR-305: work is handed over only up to the boundary of the reusable activity |
| 5 | `fail-and-reject.md`, `operate-and-recover.md`, `long-running-process.md` | A failure becomes a path only at the boundary of the process. If the run ended, the operator starts the case again | With the strategy Fault, one short outage in week five ends a six-week case. The operator cannot retry it. A long process must isolate risky work, or give "not available" a business path such as "try again tomorrow". The pages do not say this | Fault behaviour as given in the task; `RetryFailedItems` exists only on Bulk Dispatch Workflows |
| 6 | `wait-for-an-event.md` | Never draw a loop with a delay and a check | Correct when the other side can report. Some systems can only be asked. Then a slow loop with a limit is the right model | Established practice, asynchronous request and reply |
| 7 | `protect-an-entity.md`, `long-running-process.md` | Never hold a reservation during a wait | Too absolute. A business reservation with an end date is normal, such as a seat held during payment. A technical lock during a long wait is not. Expiry alone is also not safe: the system that owns the item must refuse a write from a late holder | *Sagas* (1987); Kleppmann (2016) |
| 8 | `audit-trail.md` | Put the recording and the write in one compensation scope | Then a failed recording undoes a correct business action. Usually the recording must be repeated until it succeeds | Follows from the scope contract |
| 9 | `process-many-items.md` | Lists the choices for many items | It omits **Retry failed items** and **Parallel For Each** (1 to 64 items at the same time) | `BulkDispatchWorkflows.cs`, `ParallelForEach.cs` |
| 10 | `decide.md` | Explains in "What Elsa 4 does for you" how the default host limits Evaluate Decision | The limit is real: the step needs an authenticated start. But the template forbids that text on the page. The reader must learn it once, in one short note | `DecisionRunner.cs` |

The engine also has a threshold on **Parallel**: it completes after N branches and cancels the rest. I found no control for it in the Studio source. The guide can name the "N of M" pattern, but must not promise that setting.

## What the evidence says

**No practice must go. But 20 of the 25 practices that the researcher tested need conditions.** Few have strong measured evidence. The guide must say so.

I checked the most important sources myself. I changed two results of the researcher. The evidence for reminders is weaker than the report said. One finding about error handlers is smaller than it sounded. The report marks both.

### Rules that are wrong or too absolute

| Subject | The rule today, or in the first draft of this review | What the evidence supports |
|---|---|---|
| Size of a diagram | Above about 50 steps, nobody can read a diagram | Larger models contain more errors. More than half of the models with 48 or more nodes had a formal error, in one notation. That is not a limit for reading. The other limits on the page have no source |
| Sub-processes | Split a large diagram into sub-processes | In the largest experiment (200 people), readers understood the flat diagram best. Split for reuse, ownership or a separate life, not only for size |
| Four eyes | A second approval is a second task | That is not enough. The second person makes less effort after seeing the first answer. In one experiment, a shared decision increased corruption. Let the second person judge first, without the first answer |
| Reservation | Give it an expiry | Expiry alone is not safe. The owning system must also check a version or a rising number at the write |
| Undo | Undo newest first | Only necessary where a later step depends on an earlier one. First try to finish forward |
| Timeout | Undo in both cases | First ask for the status, or repeat with the same key. An undo is safe only if a late write cannot arrive after it |
| Repeat until it succeeds | No limit | Retries can keep an overload alive. Give them a limit and growing pauses, then a person |
| Values after a wait | Read again the values that can have changed | Correct for current facts. But keep a dated copy of what was agreed, and of what a decision used |
| Deadline | Every wait has one | Decide for every wait what happens if nothing comes. The search found no trial that shows that escalation to a manager works |
| Technical history and audit trail | Keep them apart | Their readers and retention differ. No study shows that two stores are better |

### A label on each page

Each page gets one of these labels, its sources, and one line about the limits:

| Label | Meaning |
|---|---|
| **Measured** | Studies measured the effect |
| **Defined or argued** | A standard or an original paper supports it. It shows what can go wrong, not how often |
| **Established practice** | Experts and suppliers agree. Nobody has shown it |
| **Our convention** | A choice that we make, so that diagrams look the same |

A rule that goes against the evidence does not enter the guide. If a page has rules with different labels, each rule names its own.

| Page in the new structure | Label |
|---|---|
| Scope a process | Our convention |
| Draw a diagram people can read | Measured, for the direction only. Names of steps: opinions of 29 students. Names of outcomes: our convention |
| Build a process from sub-processes | Measured, with mixed results |
| Make a business decision | Established practice. The link to the rules: measured |
| Model variants of one process | Established practice |
| Hand a case to a person | Measured, for the second check and for blind trust in a computer. The rest: our convention |
| Tell failure from rejection | Established practice |
| Undo partial work | Defined or argued |
| Survive a repeated request | Defined or argued |
| Protect an item from concurrent change | Defined or argued |
| Wait for something outside | Established practice |
| Act when something takes too long | Established practice. Reminders: measured, for patients and taxpayers. Escalation: our convention |
| Let the first answer win | Defined or argued |
| Keep a process alive for months | Defined or argued |
| Let a case be withdrawn or corrected | Established practice |
| Do work in parallel | Established practice |
| Run a job over many items | Established practice. A limit on concurrency: measured |
| Choose who coordinates | Our convention |
| Hand work to another process | Established practice. That a version number alone is not enough: measured |
| Report the result | Defined or argued |
| Leave a business audit trail | Our convention |
| Measure the process | Established practice |
| Change a process with open cases | Defined or argued |

**A warning about bias.** Suppliers of workflow engines favour central coordination, and this guide comes from one. So the page "Choose who coordinates" must say that no good comparison exists.

## Verdict per page

"Keep" means that the pattern is right. The page still moves to the new template.

| Page | Verdict | Reason |
|---|---|---|
| `scope-a-process.md` | Keep | A real first step of modelling. Remove the tags, folders and reports |
| `readable-diagram.md` | Rewrite | The subject is right. The number limits have no source, except the one for 50 steps, and the page overstates that one |
| `compose.md` | Rewrite | The right question: sub-process or separate process. But a sub-process does not always make a diagram easier to understand |
| `carry-context.md` | Merge into `compose.md` | What a sub-process needs and returns is part of its boundary |
| `decide.md` | Keep | Routing apart from criteria is a core practice. Add: a direct link from the step to the rules, and a simple condition stays in the diagram |
| `validate-input.md` | Merge into `decide.md` | The modelling idea is small: a request that is not valid gets an answer, not a failure |
| `vary-per-product.md` | Rewrite | Real, but tied to insurance products. Make it about variants: country, customer group, channel |
| `people-in-the-process.md` | Keep | Strong page. Correct the four-eyes advice. Add delegation, and an answer that comes after withdrawal |
| `fail-and-reject.md` | Keep | The best idea of the guide. Correct error 5 |
| `undo-partial-work.md` | Rewrite | The centre of the new guide. See the sample below |
| `repeat-safely.md` | Rewrite | The pattern is sound. The page reads as an API contract |
| `protect-an-entity.md` | Rewrite | The example is wrong (error 2), and one rule is too absolute (error 7) |
| `wait-for-an-event.md` | Rewrite | The pattern is good, but settings hide it. Add late, early and double answers, and systems that can only be asked |
| `deadlines.md` | Rewrite | The central pattern is needlessly complex (error 1) |
| `parallel-work.md` | Rewrite | Covers only "wait for all". Half of the page is about variables and warnings |
| `process-many-items.md` | Keep | Trigger, selection and item process is a sound split. Correct error 9 |
| `long-running-process.md` | Rewrite | The problem is real. The answer is mostly persistence modes. Focus on facts that become out of date, and on failure isolation |
| `hand-off-between-domains.md` | Keep | A contract between processes is a core practice |
| `notify-the-caller.md` | Rewrite | The outer and inner process is a good pattern. It is more general than a caller |
| `change-a-running-process.md` | Rewrite | "What happens to open cases?" is the modelling question. Release steps move out |
| `keep-contracts-stable.md` | Merge into `change-a-running-process.md` | Compatible or breaking is the same question. The version table moves to the technical docs |
| `audit-trail.md` | Keep | Clear distinction between history and evidence. Keep Frans van Ek's contributions. Correct error 8 |
| `measure-the-process.md` | Rewrite | Milestones and business results are modelling. Dashboards and retention are not |
| `call-a-system.md` | Move out | A guide to one activity and to connectors. Its one modelling idea goes to `hand-off-between-domains.md` |
| `transform-data.md` | Move out | Mapping and scripts |
| `configuration.md` | Move out | Settings and pick lists |
| `payloads.md` | Move out | Storage, secrets and limits |
| `expose-http-api.md` | Move out | HTTP. "Answer now or later" goes to `notify-the-caller.md` |
| `control-access.md` | Move out | Access policy for the platform team |
| `caller-identity.md` | Move out | Mapping of claims for the platform team |
| `test-and-mock.md` | Move out | Test method and environments |
| `operate-and-recover.md` | Move out | Work of the operator. Failure isolation goes to `fail-and-reject.md` |

The other files:

| File | Verdict | Reason |
|---|---|---|
| `principles.md` | Rewrite | Nine principles are too many, and four are about building. Aim for six about modelling |
| `README.md` | Rewrite | Order by modelling problem. Make it a short page by hand |
| `extending-the-toolbox.md` | Move out | How to ask for technical components. Not a modelling practice |
| `review-checklist.md` | Delete | 383 checks. Nobody reviews with that. Replace it with one page of about 15 questions |
| `catalogue.json` | Delete | It copies building blocks and checks that disappear. Skills can read the pages |
| `findings.md` | Move out | An internal record in a public folder. Move it to `tools/docs/best-practices/` |
| `glossary.md` | Keep | Useful for all layers. Add the new terms, such as point of no return |

## What is missing

Three new pages:

1. **Let the first answer win.** Several things can happen, and the first decides the path. This includes "N of M answers". The literature calls it deferred choice. The capability is **Complete** in a reusable activity.
2. **Let a case be withdrawn or corrected.** A customer withdraws, or sends new facts, while the process runs. Which work stops, which work is undone, and until when is it possible?
3. **Choose who coordinates.** One process directs the others, or each reacts to events. The capabilities are **Dispatch Workflow** and **Publish Event**.

Other gaps go into existing pages:

- the point of no return, and steps that you repeat until they succeed: `undo-partial-work.md`;
- a visible intermediate state, such as "reserved": `protect-an-entity.md`;
- rework loops with a limit: `people-in-the-process.md`;
- a limit on the load of another system: `process-many-items.md`;
- a limit on retries, with growing pauses and then a person: `fail-and-reject.md`;
- a test of the failure paths, not only of the main path: `fail-and-reject.md`. In a study of 198 failures, a unit test could reproduce 77%;
- a limit on the number of reminders for one person: `deadlines.md`.

**Too narrow.** Almost every example is a policy or a claim. Use at least three domains, such as an order, a permit and a repair.

**Duplicated.** Repeat keys are on at least five pages. "Give every wait a deadline" is on at least four. "Dispatch and wait, then report" is on three. In the new structure, one page owns each subject, and the others link to it.

## Proposed structure

| Chapter | Pages |
|---|---|
| Shape the process | Scope a process · Draw a diagram people can read · Build a process from sub-processes |
| Route the work | Make a business decision · Model variants of one process · Hand a case to a person |
| Keep work consistent | Tell failure from rejection · Undo partial work · Survive a repeated request · Protect an item from concurrent change |
| Wait and react | Wait for something outside · Act when something takes too long · **Let the first answer win** · Keep a process alive for months · **Let a case be withdrawn or corrected** |
| Do more at once | Do work in parallel · Run a job over many items |
| Work with other processes | **Choose who coordinates** · Hand work to another process · Report the result |
| Learn and change | Leave a business audit trail · Measure the process · Change a process with open cases |

New pages are in bold. The total is 23.

## Proposed page template

The current template puts the product before the pattern. The reader meets "What Elsa 4 does for you" before the practice. The template also asks for the same advice up to four times: in "Practice", "Rules", "In the workflow" and "Checks".

| New section | Content |
|---|---|
| **Problem** | The business situation, and what goes wrong. No product names |
| **Pattern** | The solution as a business procedure, with one diagram. No product names |
| **Choose** | A small table, only when the reader has a real choice |
| **Model it in Elsa 4** | Which capability plays which part of the pattern. No clicks, no defaults. A link to the reference |
| **Pitfalls** | The mistakes that people make, and why they hurt |
| **Ask yourself** | Three to five questions, for the modeller and the reviewer |
| **Evidence** | The label, the sources, and what they do not show |

Aim for 700 to 1,000 words. The language rules of `TEMPLATE.md` stay as they are.

What happens to the current parts:

- **"Building blocks"**: remove. It is a request list for the platform team. If the pattern needs something from another system, say that in "Pattern".
- **"Checks"**: replace with "Ask yourself".
- **"Elsa 4 capabilities used"**: replace with "Model it in Elsa 4".
- **"Not yet run by the default host"**: keep the marker, once per page, beside the capability.
- **`generate.py`**: keep only the check of the sections and of the markers.
- **`pages.json`**: remove. The field `evidence` records where a problem was seen. That does not help a reader.

## Where the technical material goes

| Material | Home |
|---|---|
| Calls, mapping, configuration, payloads, HTTP | How-to pages for the workflow engineer, in `website/docs/studio/` |
| Access, caller identity, testing, operations, the toolbox | `website/docs/solution/` |
| Version and contract table | `website/docs/solution/` |
| Inputs, defaults and limits | `website/docs/reference/`, which is generated |

**Recommendation: keep `solution/` and `reference/`, but take them out of PR #6805.** Give them their own PR and merge it first.

- They do not depend on the new direction. The reference alone is 67 files with its generator.
- The guide links to the reference, so the reference must land first.
- One coupling must go: most of `building-capabilities.md` is generated from the "Building blocks" tables. Keep its hand-written part.
- I found no workflow in `.github` that runs the generators with `--check`. Without that, the reference becomes out of date.

## Sample page

The page below follows the proposed template. It would replace `undo-partial-work.md`. Its links are relative to this file.

---

# Undo partial work

## Problem

A customer places an order. The process reserves stock, authorises the payment and books the delivery. Each step changes a different system. No transaction covers all of them.

Then the delivery cannot be booked. The stock stays reserved, and the money stays blocked. No order exists, but the customer cannot use the money.

The simple answer is "report an error, and somebody repairs it". That person must know every system. That person must also know how far the process came.

## Pattern

**First try to finish. If you cannot, undo the completed work. Decide where the point of no return is: after it, only go forward.**

This pattern has the name *saga*. It has three kinds of step:

| Kind of step | When it fails | Example |
|---|---|---|
| **Can be undone** | Try again, or use another way. If that fails, undo the completed steps | Reserve stock. The undo releases it |
| **Point of no return** | Undo the steps before it | Collect the payment |
| **Must succeed** | Repeat it with growing pauses, up to a limit. Then a person completes it. Do not go back | Send the confirmation |

```mermaid
flowchart TB
    subgraph S[Can go back]
        direction TB
        A["Reserve stock<br/>undo: release stock"] --> B["Authorise payment<br/>undo: cancel authorisation"]
        B --> C["Book delivery<br/>undo: cancel booking"]
        C --> D["Collect payment<br/>point of no return"]
    end
    S -->|All steps completed| E[Send confirmation]
    E --> F([Order accepted])
    S -->|Work undone| G[Tell customer: order not possible]
    G --> H([Order not accepted])
```

Undo a step before the steps that it depends on. So "newest first" is the safe order. Steps that do not depend on each other can go in any order.

Five design rules make the pattern safe:

1. **An undo is a business action.** It does not erase the past. A cancelled booking stays visible, and it can cost money. Agree the undo with the owner of the system.
2. **Put the risk first.** Do the steps that often fail before the steps that are expensive to undo. Put a step that nobody can undo last. Use one point of no return. With two, the first can succeed and the second can fail.
3. **Every write and every undo is safe to repeat.** The same request with the same key has one effect. See [Survive a repeated request](../../website/docs/best-practices/stay-consistent.md).
4. **A timeout is an unknown result.** The other system did the work, did not do it, or will still do it. First ask for the status, or send the same request again with the same key.
5. **An undo is safe when the result is unknown.** It works when there is nothing to undo. After the undo, the other system refuses the original request if it arrives late.

Other processes can see the work before it is complete. So use a state that says so, such as "reserved" and not "sold".

## Choose

| Situation | Model |
|---|---|
| One system does all the writes | One step. Let that system use its own transaction |
| Failures are short, and each step can be repeated | Only repeat. You do not need an undo |
| Nobody may see a state in between | Not this pattern. Keep the writes in one system |
| Several systems, and each write has an undo | This pattern |
| A write has no undo | Make it the point of no return. If there are two, look for a "reserve" and "confirm" form of one of them |
| The writes do not depend on each other | No undo. Let each write succeed or fail alone |
| The undo needs judgement, such as a refund in part | A task for a person. See [Hand a case to a person and continue](../../website/docs/best-practices/give-work-to-people.md) |

## Model it in Elsa 4

Elsa 4 has a capability for this pattern: compensation.

| Part of the pattern | Capability |
|---|---|
| The steps that go back together | **[Compensation Scope](../../website/docs/reference/activities/compensation/compensation-scope.md)**. Each step in it can have a compensation, which is its undo. *Not yet run by the default host.* |
| All steps completed | The outcome **Done** |
| The work is undone | The outcome **Compensated**. Connect it to a business path |
| The business decides to go back, without a failure | **[Compensate](../../website/docs/reference/activities/compensation/compensate.md)**. *Not yet run by the default host.* |
| Completed steps must stay, whatever happens later | **[Confirm](../../website/docs/reference/activities/compensation/confirm.md)**. *Not yet run by the default host.* |

Make the point of no return the last step of the scope. Put the steps that must succeed after the scope, on the path **Done**. If you put them in the scope, their failure undoes good work.

A scope undoes a step in one of two cases. The step completed, or the step reported that its result is unknown. If a step with an unknown result has no undo, the scope waits for a person. If an undo fails, the scope tries again. After the last attempt, it also waits for a person.

Know three limits:

- **Cancel is not undo.** If an operator cancels the run, no undo runs.
- **A scope does not look inside a reusable activity.** Give the whole reusable activity an undo in the outer scope. Give it its own scope for a failure halfway.
- **The activity decides if a failed step runs again, and how often.** You do not draw that. Ask for it when a step must succeed. After the last attempt, the step faults. Decide who acts then.

### Until the default host runs compensation

Today you can design a scope in Studio, but you cannot publish it. You can model the same pattern with two workflows:

```mermaid
flowchart LR
    A["Dispatch 'Place order'<br/>and wait"] -->|Completed| B[Send confirmation]
    A -->|Faulted or Cancelled| P{Payment collected?}
    P -->|Yes| B
    P -->|No| C[Cancel booking]
    P -->|Not known| H[Task for a person]
    C --> D[Cancel authorisation]
    D --> E[Release stock]
    E --> F[Tell customer: order not possible]
    A -->|DispatchFailed| F
```

- The inner workflow does the writes and uses the incident strategy **Fault**. The outer workflow starts it with **[Dispatch Workflow](../../website/docs/reference/activities/runtime/dispatch-workflow.md)** and waits.
- The outer workflow does not know how far the inner workflow came. So it runs every undo, newest first. Each undo must accept that there is nothing to undo.
- Each undo finds its work by the order number, because a faulted run returns no result.
- The point of no return is the last step of the inner workflow. A fault does not tell if that step happened. So ask the payment system first, and undo only when the answer is no.
- With **DispatchFailed**, the inner workflow did not start. There is nothing to undo.

This form is weaker than a scope. If an undo fails, the outer run also stops, and a person must complete the work.

## Pitfalls

- **The undo is a path after one step.** Then the other steps have none. Draw the undo once, for the whole group.
- **A message goes out too early.** Nobody can take back a letter or an e-mail. Send it after the point of no return.
- **A timeout counts as "it did not happen".** Then a booking stays that nobody knows about.
- **The path "Compensated" ends in silence.** The customer still waits for an answer.
- **The undo removes more than its own step.** It must undo the change of this case only, not a later change by another person.

## Ask yourself

1. Where is the point of no return, and does the business agree?
2. What is the undo of each step before it? Who owns it?
3. What happens when a step times out and its result is unknown?
4. Who hears that the work was undone?
5. Who acts when an undo fails?

## Evidence

**Defined or argued.** The pattern has a clear definition and a long history. I found no study that measures how well it works in practice.

- H. Garcia-Molina and K. Salem, [*Sagas*](https://www.cs.princeton.edu/techreports/1987/070.pdf) (1987): the original paper. It defines the undo, its order, forward recovery, and repair by a person when an undo fails.
- A. Zhang and others, [*Global Scheduling for Flexible Transactions*](https://www.cerias.purdue.edu/assets/pdf/bibtex_archive/2001-104.pdf) (2001): the order of steps that can be undone, the point of no return, and steps that can be repeated.
- OMG, [*BPMN 2.0*](https://www.omg.org/spec/BPMN/2.0/PDF): the standard. Undo runs in reverse order, except where steps do not depend on each other.
- Microsoft, [*Saga*](https://learn.microsoft.com/en-us/azure/architecture/patterns/saga) and [*Compensating Transaction*](https://learn.microsoft.com/en-us/azure/architecture/patterns/compensating-transaction): guidance from a supplier. It says when the pattern does not fit.

---

End of the sample.

### Notes on the sample

- The scope behaviour is the design in specs 250, 251 and 258. The activities themselves only throw today (`CompensationScope.Unavailable`). Issue #6855 to run them is open, without a milestone.
- The form with two workflows follows from the outcomes of Dispatch Workflow. I did not run it. Try it on a host before you publish the page.
- The first draft had errors that the evidence shows. It undid work at once after a timeout, and it repeated steps without a limit.
- The page is longer than the target, because of the temporary form and the sources. That part goes when #6855 lands.

## What I did not verify

- I ran nothing: no workflow, no host and no Studio session.
- Error 1 rests on the reference document, the engine code and one engine check. The check `graph-exit` in `engine/tests/Model/Checks/GraphChecks.cs` shows that a **Complete** in one branch removes the **Event** wait in another. No test uses a **Delay** as the other side.
- "No control in Studio" for First Wins and for the threshold of Parallel rests on a search of the Studio source.
- I did not check the claims of the nine pages that move out. Check them when they move. This includes size limits, status codes, permissions and how long the host keeps a start key.
- I did not check the statements in `findings.md` section 6. The guide already marks them as not tried.
- I did not check every page of the generated reference.

- One researcher did the evidence search in one session. "No evidence found" does not prove that there is none.
- Some sources were open to us only as an abstract, such as the largest experiment on sub-processes. The report marks each one. Read those sources in full before a page cites them.
- Studies about diagrams use mostly students and small models. They measure reading, not fewer failures in production.

## Sources

The evidence report lists all sources, how each was read, and what each does not show. No text is copied.

I checked these against the source itself: *Sagas*; BPMN 2.0; Mendling and others (2007); Yuan and others (2014); Kleppmann (2016); Rinderle and others (2003); Koyama and others (2020); Cymek (2024); Schikora (2011); Serbout and Pautasso (2024); Zhang and others (2001); and the two Microsoft pages. I checked these only in their abstract: Turetken and others (2020), the Cochrane review of reminders (2013), Ancker and others (2017).

The background analysis outside the repository showed which problems are real. It did not decide the structure, and nothing from it is quoted here.

## Decisions for Joey

1. **Do you approve the new structure and template?** 23 pages in seven chapters, with nine technical pages moved out. Each page shows its label and its sources, also when the label is "Our convention". I recommend yes. All other work depends on it.
2. **How does the guide present a capability that the default host refuses today?** This decides the centre of the guide, because compensation is one. I recommend: teach the pattern, mark the capability once, and give a form that works today. The alternatives are to mark it without a form for today, or to hold the page until #6855 lands.
3. **Do `solution/` and `reference/` get their own PR, before the guide?** I recommend yes.
