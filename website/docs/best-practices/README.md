# Best practices for modelling business processes

This guide helps you design business processes that coordinate systems, people and decisions. Such a process can take seconds or months. Each page takes one modelling problem, gives a pattern for it, and shows which Elsa 4 capability supports the pattern. If engineers must build a part in code, the page says what to ask for.

The guide is for the person who designs the process together with the business. You do not have to be a programmer. The [glossary](../glossary.md) explains the words.

One word is on almost every page: a **case** is one piece of work that the process carries out. Examples are one order, one repair and one permit request.

## Find your page

| You ask | Go to |
|---|---|
| Do we need a workflow for this? | [Decide whether to orchestrate](decide-whether-to-orchestrate.md) |
| Where does this process stop, and where does the next one begin? | [Set the boundaries of one process](set-the-boundaries.md) |
| Where do we start to draw? | [Build the model from the outcome](build-from-the-outcome.md) |
| Nobody can read our diagram. What now? | [Make the diagram readable](make-it-readable.md) |
| The toolbox does not have what we need. | [Ask for a building block](ask-for-a-building-block.md) |
| Our diagram is too large, or we have a copy per product. | [Split a large process](split-a-process.md) |
| The diagram is full of conditions. | [Keep decision rules out of the flow](keep-rules-out-of-the-flow.md) |
| A person must decide. | [Give work to people](give-work-to-people.md) |
| We need an answer from somebody outside the process. | [Communicate with others outside the process](communicate-with-others.md) |
| What if nobody answers? | [Wait with a deadline](wait-with-a-deadline.md) |
| Which check goes first? What can run side by side? | [Decide what goes first and what happens together](order-and-parallel-work.md) |
| We have ten thousand items to process. | [Process many items](process-many-items.md) |
| Which data does the process keep? | [Carry the right data](carry-the-right-data.md) |
| Is this an error, or an answer? | [Separate refusals, exceptions and failures](refusals-exceptions-failures.md) |
| Step 4 failed after step 3 took the money. | [Stay consistent across systems](stay-consistent.md) |
| Two processes change the same thing. | [Protect an item from concurrent change](protect-an-item.md) |
| The customer changes their mind. | [Plan for cancellation and changes of mind](cancel-and-change.md) |
| How do we know that the model is right? | [Prove the model with scenarios](prove-with-scenarios.md) |
| What must we be able to show later? | [Record evidence and measure results](evidence-and-measures.md) |
| We must change the process, and 300 cases are open. | [Change a process with open cases](change-with-open-cases.md) |

## Eight principles

If no page covers your situation, use these principles.

1. **Start from the outcome.** Name every way in which the process can end. Give the process one owner.
2. **Show business choices. Hide technical work.** A step belongs in the diagram if somebody in the business wants to discuss it.
3. **Write for the reader.** The clearest diagram wins, not the smallest one.
4. **Every wait has a way out.** The answer may never come. Decide now what happens then.
5. **A step has three answers: yes, no and "we do not know".** The third answer causes the most expensive mistakes.
6. **Put the step that you cannot undo as late as possible.** After it, allow only steps that succeed if you repeat them.
7. **Assume that a step can happen twice.** A repeat must do no harm.
8. **Assume that the process changes while cases are open.** Somebody's request is always halfway.

These principles are our choice. The pages give the reasons and the evidence.

## The pages

**Frame the process**

1. [Decide whether to orchestrate](decide-whether-to-orchestrate.md)
2. [Set the boundaries of one process](set-the-boundaries.md)

**Draw the process**

3. [Build the model from the outcome](build-from-the-outcome.md)
4. [Make the diagram readable](make-it-readable.md)
5. [Split a large process](split-a-process.md)
6. [Keep decision rules out of the flow](keep-rules-out-of-the-flow.md)

**Coordinate people, systems and time**

7. [Give work to people](give-work-to-people.md)
8. [Communicate with others outside the process](communicate-with-others.md)
9. [Wait with a deadline](wait-with-a-deadline.md)
10. [Decide what goes first and what happens together](order-and-parallel-work.md)
11. [Process many items](process-many-items.md)
12. [Carry the right data](carry-the-right-data.md)

**Act on what goes wrong**

13. [Separate refusals, exceptions and failures](refusals-exceptions-failures.md)
14. [Stay consistent across systems](stay-consistent.md)
15. [Protect an item from concurrent change](protect-an-item.md)
16. [Plan for cancellation and changes of mind](cancel-and-change.md)

**Keep it right over time**

17. [Prove the model with scenarios](prove-with-scenarios.md)
18. [Record evidence and measure results](evidence-and-measures.md)
19. [Change a process with open cases](change-with-open-cases.md)

**Get what is missing**

20. [Ask for a building block](ask-for-a-building-block.md)
21. [Catalogue of building blocks](building-blocks.md)

## How sure are we?

Every page tells how strong the support for its advice is. It uses four labels:

| Label | Meaning |
|---|---|
| **Measured** | Research measured the effect, or proved it for a stated model |
| **Defined** | A standard or an original paper defines it, or argues it. This does not show that it works better |
| **Established practice** | Experts or suppliers who do not depend on each other agree. Nobody measured it, as far as we know |
| **Our choice** | Our judgement. You can choose differently |

Research supports parts of how to *draw* a process. For how to *run* a process over time and across systems, there are clear definitions and strong arguments, but few measurements.

Know our interest too. This guide comes from the makers of a workflow engine. The page [Decide whether to orchestrate](decide-whether-to-orchestrate.md) also tells when you do not need one.

## Capabilities that the default host does not run yet

Some pages mark an Elsa 4 capability with this text: *Not yet run by the default host.* The page describes the capability as it is designed. The default host refuses it today. The page then gives a form that works today, or says that there is none.

## Related documentation

- [Reference](../reference/README.md): the activities, with their inputs, outcomes and limits.
- [Building and running](../solution/README.md): how the platform team builds, tests, secures and operates a solution.
