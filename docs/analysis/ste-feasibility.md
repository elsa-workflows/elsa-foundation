# Can the Elsa 4 documentation follow Simplified Technical English?

Issue: #6804. Guide pull request: #6805. Status: exploration, not a decision.

## Decision (2026-12-12)

Apply the STE-based rules to the documentation that PR #6805 adds, as far as they go, and nothing more. No conformance claim, no checker in CI, and no change to the rest of the repository. The rules and the canonical word list are in the "Language" section of `tools/docs/best-practices/TEMPLATE.md`. `ste-feasibility-measure.py` stays here as an optional aid for writers.

The reason is the question that matters: does it help people and agents understand the pages? Yes, for three reasons:

- **One word for one meaning.** A reader and a model no longer guess whether "run", "call", "connection" or "process" means the same thing on two pages. This is the largest gain, and the word list gives it.
- **One instruction per sentence, condition first.** A person can follow each step. A model can turn each sentence into one step of a skill without splitting it.
- **Short, active sentences.** They say who does what: the host, Studio or the workflow engineer. The passive style hid the actor.

The cost is a slightly longer and flatter text. The **Why** sections keep their reasons explicit, so the argument survives.

Result on this branch, measured with `ste-feasibility-measure.py` over the 65 hand-written pages (best practices with the migration pages, Building and running, and the glossary): 1 sentence over the length limit, and it consists only of page-title links. The heuristic finds 48 passives, 4 sentences with several instructions and 5 phrasal verbs; most remaining hits are Studio names, quoted outcome names and page titles. The generated Reference pages use the rewritten generator strings. Two rules from the analysis changed in practice: a capability item may have up to three short sentences, and the common word wins over the STE word ("happen", "once").

The analysis below led to this decision.

## Summary

The Elsa 4 documentation is already close to Simplified Technical English (STE, ASD-STE100) in style: short sentences, one claim per sentence, imperatives in procedures. It is not close in vocabulary. STE allows only the words in its dictionary, each with one meaning, plus technical names and technical verbs that the project declares. The docs use their core terms (run, call, fault, check, set, publish) as both noun and verb. They also use British spelling, phrasal verbs and -ing forms.

**Recommendation: adopt STE-inspired rules, not full STE.** Take the sentence, verb and term rules, and add a project word list and a light checker. Do not claim conformance to ASD-STE100. Full conformance needs a check of every word against the STE dictionary. No open-source checker does this, and the commercial checkers do not fit a Markdown pipeline. Effort: about 4 to 6 working days for the STE-inspired conversion of all pages, against about 3 to 4 weeks plus a licence for full STE. See [Recommendation](#5-recommendation).

`website/docs/best-practices/call-a-system.md` on this branch is rewritten in STE. Compare it with the guide branch: `git diff agent/claude/6804-best-practices-guide -- website/docs/best-practices/call-a-system.md`.

## 1. The rules

ASD-STE100 is the controlled language of the aerospace and defence industry association of Europe (ASD). The current edition is Issue 9, published January 2025. It is free on request from the ASD; ASD keeps the copyright and the trademark. It has two parts: about 53 writing rules and a dictionary of about 900 approved words. More than half of its registered users are now outside aerospace (automotive, energy, medical devices). We found no published guidance on STE for software documentation.

The main rules, in our own words:

| Area | Rule |
|---|---|
| Sentence length | At most 20 words in a procedure sentence. At most 25 words in a descriptive sentence. |
| Instructions | One instruction per sentence. Two actions go in one sentence only when they happen at the same time. Write instructions in the imperative. Put a condition before the instruction ("If …, do …"). |
| Paragraphs | One topic per paragraph. At most six sentences. |
| Voice | Active voice in procedures. Active voice as much as possible in descriptions; passive only when the agent is not known or not important. |
| Verb forms | Only the infinitive, imperative, simple present, simple past and simple future. A past participle only as an adjective. No present perfect or other compound forms. No -ing forms, except inside a technical name. No phrasal verbs. |
| Words | Use only approved words, and only with their approved meaning and part of speech. "Test" approved as a noun does not make "test" a verb. One word, one meaning; one meaning, one word. |
| Technical names | A project may add nouns for things in its domain: names of parts, software, interface labels, processes and the like. The standard lists the categories. |
| Technical verbs | A project may add verbs in a small set of categories, among them computer processes and manufacturing processes. A technical verb is only a verb. |
| Noun clusters | At most three nouns in a row. Write a longer cluster in full, or break it with a preposition. |
| Articles and spelling | Do not omit articles. Use American spelling. |

Sources: the Wikipedia article on Simplified Technical English, and the Issue 9 rule summary at simplified-english.co.uk. The ASD site (asd-ste100.org) refused automated access, so this report did not read the standard itself or its licence terms for tools. Read Part 1, section 1 of Issue 9 for the exact categories of technical names and verbs before a word list is final.

## 2. How close the docs are

### Method

`docs/analysis/ste-feasibility-measure.py` measures pages with a heuristic subset of the rules. A *unit* is a sentence of prose, a list item, or a table cell of four words or more. Code spans count as one word; links count as their text. Units in **In the workflow** and **In the pipeline** have the procedure limit (20); all others have the descriptive limit (25).

The script has no copy of the STE dictionary. "Candidate words" are words that STE is known to replace, or domain verbs that a 900-word vocabulary is unlikely to hold (resolve, wrap, retry, fetch, paste, handle). They are candidates, not verdicts. "Passive" and "Several instructions" are pattern matches; a sample check found about 1 false hit in 10 for passive, and the instruction count misses some cases. "Noun and verb" lists core terms that the page uses as both.

Reproduce: `python docs/analysis/ste-feasibility-measure.py <page> …` (add `--detail` for the hits).

### Sample

| Page | Units | Avg words | Longest | Over limit | Passive | Several instructions | -ing forms | Phrasal verbs | Candidate words | Noun and verb |
|---|---|---|---|---|---|---|---|---|---|---|
| best-practices/call-a-system.md (original) | 95 | 12.3 | 35 | 6 (6%) | 9 | 2 | 5 | 10 | 11 | call |
| best-practices/fail-and-reject.md | 125 | 11.9 | 32 | 8 (6%) | 26 | 1 | 8 | 4 | 9 | fault, run |
| best-practices/transform-data.md | 116 | 11.7 | 35 | 5 (4%) | 7 | 1 | 4 | 2 | 6 | call, run |
| solution/testing.md | 59 | 13.5 | 55 | 4 (7%) | 13 | 2 | 2 | 1 | 0 | run |
| reference/activities/http/send-http-request.md | 21 | 6.3 | 18 | 0 | 1 | 0 | 0 | 0 | 0 | - |
| reference/activities/scripting/run-javascript.md | 10 | 6.1 | 11 | 0 | 0 | 0 | 1 | 0 | 0 | - |
| **best-practices/call-a-system.md (STE rewrite)** | 115 | 11.2 | 24 | 0 | 0 | 0 | 3 | 1 | 0 | - |

The rewrite's remaining hits are link texts to other pages ("Extending the toolbox", "Building capabilities") and a quoted step name ("Look up address"). They change when those titles change.

All 41 pages in `best-practices/` and `solution/` (generated pages included): 5,337 units, 260 over the limit (5%), about 850 passive hits, 444 -ing forms, 81 phrasal verbs, 178 candidate words, and 2,164 distinct words outside code. British spellings: "behaviour" (56), "recognise" (37), "analysed" (26), "organisation" (20), and the file name `catalogue.json`.

### What the numbers say

- **Sentence length is already close.** The average unit has 12 words. One unit in twenty is over the limit. The long ones are lists in one sentence ("a policy from …, a premium from …, a document from …") and table cells that state two signs with "or".
- **Passive voice is the largest gap.** "Is drawn", "is reached", "is opened", "must be undone" carry the agent-free style of a rule ("A failure is drawn once"). `fail-and-reject.md` has 26.
- **Several instructions per sentence are rare.** The procedure sections already use one step per item. The hits are "stop and ask for an activity", "start the host and wait for …", "put those writes in … and give each one …".
- **Vocabulary is the real gap.** The core terms change part of speech: a *run* and the host *runs*; a *call* and to *call*; a *fault* and an activity *faults*; the *Checks* section and to *check*; *Set Variable* and to *set*. Phrasal verbs ("find out", "deal with", "stand in for", "carry on") and verbs outside a general vocabulary ("resolve", "wrap", "triage", "drift") appear on most pages.
- **Reference pages are data.** Tables of keys, types and outcomes are out of scope for STE. The prose comes from two places:
  - fixed strings in `tools/docs/reference/Elsa.Docs.Reference/PageWriter.cs` and the kernel rules ("As a background job, so the workflow still takes a cancel or a timer meanwhile", "Within the workflow's turn"). These are few and easy to fix in one place.
  - the activities' own descriptions in the source code, shared with Studio. 186 description cells are empty today. The filled ones use passive and -ing forms ("Larger uploads are refused with 413", "inside an existing workflow"). STE there is a code-review rule for activity authors, not a docs task.

## 3. Before and after

`website/docs/best-practices/call-a-system.md` is the rewrite. The generated pages that collect it (`review-checklist.md`, `catalogue.json`, `solution/building-capabilities.md`) are regenerated, and `generate.py --check` passes. The page grew from 1,333 to 1,455 words (+9%): split sentences repeat their subject, and STE asks for the articles back.

### Elsa terms as technical names and verbs

The rewrite gives each core term one part of speech and one meaning:

| Term | Kind | Meaning | Rewrite of the other use |
|---|---|---|---|
| workflow | Technical name | A process definition that the host executes | - |
| activity | Technical name | A kind of building block in the toolbox | - |
| step | Technical name | One activity placed in a workflow | - |
| run | Technical name | One execution of a workflow | "the host runs X" becomes "the host executes X" or "the host reads X" |
| request | Technical name | What a step sends to another system | "a call" becomes "a request" |
| call | Technical verb | To send a request to a system or a function | - |
| fault | Technical name | The record that a step did not work | "it faults" becomes "it stops with a fault" (or a technical verb *raise*) |
| outcome | Technical name | A named answer of a step | - |
| connection | Technical name | The named address and credentials of a system | "outcomes connected" becomes "outcomes go to a next step" |
| connect | Technical verb | To join an outcome to the next step | - |
| publish | Technical verb | To make a workflow version available to the host | - |
| Publish Event, Send HTTP Request, Set Variable | Technical names (interface labels) | The activity with that name in Studio, always in bold, never inflected | "publishes an event" stays a verb phrase; the activity name is never used as a verb |
| Timeout, Expected status codes, Unmatched status code | Technical names (interface labels) | The input or outcome as Studio shows it | - |

The pattern for the guide: **a Studio label is a technical name, written as Studio shows it and in bold.** A word that is both a label and an everyday verb (Set, Check, Publish, Complete, Fault) keeps its everyday meaning only where STE approves it; otherwise the text uses another verb.

### Where STE fights the content

1. **Fixed template headings.** "What you get without doing anything" has an -ing form. `generate.py` requires this exact heading. Either declare it a technical name or rename it on every page and in the generator, for example "What Elsa does for you".
2. **Page titles in links.** "Extending the toolbox", "Building capabilities", "Map data between shapes" are -ing forms or phrasal. A link text must match its page title, so the titles change or become technical names.
3. **One word, one meaning, across 2,000 distinct words.** Elsa terms collide with everyday verbs: *run*, *call*, *set*, *check*, *fault*, *publish*, *start*, *complete*. Each needs a decision in the word list, and the decisions ripple through all pages. "Connection" (system) against "connect" (outcome) is a collision the guide did not notice before.
4. **Studio labels are fixed.** "ResponseTooLarge", "Unmatched status code", "Can start a workflow" come from code. The text can quote them; it cannot change them.
5. **American spelling.** STE asks for it; the docs use British spelling, and one file name (`catalogue.json`) follows it. Changing this is mechanical, but it changes a file name that tools read.
6. **Template rules that STE breaks.** The template asks for each capability "in one sentence". STE splits long sentences. The rewrite keeps one sentence per item by making it shorter, which works, but some items lose a clause.
7. **Rules in the agent-free form.** "A failure is drawn once, at the boundary" is passive with no agent; the reader is the agent. STE turns it into "Draw a failure once …", which makes a rule into an instruction. The Rules and Checks sections then read as procedures. That is acceptable, but it changes the tone of Why and Rules.
8. **Vivid words go.** "Stands in for", "drifts", "the quick way", "ends up" carry the argument of a page. Their STE forms ("does the work of", "changes") are flatter and slightly less exact.
9. **Lists in a sentence.** "A policy from …, a premium from …, a document from …" is natural in a problem statement. STE splits it into a "For example" sentence or a vertical list.
10. **No dictionary at hand.** Without the dictionary, a writer cannot tell whether "occur", "necessary", "contain" or "available" are approved in the meaning used. Full STE makes every page depend on that lookup.

## 4. Keeping it

### A rule in TEMPLATE.md

Replace the paragraph that starts "Write simple technical English" in `tools/docs/best-practices/TEMPLATE.md` with a section like this:

> **Words and sentences.** The guide follows rules based on ASD-STE100 Simplified Technical English. It does not claim conformance to it.
>
> - At most 20 words in a sentence in **In the workflow**; at most 25 words in other sentences and table cells.
> - One instruction per sentence. Put the condition first: "If …, do …".
> - Active voice. Use passive only when the agent is not known.
> - No -ing forms and no phrasal verbs, except in a technical name.
> - Use the words in `tools/docs/words.md` with their one meaning. A Studio label is written as Studio shows it, in bold.
> - At most three nouns in a row.

### A project word list

Add `tools/docs/words.md` (or a JSON file beside it), with one row per term: the term, technical name or technical verb, its one meaning, the words not to use for it, and a link to the glossary. Start from the table in section 3 and the existing "Use / Not" table in `TEMPLATE.md`, which becomes part of it. Keep the list short: only terms of Elsa and of the guide's domain, and everyday words the guide has decided against ("handle", "resolve", "wrap", "find out").

The glossary (`website/docs/glossary.md`) and the word list overlap. Keep the meaning in the glossary, and keep only the decision (noun or verb, words not to use) in the word list.

### A checker

| Option | What it checks | Fits the pipeline | Cost |
|---|---|---|---|
| A small Python lint, as `ste-feasibility-measure.py` grows up, run beside `generate.py --check` | Sentence length per section, passive patterns, -ing forms, phrasal verbs, the word list's "not" words, noun-and-verb use of core terms | Yes: same Python, same CI step | Free; about a day to harden |
| [Vale](https://vale.sh), open source, with a project style | Sentence length (occurrence rule), word list (substitution and existence rules), passive, -ing. Reads Markdown and skips code | Yes: one binary, a CLI, CI-friendly | Free; we found no ready STE style |
| LanguageTool, open source, and a commercial STE checker built on it | Grammar plus STE rules (the commercial one covers Issue 9) | Server or CLI; Markdown needs a filter | About £400 per writer per year for the STE rules |
| HyperSTE, Congree, Acrolinx and similar editor plug-ins | Dictionary conformance, the closest to full STE | Built for Word, FrameMaker, Oxygen, Confluence; no Markdown CI integration found | Commercial licences |

ASD does not certify or endorse any checker.

Recommended: a separate lint (Vale with a project style, or the Python script) in the same CI job as `generate.py --check`, not inside `generate.py`. `generate.py` checks structure; a lint checks language. Run it as a warning for a release, then as a failure for pages that already pass. For the reference, add a test in `tools/docs/reference` that runs the same lint over the fixed strings in `PageWriter.cs` and the kernel rules. Leave activity descriptions in source code to a code-review rule until they are filled in.

### For AI assistants

Organisations' assistants derive skills from these pages. STE-inspired rules help them:

- **One meaning per word** removes the ambiguity a model must otherwise guess, such as "run" the noun against "run" the verb. A skill can quote the rule as written.
- **One instruction per sentence** maps directly to one step of a skill. A model splits compound instructions badly.
- **Conditions first** ("If …, do …") reads as a rule that a model can apply.
- **The word list is itself a skill input.** Publish it beside `catalogue.json` so that an assistant uses the same terms when it writes or reviews a workflow.

The cost: STE removes connecting words a model uses to see why a rule exists ("so that", "because" are kept, but vivid contrast goes). Keep the **Why** section's reasons explicit, so a skill knows when a rule does not apply. Full STE adds nothing more for a model than the STE-inspired subset: the dictionary limit mainly helps human non-native readers and translation.

## 5. Recommendation

**STE-inspired rules only.** Adopt the sentence, voice, verb-form and one-meaning rules, a project word list and a lint. Do not adopt the full STE dictionary, and do not claim ASD-STE100 conformance.

Why not full STE:

- Full STE needs a check of every word against the dictionary. No open-source tool does this; the commercial tools do not fit a Markdown repository and CI.
- The docs' real gap is their own terms, not general English. The word list closes that gap; the dictionary does not.
- Full STE changes template headings, page titles, spelling and file names, and flattens the argument of the Why sections, for a small further gain.

Why not "no":

- The docs already meet most of the sentence rules. The STE-inspired rules make that explicit and checkable.
- The noun-and-verb collisions (run, call, fault, connection/connect) are real ambiguity for readers and for assistants. The word list fixes them.

### Effort estimate

| Work | STE-inspired | Full STE |
|---|---|---|
| Word list and template rule | 0.5 day | 1 to 2 days, with the dictionary and the technical-name categories |
| 36 problem pages and the other hand-written pages in `best-practices/` and `solution/` (about 50,000 words) | 2 to 3 days with an assistant doing the rewrite and a person reviewing each page | 2 weeks: each page also needs a dictionary check |
| 23 pages in `migrating-from-elsa-3/` (22,000 words) | 1 day | 4 to 5 days |
| Generator prose (`generate.py` index text, `head-*.md`, `PageWriter.cs` strings) | 0.5 day | 1 day |
| Lint in CI | 1 day | Licence and integration work, unknown |
| **Total** | **about 4 to 6 days** | **about 3 to 4 weeks, plus a licence** |

The rewrite of `call-a-system.md` took about one hour, measurement included. Pages with many passive rules, such as `fail-and-reject.md`, take longer. Activity descriptions in source code are not in these figures.

Suggested order: agree the word list first, because each page conversion depends on it. Then rename the template heading, convert the pages group by group, and turn the lint from warning to failure at the end.
