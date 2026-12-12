#!/usr/bin/env python3
"""Measures Markdown pages against a heuristic subset of the ASD-STE100 writing rules.

Used for docs/analysis/ste-feasibility.md. It is a heuristic, not an STE checker: it has no
copy of the STE dictionary, so "word" findings are candidates to confirm against it.

  python docs/analysis/ste-feasibility-measure.py PAGE.md [PAGE.md ...]
  python docs/analysis/ste-feasibility-measure.py --detail PAGE.md

Units: every sentence of prose, every list item, and every table cell of four words or more.
A unit in a procedural section ("In the workflow", "In the pipeline") has a limit of 20 words;
every other unit has a limit of 25 words.
"""
import re
import sys

PROCEDURAL = {"In the workflow", "In the pipeline"}

# Past participles that are not regular -ed forms and occur in technical text.
IRREGULAR_PP = set("""
built chosen done drawn given hidden held kept known left made meant met read run sent set shown
taken told written found brought put begun thrown broken seen understood paid
""".split())
BE = r"(?:is|are|was|were|be|been|being|get|gets|got)"
PASSIVE = re.compile(r"\b" + BE + r"\s+(?:not\s+|also\s+|only\s+|never\s+|still\s+|then\s+)?(\w+)\b", re.I)
# Adjectives ending in -ed that are not passives in these pages.
ED_ADJECTIVES = {"needed", "expected", "declared", "allowed", "connected", "completed", "published",
                 "required", "supported", "cancelled", "registered", "selected", "agreed", "named",
                 "masked", "pinned", "mounted", "tagged", "failed", "used", "covered", "excluded",
                 "typed", "built-in", "limited", "fixed", "based", "dispatched", "installed"}

# Phrasal verbs: STE asks for single-word verbs from the dictionary.
PHRASAL = re.compile(r"\b(look(?:s|ed)? (?:up|for)|fill(?:s|ed)? in|find(?:s)? out|deal(?:s)? with|end(?:s)? up|"
                     r"set(?:s)? up|carr(?:y|ies) on|stand(?:s)? in|point(?:s)? at|turn(?:s)? (?:it )?into|"
                     r"come(?:s)? in|go(?:es)? wrong|hand(?:s)? off|take(?:s)? over|follow(?:s)? up|"
                     r"build(?:s)? up|give(?:s)? up|start(?:s)? over|back(?:s)? up|log(?:s)? in)\b", re.I)

# Words that the STE dictionary is known to replace or that a ~900-word general vocabulary is
# unlikely to hold. Confirm each against the dictionary before acting on it.
CANDIDATE_UNAPPROVED = set("""
ensure ensures require requires required requiring perform performs obtain obtains utilize via
prior comprise comprises appropriate fetch fetches fetched resolve resolves resolved wrap wraps
assemble assembles retry retries triage triaged mislead misleads drift drifts paste pasted
derive derived traverse spawn delegate leverage handle handles handled travel
""".split())
# Words with an Elsa meaning next to their everyday meaning. Each must become one technical name
# (noun) or one technical verb, not both.
OVERLOADED = ["run", "call", "fault", "step", "check", "process", "set", "result", "event", "publish", "start"]
NOUN_BEFORE = set("a an the each every this one its no per of new same whole any another first second their your".split())
VERB_BEFORE = set("to not can cannot must will does do it that which who and or never only also".split())
ING_OK = {"string", "nothing", "something", "anything", "everything", "thing", "things", "during", "bring",
          "setting", "settings", "pending", "existing", "mapping", "mappings", "incoming", "outgoing", "missing",
          "remaining", "matching", "running", "waiting", "naming", "heading", "headings", "binding", "bindings",
          "logging", "routing", "processing", "testing", "scheduling", "king", "ring", "single", "ping"}

IMPERATIVE_START = None  # built per page from procedural units


def strip_inline(text):
    text = re.sub(r"`[^`]*`", "CODE", text)            # code span = one word
    text = re.sub(r"!?\[([^\]]*)\]\([^)]*\)", r"\1", text)  # link = its text
    text = re.sub(r"[*_]{1,3}", "", text)
    return text


def units(markdown):
    section, fenced = "", False
    for line in markdown.splitlines():
        if line.startswith("<!--"):
            continue
        if line.startswith("```"):
            fenced = not fenced
            continue
        if fenced:
            continue
        if line.startswith("#"):
            if line.startswith("## ") or line.startswith("### "):
                section = line.lstrip("#").strip()
            continue
        stripped = line.strip()
        if not stripped:
            continue
        if stripped.startswith("|"):
            if re.match(r"^\|[\s|:-]+\|$", stripped):
                continue
            for cell in stripped.strip("|").split("|"):
                cell = strip_inline(cell.strip())
                if len(cell.split()) >= 4:
                    for sentence in split(cell):
                        yield section, "table", sentence
            continue
        kind = "list" if re.match(r"^(\d+\.|-|\*)\s", stripped) else "prose"
        stripped = re.sub(r"^(\d+\.|-|\*)\s+(\[ \]\s+)?", "", stripped)
        for sentence in split(strip_inline(stripped)):
            yield section, kind, sentence


def split(text):
    parts = re.split(r"(?<=[.!?])\s+(?=[A-Z\"(])", text)
    return [p.strip() for p in parts if len(p.split()) > 0]


def words(sentence):
    return re.findall(r"[A-Za-z0-9][A-Za-z0-9'’/-]*", sentence)


def instructions(sentence):
    # Count imperative clauses: a leading verb, plus each ", and <verb>", "; <verb>", ", then <verb>",
    # " and <verb> " after the first clause where <verb> is a known imperative.
    first = words(sentence)[:1]
    if not first:
        return 0
    verbs = IMPERATIVES
    # A sentence that starts with a condition gets its first instruction from the loop below.
    count = 1 if first[0].lower() in verbs else 0
    for match in re.finditer(r"(?:[;:]\s+|,\s+(?:and\s+|then\s+)?|\s+and\s+|\s+then\s+)(\w+)", sentence):
        if match.group(1).lower() in verbs:
            count += 1
    return count


IMPERATIVES = set("""
look use select set connect stop keep take declare end return put write choose split let ask pass bind
name call read give draw add start build publish run wait compare define release make check fill find
""".split())


def measure(path, detail=False):
    text = open(path, encoding="utf-8").read()
    result = dict(units=0, words=0, over=0, longest=0, passive=0, multi=0, ing=0, phrasal=0, candidates=0)
    overloaded = {w: [0, 0] for w in OVERLOADED}
    found = {"over": [], "passive": [], "multi": [], "ing": [], "phrasal": [], "candidates": []}
    for section, kind, sentence in units(text):
        w = words(sentence)
        n = len(w)
        limit = 20 if section in PROCEDURAL else 25
        result["units"] += 1
        result["words"] += n
        result["longest"] = max(result["longest"], n)
        if n > limit:
            result["over"] += 1
            found["over"].append(f"{n}/{limit}: {sentence}")
        for m in PASSIVE.finditer(sentence):
            pp = m.group(1).lower()
            if (pp.endswith("ed") and pp not in ED_ADJECTIVES) or pp in IRREGULAR_PP:
                result["passive"] += 1
                found["passive"].append(m.group(0))
        if section in PROCEDURAL and instructions(sentence) > 1:
            result["multi"] += 1
            found["multi"].append(sentence)
        lower = [x.lower() for x in w]
        for i, token in enumerate(lower):
            if token.endswith("ing") and token not in ING_OK and len(token) > 4 and w[i] != "CODE":
                result["ing"] += 1
                found["ing"].append(token)
            if token in CANDIDATE_UNAPPROVED:
                result["candidates"] += 1
                found["candidates"].append(token)
            base = token[:-1] if token.endswith("s") and token[:-1] in overloaded else token
            past = next((o for o in overloaded if token in (o + "ed", o + "ing", o + "s" + "ed")), None)
            if past or token == "ran":
                overloaded[past or "run"][1] += 1
            elif base in overloaded:
                before = lower[i - 1] if i else ""
                if before in NOUN_BEFORE:
                    overloaded[base][0] += 1
                elif before in VERB_BEFORE or (i == 0 and section in PROCEDURAL):
                    overloaded[base][1] += 1
        for m in PHRASAL.finditer(sentence):
            result["phrasal"] += 1
            found["phrasal"].append(m.group(0))
    result["avg"] = round(result["words"] / result["units"], 1) if result["units"] else 0
    result["both"] = sorted(w for w, (nn, vv) in overloaded.items() if nn and vv)
    if detail:
        for key, items in found.items():
            print(f"--- {key} ({len(items)})")
            for item in items:
                print("   ", item)
        print("--- overloaded (noun, verb)", {k: v for k, v in overloaded.items() if v != [0, 0]})
    return result


def main(args):
    detail = "--detail" in args
    paths = [a for a in args if not a.startswith("--")]
    print("| Page | Units | Avg words | Longest | Over limit | Passive | Several instructions | -ing forms | Phrasal verbs | Candidate words | Noun and verb |")
    print("|---|---|---|---|---|---|---|---|---|---|---|")
    for path in paths:
        r = measure(path, detail)
        share = f"{r['over']} ({round(100 * r['over'] / r['units'])}%)" if r["units"] else "0"
        print(f"| {path.replace(chr(92), '/').split('docs/')[-1]} | {r['units']} | {r['avg']} | {r['longest']} | {share} | {r['passive']} | "
              f"{r['multi']} | {r['ing']} | {r['phrasal']} | {r['candidates']} | {', '.join(r['both']) or '-'} |")


if __name__ == "__main__":
    main(sys.argv[1:])
