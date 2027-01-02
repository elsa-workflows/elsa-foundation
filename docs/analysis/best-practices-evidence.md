# Evidence for and against 25 workflow-modelling practices

Date: 2026-12-29. Issue #6804. This report belongs to the [review of the best-practices guide](best-practices-guide-review.md).

An independent AI research agent wrote it. The agent did not read the guide or the review.

**Corrections after a check of the key sources by the author of the review:**
- *Practice 14:* the grade for reminders is B, not A. The Cochrane review calls its own evidence low to moderate in quality.
- *Practice 8:* handlers that caught too much caused 8% of the 48 catastrophic failures in Yuan and others. Errors that were ignored caused 25%.
- *Practice 7:* the full text of Koyama and others, and of Cymek (2024), was read in part. The full text agrees with the report. In Koyama, one of three good studies found fewer errors with a double check.

## How to read this

**Grades.** A = several independent empirical studies or a formal proof. B = one good empirical study, or a standard or original paper that directly supports it. C = consistent expert or vendor consensus without empirical proof. D = opinion or no evidence. X = contradicted. A practice with separable claims gets a grade per claim.

**How each source was read**
- **[text]**: I extracted the document text and read the relevant passages directly. Not cover to cover.
- **[page]**: I opened the page and read it, or read a tool-generated summary of it. Details could be lost in a summary.
- **[abstract]**: I opened a record with only the abstract (or a summary of it).
- **[listing]**: not opened. I saw it only in search results, or as described by another source. Check before citing.

**Three limits that apply throughout**
1. Process-model studies mostly use students, small models and short question sets. They measure reading a diagram. They do not measure fewer production incidents or better business results.
2. Most distributed-systems support is argument and definition, not field measurement. It shows what *can* go wrong, not how often.
3. This was one researcher working for one session. "No evidence found" means not found here, not proven absent.

---

## Shape

### 1. Scope by business trigger and end results before drawing
- **Supported statement:** Agree on what starts the process, which end results count and what is outside it, before detailing the flow. This is a sensible working method, not a proven one.
- **Grade: C. Verdict: present as a convention.**
- **Sources:**
  - Practitioner material (SIPOC guides, training decks) consistently says to do this. [listing]
  - Mendling, Reijers, van der Aalst (2010), *Seven process modeling guidelines (7PMG)*, Information and Software Technology 52(2). https://www.vdaalst.com/publications/p574.pdf Peer-reviewed synthesis. [text] It recommends one start and one end event because more of them go with more errors.
- **Counter-evidence and limits:** I found no study comparing scoped with unscoped modelling. 7PMG states that it does not say what should go into a model. Its one-end advice is in tension with "one end per business result"; I found nothing that resolves this. Exploratory or case-like work may not have known end results.

### 2. Keep a diagram small; split above some size
- **Supported statement:** Larger and more tangled models contain more formal errors and are often harder to read. Treat about 50 elements as a prompt to review the model, not as a limit. Fix structure (branching, unmatched joins, OR-joins) as well as size.
- **Grade: A for the direction; B for any number. Verdict: keep with conditions.**
- **Sources:**
  - Mendling, Neumann, van der Aalst (2007), *Understanding the Occurrence of Errors in Process Models Based on Metrics*, OTM. https://www.vdaalst.com/publications/p422.pdf Empirical, 2,003 practitioner EPC models. [text] 10.7% of the models had at least one formal error. Among models with **at least 48 nodes**, more than half had an error. The final prediction function used structural measures and was right for 90% of 113 other models.
  - 7PMG (above) turns this into "decompose above 50 elements". [text]
  - Dikici, Turetken, Demirörs (2018), *Factors influencing the understandability of process models: a systematic literature review*, IST 93. https://pure.tue.nl/ws/portalfiles/portal/78851660/2017_IST_Dikici_Turetken_AuthorVersion.pdf 45 publications. [text] Size, gateway complexity and connectivity reduced understanding in several studies. Good layout helped in three related papers.
  - Mendling, Sánchez-González, García, La Rosa (2012), *Thresholds for error probability measures*, JSS 85(5). https://doi.org/10.1016/j.jss.2012.01.017 [listing] Derives thresholds from 2,000 models, tests them on 429. I could not see the values.
- **Which properties matter:**

| Property | What I found |
|---|---|
| Size | More errors, lower understanding. Correlation, not proof of cause |
| Gateway number, degree and mix | Lower understanding in a controlled experiment; more errors |
| Structure (matched split and join) | Fewer errors. For reading: one study positive if it adds no gateways, one found no effect |
| Nesting depth | Worse understanding in one state-diagram study |
| Line crossings | Reported as the most harmful layout factor in general graph research [listing] |
| Layout quality | Helped, but tested on UML diagrams |
| Flow direction | No significant difference (see below) |

  - Figl, Strembeck (2015), *Findings from an Experiment on Flow Direction of Business Process Models*, EMISA. https://nm.wu-wien.ac.at/nm/strembeck/publications/emisa15.pdf 44 students. [text] No significant effect of direction on accuracy, time or ease of use. With 4 to 6 people per cell, a small effect could be missed.
- **Limits:** "50 elements means a 50% error chance" is a misreading. The figure covers *all models of at least* 48 nodes, in one notation, counting formal faults such as deadlocks. A tool that prevents those faults changes the picture. Three UML studies found no link between structural complexity and understanding.

### 3. Verb + object for steps; outcomes in business words
- **Supported statement:** Use one naming style. Verb + object is the best-supported choice for steps. Business wording for outcomes is a reasonable convention.
- **Grade: B for steps (perception only); D for outcomes. Verdict: present as a convention.**
- **Sources:**
  - 7PMG [text] reports the underlying experiment: 29 postgraduate students judged verb-object labels less ambiguous and more useful than other styles.
  - Mendling, Reijers (2008), *The Impact of Activity Labeling Styles on Process Model Quality*, SIGSAND-Europe. https://dl.gi.de/handle/20.500.12116/21458 [abstract] Same conclusion from a survey.
- **Counter-evidence and limits:** These are opinions about labels, not measured comprehension. The two sources come from the same group and may share data. Readers answered *structural* questions faster and better when text labels were replaced with letters (Dikici review [text]). That does not argue against labels; it shows that reading text costs effort. I found no study on outcome names.

### 4. Use sub-processes to improve understanding
- **Supported statement:** Do not assume that a sub-process helps the reader. It hides detail, which helps with questions inside one part. It also splits attention, which hurts when the answer spans parts. Use one for reuse, ownership, a separate lifecycle or a self-contained part. Keep a flat view available.
- **Grade: X as a general claim; B for the conditional version. Verdict: keep with conditions.**
- **Sources:**
  - Turetken, Dikici, Vanderfeesten, Rompen, Demirörs (2020), *The Influence of Using Collapsed Sub-processes and Groups on the Understandability of Business Process Models*, BISE 62(2). https://gcris.iyte.edu.tr/handle/11147/8849?mode=full Experiments, 60 practitioners and 140 students, two large real BPMN models. [abstract] **Flattened models were understood best**, with or without visual groups.
  - Reijers, Mendling, Dijkman (2011), Information Systems 36. https://doi.org/10.1016/j.is.2011.03.003 28 consultants. Described in the Dikici review [text]. No difference for one model; sub-processes helped for the other.
  - Zugal and others: a small study (9 people) found less perceived effort but no better answers. Described in the Dikici review [text].
- **Limits:** The largest study used separately viewed sub-processes and also found an effect of paper against screen. Expandable in-place sub-processes may behave differently. **Practices 2 and 4 conflict:** splitting a large model may reduce errors yet make the whole harder to follow. Tell readers so.

### 5. One configurable process rather than a copy per variant
- **Supported statement:** This is a trade-off. Copies drift apart. A combined model grows and gets harder to change. Share what is truly common and vary at a few named points. Separate variants whose flow, owner or pace of change differs.
- **Grade: C; the "rather than" is not established. Verdict: keep with conditions.**
- **Sources:**
  - La Rosa, van der Aalst, Dumas, Milani (2017), *Business Process Variability Modeling: A Survey*, ACM Computing Surveys 50(1). https://kodu.ut.ee/~dumas/pubs/VariabilitySurvey.pdf [text] States both costs: duplication on one side, highly complex consolidated models on the other. Says comparative evidence with end users is lacking.
  - Döhring, Reijers, Smirnov (2014), *Configuration vs. adaptation for business process variant maintenance*, Information Systems 39. https://search.isc.ac/inventory/10/1230363.htm [abstract] A base model with modular adaptations did better than one model holding all variants. It did not test separate copies.
  - Juergens and others (2009), *Do Code Clones Matter?*, ICSE. https://arxiv.org/abs/1701.05472 [abstract] In source code, inconsistent changes to copies are frequent and cause many faults. An analogy, not process evidence.
- **Limits:** No study found that compares one configurable process with a copy per variant over time.

---

## Route

### 6. Decision criteria in tables, not in the flow
- **Supported statement:** Move criteria out of the flow when they are numerous, combined, reused or changed on their own schedule. Always give the reader a direct link from the decision step to the rule. Keep a simple condition in the flow.
- **Grade: C for separation; B that the link matters. Verdict: keep with conditions.**
- **Sources:**
  - Wang, Chen, Indulska, Sadiq, Weber (2022), *Business process and rule integration approaches*, Information Systems 104. https://eld.bl.uk/catalog/100147413683_0x000001 Eye-tracking experiment. [abstract] **Linked rules beat separately modelled rules** on understanding, speed and mental effort.
  - Wang and others (2017), BPM conference. https://orbit.dtu.dk/en/publications/effect-of-linked-rules-on-business-process-model-understanding/ [listing] Linked rules: faster, less effort, only partly more accurate.
  - Huysmans and others (2011), *An empirical evaluation of the comprehensibility of decision table, tree and rule based predictive models*, Decision Support Systems 51. https://doi.org/10.1016/j.dss.2010.12.003 [listing] Tables did better than trees and rule lists. Tested on prediction models, not workflows.
- **Counter-evidence and limits:** No controlled comparison of a decision table with gateways was found. "The flow shows only the question and the answers" goes further than the evidence and, without a link, against it.

### 7. Human tasks for judgement; show reason and evidence; second check
- **Supported statement:** Use people where a rule cannot decide or the law requires a person. Show the evidence, but do not count on an explanation to prevent blind acceptance. A second check helps mainly when the second person judges **independently, without seeing the first answer**, and differences are resolved explicitly.
- **Grade: D for "reserve for judgement"; B, mixed, for showing reasons; B for a blinded second check; X for "a second check works by itself". Verdict: keep with conditions.**
- **Second check:**
  - Koyama, Maddox, Li, Bucknall, Westbrook (2020), *Effectiveness of double checking to reduce medication administration errors*, BMJ Quality & Safety 29(7). https://pmc.ncbi.nlm.nih.gov/articles/PMC7362775 Systematic review. [abstract] **Insufficient evidence** that double checking beats single checking. Most studies did not measure whether checks were independent.
  - Cymek, Manzey (2022), *Sequential human redundancy*, J. Exp. Psychology: Applied 28(4). [abstract, via Europe PMC] Blinded: no loafing, near-perfect team result. Not blinded: the second checker made much less effort, **yet the pair still beat one checker**.
  - Cymek (2024), Scientific Reports 14, 23003. https://www.ncbi.nlm.nih.gov/pmc/articles/PMC11450219/ [abstract] Same pattern in two further experiments.
  - Cymek, Jahn, Manzey, *Monitoring and cross-checking automation: Do four eyes see more than two?* https://depositonce.tu-berlin.de//handle/11303/6811 36 people. [abstract] When monitoring automation, two people together checked no more than one alone.
  - Schikora (2011), *Bringing the Four-Eyes-Principle to the Lab*, Munich Discussion Paper 2011-3. https://epub.ub.uni-muenchen.de/12160/1/The4EP_Schikora.pdf 192 participants. [text] **Joint decisions increased corrupt behaviour.** A later paper reports the opposite in a design with intermediaries [listing].
  - Reviews of breast-screening found that double reading with arbitration finds more cancers [listing]. This is the best sign that independent checks can work.
- **Automation bias:**
  - Goddard, Roudsari, Wyatt (2012), *Automation bias: a systematic review*, JAMIA 19(1). https://academic.oup.com/jamia/article/19/1/121/732254 74 studies. [abstract] Workload and time pressure affect it. Training, accountability and giving information rather than a recommendation are listed as mitigators.
  - Buçinca, Malaya, Gajos (2021), *To Trust or to Think*, CSCW. https://arxiv.org/abs/2102.09692 199 people. [abstract] Making people think first reduced over-reliance more than explanations did. People liked it less.
  - Vasconcelos and others (2023), *Explanations Can Reduce Overreliance*, CSCW. https://arxiv.org/abs/2212.06823 731 people. [abstract] Explanations help when they make checking cheaper.
  - EU AI Act, Article 14. https://ai-act-service-desk.ec.europa.eu/en/ai-act/article-14 Law. [page] Names automation bias for high-risk systems. Requires two separate verifications only for certain biometric identification.
- **Limits:** Separation of duties can also be a legal or anti-fraud control. That is a valid reason for a second person, apart from error detection.

---

## Consistency

### 8. Rejection is a business path; technical failure is an exception at one boundary
- **Supported statement:** Model an expected negative answer as a normal outcome. Keep technical failure handling out of the main flow. Use a shared boundary as the **default**, with specific handling where the response differs. Do not catch everything in one handler.
- **Grade: C for the distinction; "one boundary" is too absolute. Verdict: keep with conditions.**
- **Sources:**
  - Russell, van der Aalst, ter Hofstede (2006), *Workflow Exception Patterns*, CAiSE. https://www.vdaalst.com/publications/p325.pdf [text] Keeps handling separate so the model is not overburdened, stated as a **premise**, not a result. Handlers can sit on a task, scope or process, and the more specific one wins.
  - BPMN 2.0, OMG. https://www.omg.org/spec/BPMN/2.0/PDF Standard. [text] An error interrupts; an escalation is non-critical and work continues.
- **Counter-evidence:** Yuan and others (2014), *Simple Testing Can Prevent Most Critical Failures*, OSDI. https://www.eecg.utoronto.ca/~stumm/Papers/Yuan-OSDI-14.pdf 198 failures in five systems. [text] **92% of catastrophic failures came from wrong handling of signalled errors.** Handlers that caught too broadly caused 8% of them (corrected). These were data systems, not workflows.
- **Limits:** The same fact can be either type: "credit service down" may be a business path if there is a manual fallback.

### 9. Saga: compensation, newest first, one pivot, then retry
- **Supported statement:** When steps commit separately, plan recovery for each step that needs it. Prefer finishing forward (retry, alternative) before undoing. Undo in reverse order **where a later step depends on an earlier one**; independent steps can be undone in any order or in parallel. Put irreversible steps as late as possible. After the first one, every remaining route must be able to finish. Handle the lack of isolation explicitly.
- **Grade: B. Verdict: keep with conditions.**
- **Sources:**
  - Garcia-Molina, Salem (1987), *Sagas*, SIGMOD; read as Princeton TR-070-87. https://www.cs.princeton.edu/techreports/1987/070.pdf Original paper. [text, selected pages] Defines compensation in reverse order for a sequence. For parallel sagas, only order within a branch and the forks and joins constrain it. A compensation restores meaning, not the old state.
  - Zhang, Nodine, Bhargava (2001), *Global Scheduling for Flexible Transactions in Heterogeneous Distributed Database Systems*, IEEE TKDE. https://www.cerias.purdue.edu/assets/pdf/bibtex_archive/2001-104.pdf [text] Defines compensatable, retriable and pivot steps.
  - Microsoft, *Compensating Transaction* and *Saga* patterns. https://learn.microsoft.com/en-us/azure/architecture/patterns/compensating-transaction and https://learn.microsoft.com/en-us/azure/architecture/patterns/saga **Vendor.** [page]
- **The questions asked:**
  - *Is reverse order required?* No. It is the default in BPMN, which allows concurrency where no dependency exists [text]. Microsoft says exact reverse order may be unnecessary, for example to repair the most sensitive store first.
  - *Does each step need a compensation?* No. Reads, the last step and steps after the pivot do not.
  - *More than one pivot?* The basic model allows **at most one**. Zhang and others say it can be extended with alternative routes. My inference: a second irreversible step is acceptable only if a route that is sure to finish exists when it fails. I could not open the papers that work this out.
  - *Isolation?* Not provided. Other sagas can see partial results: lost updates, dirty reads and non-repeatable reads. Countermeasures include a "pending" status, re-reading, versions and order-independent updates.
  - *When wrong?* When temporary inconsistency is unacceptable, when no real undo exists, when one local transaction would do, or when retry alone is enough.
- **Limits:** Compensation can fail. The original paper already names manual repair as a practical answer, so "repeat until they succeed" needs a human route. No field study of saga outcomes was found.

### 10. A timeout is an unknown result
- **Supported statement:** After a timeout the action may have happened, may not have, or may still happen. Query the status, or retry with the same idempotency key. Compensate only if the undo is safe when the action did not happen **or arrives later**.
- **Grade: B. Verdict: keep; correct "compensate or query".**
- **Sources:**
  - Waldo and others (1994), *A Note on Distributed Computing*. https://dthain.github.io/distsys-fa21/papers/Waldo1997_Chapter_ANoteOnDistributedComputing.pdf Original paper. [text] Partial failure forces programs to deal with indeterminacy.
  - RFC 9110, section 9.2.2. https://www.rfc-editor.org/rfc/rfc9110.html Standard. [page] Do not automatically retry a non-idempotent request unless you know it is safe or can tell that the first was never applied.
  - Amazon, *Challenges with distributed systems*. https://builder.aws.com/content/3F08f7GPFiZMCgXD8gny6OjxR0Z/challenges-with-distributed-systems **Vendor.** [page] A timeout leaves the result unknown.
- **A trap:** In BPMN, compensating an activity that did not complete does nothing [text]. A timed-out step may therefore get no undo unless it is modelled.
- **Limits:** An expired *business* deadline (nobody answered) is a known fact, not an unknown result. Keep the two apart.

### 11. Every repeatable write has an idempotency key, with one effect
- **Supported statement:** Any write that may be repeated must be safe to repeat. Use a naturally idempotent operation, or a key that the **receiver** stores together with the effect. Keep the key the same across retries.
- **Grade: B. Verdict: keep with conditions ("every" is too absolute).**
- **Sources:**
  - Helland (2007), *Life beyond Distributed Transactions*, CIDR. https://ics.uci.edu/~cs223/papers/cidr07p15 Argued paper. [text] Delivery is at least once in practice. Some messages are naturally idempotent; for others the receiver must remember.
  - IETF draft, *The Idempotency-Key HTTP Header Field*, version 09, November 2026. https://datatracker.ietf.org/doc/draft-ietf-httpapi-idempotency-key-header/ **Draft, not a standard.** [page] Do not reuse a key with a different payload. Publish an expiry policy. A retry during processing gets a conflict.
- **Limits:** A key does nothing if the receiver ignores it, forgets it too early, or stores it separately from the effect. "One effect" holds within the key's retention period, not for ever. A process that waits months can outlive the key.

### 12. A reservation that expires
- **Supported statement:** Use a reservation when conflicts are likely or costly. **Expiry alone is not safe:** the old holder may still act. The protected system must reject a late holder, by a version or an increasing token checked at the write. Otherwise use a version check with no reservation.
- **Grade: B for the corrected version; X for expiry alone. Verdict: keep with conditions.**
- **Sources:**
  - Kleppmann (2016), *How to do distributed locking*. https://martin.kleppmann.com/2016/02/08/how-to-do-distributed-locking.html Expert article. [page] A paused client can write after its lease expired. Checking just before the write does not close the gap; a fencing token does.
  - Agrawal, Carey, Livny (1987), *Concurrency Control Performance Modeling*, ACM TODS 12(4). https://web.eecs.umich.edu/~jag/eecs584/papers/acl.pdf Simulation. [text] Locking won when resources were busy. **Optimistic control won with low use and long think times.**
  - Tang and others (2022), *Ad Hoc Transactions in Web Applications*, SIGMOD. https://doi.org/10.1145/3514221.3526120 [listing] 53 of 91 hand-made coordination cases in eight applications had correctness problems.
  - *Optimistic Offline Lock*. https://www.martinfowler.com/eaaCatalog/optimisticOfflineLock.html Book pattern. [page] Suits rare conflicts.
- **During a long wait:** A technical lock held for days is what sagas were designed to avoid [text]. A **business** reservation (a held seat or offer) with an agreed end date is acceptable. It has a cost: others are refused.

---

## Wait and react

### 13. Event or callback over polling
- **Supported statement:** Prefer a callback when quick reaction matters, events are rare and the sender delivers reliably. Prefer polling when no callback can be received, when many changes can be read at once, or when a delay is harmless. For important waits, combine a callback with an occasional status check.
- **Grade: C; B that slow polling causes delay. Verdict: keep with conditions.**
- **Sources:**
  - Mi, Qian, Zhang, Wang (2017), *An Empirical Characterization of IFTTT*, IMC. https://www-users.cse.umn.edu/~fengqian/paper/ifttt_imc17.pdf Measurement. [text] The polling interval caused delays of usually 1 to 2 minutes and up to 15. Polling every second removed most of it.
  - Microsoft, *Asynchronous Request-Reply*. https://learn.microsoft.com/en-us/azure/architecture/patterns/asynchronous-request-reply **Vendor.** [page] Polling fits when callbacks are blocked or add too much complexity.
- **Do not use:** "98.5% of polls are wasted" and "66 times more load". Vendor blogs repeat them, attribute them differently, and I found no original study.
- **Limits:** For a process of days, a one-minute delay rarely matters. A lost callback with no fallback waits for ever.

### 14. Every wait has a deadline with a consequence
- **Supported statement:** Decide for each wait what happens if nothing arrives. Often that is a deadline. Sometimes it is a deliberate open wait that someone monitors. Send few, timely reminders. Treat escalation as an unproven choice that moves work and has a cost.
- **Grade: C for "every wait"; B that reminders can work in general (corrected); D for escalation in workflows. Verdict: keep with conditions.**
- **Sources:**
  - Gurol-Urganci and others (2013), *Mobile phone messaging reminders for attendance at healthcare appointments*, Cochrane. https://pubmed.ncbi.nlm.nih.gov/24310741/ 8 trials, 6,615 people. [abstract, via Europe PMC] Attendance 78.6% with a text and 67.8% without.
  - Gillitzer, Sinning (2018), *Nudging Businesses to Pay Their Taxes: Does Timing Matter?*, IZA DP 11599. https://docs.iza.org/dp11599.pdf Field experiment. [abstract] A reminder raised payment by about 25 points. Earlier letters brought faster payment, not more payment.
  - Ancker and others (2017), *Effects of workload, work complexity, and repeated alerts on alert fatigue*, BMC Med Inform Decis Mak. https://pmc.ncbi.nlm.nih.gov/articles/PMC5387195 112 clinicians. [abstract] Acceptance fell 30% for each extra reminder in one encounter.
  - van der Aalst, Rosemann, Dumas (2007), *Deadline-based escalation in process-aware information systems*, Decision Support Systems 43(2). https://www.vdaalst.com/publications/p362.pdf [text] A **simulation**: more staff and simpler steps restored flow times in a peak. Raising one case's priority can make others late.
- **Counter-evidence:** Scartascini, Zamora (2021), IDB working paper 1218. https://publications.iadb.org/en/do-civil-servants-respond-behavioral-interventions-field-experiment [listing] A clearer deadline notice to civil servants moved responses to the deadline date and had only a modest net effect.
- **Limits:** The reminder trials concern patients and taxpayers, not staff with a task list. No trial of escalation to a manager was found.

### 15. A race: first event decides, others are cancelled; N of M
- **Supported statement:** When one of several events may decide, model it as one choice so only one path continues. Say what happens to late events. Cancelling a wait is safe; cancelling *started work* may need compensation. For N of M, state whether the rest are cancelled or ignored.
- **Grade: B for the definition; no outcome evidence. Verdict: keep with conditions.**
- **Sources:**
  - BPMN 2.0 [text] describes the event-based gateway as a race in which the first event wins and the other paths are no longer valid.
  - Workflow Patterns (Russell and others), as reproduced by a vendor. https://docs.tibco.com/pub/amx-bpm/4.3.1/doc/html/bpmhelp/GUID-781A0624-4DF4-4E64-A8C1-668BAEC2F808.html [listing] Deferred choice, cancelling discriminator and cancelling partial join are **different patterns** from the non-cancelling forms.
- **Limits:** "Others are cancelled" is one option, not the rule. Two events close together can both be true: a payment may arrive just after the deadline.

### 16. Keep references and re-read after a wait
- **Supported statement:** Re-read facts that must be **current** when you act. Keep a dated or versioned copy of facts that must stay **as they were**: what was agreed, what a decision was based on, what was sent. State which type each fact is.
- **Grade: B for the distinction (argued paper). Verdict: keep with conditions.**
- **Sources:**
  - Helland (2005), *Data on the Outside versus Data on the Inside*, CIDR. https://www.cidrdb.org/cidr2005/papers/P12.pdf Argued paper. [text] Data received from another service is always from the past. Versioned data is stable and is right for historic records.
  - Microsoft *Saga* [page] lists re-reading before an update as a countermeasure.
- **When a snapshot is correct:** agreed price or terms, evidence for a decision, audit, a rule version in force on a date, or a source that may delete or overwrite.
- **Limits:** Re-reading does not remove the race; the fact can change between the read and the write. Combine it with a version check (RFC 9110 If-Match, [page]). Re-reading also makes the process depend on the source being available.

### 17. Model withdrawal and correction explicitly
- **Supported statement:** Decide until when a case can be withdrawn or corrected, what is undone, and who is told. Model this where it is likely or costly. Leave the rest to a general manual route.
- **Grade: C. Verdict: keep with conditions.**
- **Sources:** *Workflow Exception Patterns* [text] lists external triggers and constraint violations as types of expected exception, with handling at case level. In its 2006 survey of products, only deadline expiry was widely supported. Microsoft *Asynchronous Request-Reply* [page] advises a cancel operation and a decision about partial undo.
- **Limits:** No study of outcomes was found. Modelling every correction conflicts with keeping models small.

---

## Volume

### 18. Independent steps in parallel, with an explicit join
- **Supported statement:** Run steps in parallel when they are truly independent, waiting time matters, and doing unneeded work is acceptable. The gain is limited by the slowest branch. Decide what the join does if a branch fails or is never started.
- **Grade: A for the "slowest branch" limit (arithmetic); C for the advice. Verdict: keep with conditions.**
- **Sources:**
  - Dean, Barroso (2013), *The Tail at Scale*, CACM; read through a summary. https://blog.acolyer.org/2015/01/15/the-tail-at-scale/ [page, secondary] If each of 100 calls is slow 1% of the time, 63% of requests that wait for all are slow.
  - *Sagas* [text]: recovery is more complicated with parallel branches.
  - 7PMG [text]: matched splits and joins go with fewer errors.
  - Added later, on 2026-12-30: van der Aalst (2001), *Re-engineering knock-out processes*, Decision Support Systems 30. https://www.vdaalst.com/publications/p119.pdf [text] Proposition 1 proves the order of checks with the least work, for independent checks by the same resources. Proposition 5 proves that two checks in parallel cost more work, if the other check still runs after a "no". Heuristic 6 argues, without a proof, when parallel checks help much: different resources, similar durations, few refusals, no overload and little time to synchronise.
- **No benefit or added risk:** the same person does both; the branches compete for one resource; an early "no" would have made the other step unnecessary; the branches write the same data.
- **Limits:** No controlled evidence on parallel redesign of office processes was found. A claim that parallelism is harder to understand was **not** supported: in one study of 199 students, questions on order and concurrency were easier than on repetition and exclusiveness [listing].

### 19. One instance per item, isolated failure, bounded concurrency
- **Supported statement:** Use an instance per item when items need their own waiting, retry, history or people. For short, uniform items, a batch is simpler and cheaper. **Always bound concurrency,** on the shared resource and not only per batch. Track completion of the whole set.
- **Grade: B for bounded concurrency; C for one instance per item. Verdict: keep with conditions.**
- **Sources:**
  - Agrawal and others (1987) [text]: beyond a certain level of concurrency, throughput collapses under both locking and optimistic control.
  - Schroeder and others (2006), *How to determine a good multi-programming level for external scheduling*, ICDE. https://www.cs.cmu.edu/~harchol/Papers/icde06.pdf Experiments. [abstract] Too low a limit wastes capacity. The right value depends on the workload.
  - Huang and others (2022), *Metastable Failures in the Wild*, OSDI, authors' summary. https://www.usenix.org/publications/loginonline/metastable-failures-wild [page] In more than half of the 21 incidents, **retries kept the overload going** after its cause was gone.
- **Limits:** No comparison of an instance per item with a loop was found. "Isolated failure" is wrong when the set must succeed as a whole.

---

## Between processes

### 20. Orchestration for one owner, choreography for independent parties
- **Supported statement:** A reasonable starting question, not a finding. Visibility, coupling, change and failure handling also matter. Mixed designs are normal.
- **Grade: C; no good comparative evidence. Verdict: present as a convention.**
- **Sources:**
  - Nadeem, Malik (2022), *A Case for Microservices Orchestration Using Workflow Engines*, ICSE-NIER. https://arxiv.org/pdf/2204.07210 [text] Reports faster debugging with an orchestrator. **One user**, compared with times from another study, and called preliminary. It cannot carry the claim.
  - Laigner and others (2021), *Data Management in Microservices*, PVLDB 14(13). https://arxiv.org/pdf/2103.00170 Survey of more than 120 people. [text] Orchestration 22.8%, central sagas 14.8%, choreography 13.6%, decentralised sagas 8.6% of the answers. This shows **use, not merit**. Open-source projects favoured choreography.
  - Megargel, Poskitt, Shankararaman (2021), *Microservices Orchestration vs. Choreography: A Decision Framework*, EDOC. https://cposkitt.github.io/files/publications/microservices_df_edoc21.pdf [text] Weighted scoring on three cases; suggests a hybrid when unclear. The authors knew of no earlier framework.
- **Bias warning:** Suppliers of workflow engines favour orchestration. Suppliers of event brokers favour choreography.

### 21. Processes of different owners integrate through an explicit, versioned contract
- **Supported statement:** Agree on an explicit contract and change it compatibly. A version number does not protect consumers by itself. Test for breaking changes, announce them and run old and new side by side.
- **Grade: C for the practice; B that version labels alone are unreliable. Verdict: keep with conditions.**
- **Sources:**
  - Serbout, Pautasso (2024), *How Many Web APIs Evolve Following Semantic Versioning?*, ICWE. https://design.inf.usi.ch/sites/default/files/biblio/apiace-icwe2024.pdf 3,075 APIs. [text] Of 2,487 APIs with breaking changes, **at best 517 always signalled them correctly**. Another 927 never broke compatibility.
  - Helland (2005) [text]: message schemas should be versioned and unchanging.
  - Raemaekers and others found breaking changes in about a third of Java library releases; a 2021 replication found 83.4% of upgrades compliant [listing]. A useful example of a result that did not fully replicate.
- **Limits:** "Only" is too strong inside one team, where a formal contract adds cost. No study links contracts to fewer process failures.

### 22. Answer at once, report the result later
- **Supported statement:** When work outlasts a reasonable wait, confirm receipt and give a way to learn the result. Validate first, store the request durably before confirming, and never present "received" as "done".
- **Grade: B. Verdict: keep with conditions.**
- **Sources:**
  - RFC 9110, section 15.3.3 (202 Accepted) [page]: the response is noncommittal, the request may never be acted on, and it should point to a status monitor.
  - Microsoft *Asynchronous Request-Reply* (**vendor**) [page]: reject invalid requests immediately; offer status, error and cancel; use an idempotency key.
- **Limits:** For short work, a direct answer is simpler. The late answer creates new problems: lost results, duplicates and callers that no longer exist.

---

## Learn and change

### 23. Business audit trail separate from technical history
- **Supported statement:** Business evidence and technical diagnosis have different readers, retention and access needs. Make sure business evidence survives technical clean-up and is understandable without the engine. Whether it is a separate store or a view of the same events is a design choice.
- **Grade: D for "separate". Verdict: present as a convention.**
- **Sources:** *Process Mining Manifesto*, IEEE Task Force (2011). https://link.springer.com/chapter/10.1007/978-3-642-28108-2_19 [listing] Event data should be first-class, trustworthy and complete. It does not call for a separate trail.
- **Counter-evidence and limits:** Process mining gets business insight **from** execution logs, so strict separation can lose value. Two records can disagree. No study was found that compares the two. Legal duties vary by sector; I did not research them.

### 24. Milestones and results; mean, median or percentiles
- **Supported statement:** Record a few business milestones and the end result with reliable times. For durations, show the **median and a high percentile**, with the number of cases. Use the mean for totals and capacity. Include open cases, or slow cases disappear from the picture.
- **Grade: C for milestones; C for the statistic (sound arithmetic, practitioner source). Verdict: keep with conditions.**
- **Sources:**
  - Fluxicon (2017), *How to perform a bottleneck analysis with process mining*. https://fluxicon.com/blog/2017/01/how-to-perform-a-bottleneck-analysis-with-process-mining/ **Vendor.** [page] The mean is pulled by outliers; the median shows the typical case; look at total duration to find bottlenecks.
  - *The Tail at Scale* summary [page]: rare slow cases matter, so an average is not enough.
- **Limits:** No single statistic is right. A median hides the worst cases; a percentile from few cases is unstable. The advice about open cases and the mean for capacity is standard statistics that I did not source here.

### 25. Decide what happens to open cases when a process changes
- **Supported statement:** Make the decision explicitly per change. Letting cases finish on the old version is the safe technical default. Migrate a case only if **its history so far could also have happened in the new version** and its data satisfies the new steps. Restart only after dealing with effects already produced.
- **Grade: B (formal criterion). Verdict: keep with conditions.**
- **Sources:**
  - Rinderle, Reichert, Dadam (2003), Ulm report UIB 2003-01. https://www.uni-ulm.de/fileadmin/website_uni_ulm/iui/Ulmer_Informatik_Berichte/2003/UIB_2003-01.pdf Formal work. [text] Defines this compliance rule and gives efficient checks. Uncontrolled migration can leave an inconsistent state or run a step without its input. A case that has not reached the changed part can always migrate. **The report says it omits the proofs.**
  - Rinderle, Reichert, Dadam (2004), *Correctness criteria for dynamic changes in workflow systems: a survey*, Data & Knowledge Engineering 50(1). https://eprints.cs.univie.ac.at/956 [listing]
- **Limits:** "Safe" here means the state is consistent. It does not mean legal, fair or what the customer was promised. The strict rule refuses some cases that people would accept, notably in loops; the authors relax it. Old versions are not free: they must be supported, and a new law may forbid finishing on them.

---

## Practices the evidence supports but the list lacks

1. **Limit retries: back off, add jitter, set a budget, retry in one layer.** Retries sustained more than half of the overload incidents studied (Huang 2022). Amazon (vendor) shows how retries in five layers can multiply load 243 times. https://builder.aws.com/content/3EumjoZascWd1oZiEgL8ORlv3qE/timeouts-retries-and-backoff-with-jitter [page]. Practice 9's "repeat until they succeed" is risky without this. Grade B.
2. **Test the failure routes.** 77% of the failures studied could be reproduced with a unit test (Yuan 2014 [text]). Applies to timeouts, compensation and late events. Grade B.
3. **Match every split with the right join; avoid OR-joins.** Structure predicts errors well (Mendling 2007 [text]). Check for deadlock automatically where possible. Grade B.
4. **Plan the human repair route.** Compensation and forward steps can both get stuck (*Sagas*, 1987 [text]). Grade B.
5. **Prefer forward recovery to undoing.** Offer an alternative or retry before cancelling everything (*Sagas* [text]; Microsoft [page]). Grade C.
6. **Limit how many reminders and tasks a person gets.** Extra reminders reduced acceptance (Ancker 2017 [abstract]). Grade B.
7. **Check a model with its real readers.** Reader skill affects understanding (Turetken 2020), and results differ between studies. Grade C.
8. **Record a state change and its outgoing message together** (outbox). Consistent with Helland, but I did not research it. Ungraded.

## Sources I could not open

- **Refused or unavailable:** Springer (Figl 2017 review, Turetken 2020 full text, Dumas 2012); core.ac.uk; ResearchGate; ACM Queue and CACM; BMJ; PubMed and PMC pages (robot check; abstracts read through Europe PMC); TU/e, WU Vienna and DTU portals; NBER; IDB; UCL (breast-screening review); Southampton.
- **Timed out or not found:** University of Basel (Schuldt and others 2002, *Atomicity and isolation for transactional processes*, the key source on several pivots); UFRGS thesis on modelling guidelines; Cologne repository; SIGMOD 2022 paper on ad hoc transactions; IEEE process-mining manifesto PDF; MIT copy of *The Tail at Scale*.
- **Opened but unreadable (scanned):** Gray and Cheriton (1989), *Leases*. Not used as support.
- **Worth obtaining before publication:** Figl (2017) https://doi.org/10.1007/s12599-016-0460-2, Turetken (2020) full text, Mendling (2012) thresholds, Schuldt (2002), Avila and others (2020), *A systematic literature review of process modeling guidelines and their empirical support*, https://doi.org/10.1108/BPMJ-10-2019-0407 (45 guidelines; not all have empirical support).
