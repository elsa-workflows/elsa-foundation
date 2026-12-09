#!/usr/bin/env python3
"""Generates the collected pages of the best-practices guide from its problem pages.

Reads the problem pages in website/docs/best-practices/ and writes, in the same folder:

  README.md                  the index of the guide
  review-checklist.md        the Checks of every page
  providing-capabilities.md  the "Provided by the .NET engineer" table of every page
  catalogue.json             one entry per page, for skills

Run from the repository root:

  python tools/docs/best-practices/generate.py          write the files
  python tools/docs/best-practices/generate.py --check  fail when a file is out of date

The introductions of the two collected pages are head-checks.md and head-provided.md beside
this script. To add a page, add its id to GROUPS below.
"""
import io
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.normpath(os.path.join(HERE, "..", "..", "..", "website", "docs", "best-practices"))
MIGRATION = "migrating-from-elsa-3"

GROUPS = [
    ("Before you draw", ["scope-a-process", "readable-diagram"]),
    ("Entering and leaving", ["expose-http-api", "validate-input", "notify-the-caller"]),
    ("Access", ["control-access", "caller-identity"]),
    ("Working with other systems", ["call-a-system", "transform-data", "hand-off-between-domains"]),
    ("Deciding", ["decide", "vary-per-product"]),
    ("Structure", ["compose", "carry-context", "configuration", "payloads"]),
    ("When things go wrong", ["fail-and-reject", "undo-partial-work", "protect-an-entity", "repeat-safely"]),
    ("Volume and people", ["process-many-items", "people-in-the-process"]),
    ("Keeping track", ["audit-trail", "measure-the-process", "test-and-mock"]),
    ("Running and changing", ["operate-and-recover", "change-a-running-process"]),
    ("Waiting, time and parallel work", ["wait-for-an-event", "deadlines", "parallel-work", "long-running-process"]),
]


def read(*parts):
    with io.open(os.path.join(ROOT, *parts), encoding="utf-8") as handle:
        return handle.read()


def front_matter(text):
    match = re.match(r"---\n(.*?)\n---\n", text, re.S)
    values = {}
    for line in match.group(1).splitlines():
        key, _, value = line.partition(":")
        value = value.strip()
        if value.startswith("["):
            value = [item.strip() for item in value.strip("[]").split(",") if item.strip()]
        else:
            value = value.strip('"')
        values[key.strip()] = value
    return values


def section(text, name):
    match = re.search(r"^## " + re.escape(name) + r"\n(.*?)(?=^## |\Z)", text, re.S | re.M)
    return match.group(1).strip() if match else ""


def build():
    catalogue, checks_out, provided_out, index = [], [], [], []
    for group, ids in GROUPS:
        checks_out.append(f"## {group}\n")
        provided_out.append(f"## {group}\n")
        index.append(f"## {group}\n")
        for page_id in ids:
            text = read(page_id + ".md")
            meta = front_matter(text)
            checks = [line[6:].strip() for line in section(text, "Checks").splitlines() if line.startswith("- [ ]")]
            provided = section(text, "Provided by the .NET engineer")
            table = "\n".join(line for line in provided.splitlines() if line.startswith("|"))
            signs = []
            match = re.search(r"Signs that something is missing:\s*\n(.*?)(?:\n\n|\Z)", provided, re.S)
            if match:
                signs = [line[2:].strip() for line in match.group(1).splitlines() if line.startswith("- ")]
            has_migration = os.path.exists(os.path.join(ROOT, MIGRATION, page_id + ".md"))
            catalogue.append({
                "id": meta["id"],
                "title": meta["title"],
                "group": group,
                "path": page_id + ".md",
                "migrationPath": f"{MIGRATION}/{page_id}.md" if has_migration else None,
                "evidence": meta.get("evidence"),
                "principles": meta.get("principles", []),
                "capabilities": meta.get("capabilities", []),
                "signsCapabilityMissing": signs,
                "checks": checks,
            })
            checks_out.append(f"### [{meta['title']}]({page_id}.md)\n\n" + "\n".join("- [ ] " + c for c in checks) + "\n")
            provided_out.append(f"### [{meta['title']}]({page_id}.md)\n\n" + table + "\n")
            index.append(f"- [{meta['title']}]({page_id}.md)")
        index.append("")

    index_head = (
        "# Best practices\n\n"
        "This guide shows how to solve business process problems with Elsa 4 workflows. "
        "It is organised by problem: each page takes one thing a process has to do and says how to model it.\n\n"
        "The guide has two readers. A **process engineer** draws the workflow. "
        "A **.NET engineer** provides the technical capabilities the workflow uses: activities, connections, functions and policies. "
        "Every page says what each of them does.\n\n"
        "Every problem page has the same parts: the problem, the practice, what to do in the workflow, "
        "what the .NET engineer provides, the Elsa 4 capabilities used, signs that it is going wrong, and checks for a review.\n\n"
        "Start with the [principles](principles.md). Then read the pages for the problems your process has.\n\n"
    )
    index_tail = (
        "## For .NET engineers\n\n"
        "- [Providing capabilities](providing-capabilities.md)\n\n"
        "## For reviews\n\n"
        "- [Review checklist](review-checklist.md)\n\n"
        "## Coming from Elsa 3\n\n"
        f"- [Migrating from Elsa 3]({MIGRATION}/README.md)\n\n"
        "## Further reading\n\n"
        "The guide stands on established practice in business process automation. These sources go deeper:\n\n"
        "- Jan Mendling, Hajo Reijers and Wil van der Aalst, *Seven Process Modeling Guidelines*: rules for a model people can read.\n"
        "- Bruce Silver, *BPMN Method and Style*: labels, hierarchy and named end states.\n"
        "- Jakob Freund and Bernd Ruecker, *Real-Life BPMN*: executable models, and business against technical errors.\n"
        "- The Workflow Patterns initiative: patterns for control flow, data, people and exceptions.\n"
        "- The Decision Model and Notation (DMN) standard: decisions apart from the process flow.\n"
        "- Gregor Hohpe and Bobby Woolf, *Enterprise Integration Patterns*: correlation, repeat-safe receivers, claim check.\n"
        "- Hector Garcia-Molina and Kenneth Salem, *Sagas*: undoing completed steps.\n"
        "- Marlon Dumas, Marcello La Rosa, Jan Mendling and Hajo Reijers, *Fundamentals of Business Process Management*: the lifecycle from discovery to monitoring.\n\n"
        "## For tools\n\n"
        "`catalogue.json` in this folder lists every page with its id, principles, capabilities and checks. "
        "It is generated from the pages, as are the review checklist and the tables on the capabilities page. "
        "Change a page, then run `python tools/docs/best-practices/generate.py`.\n"
    )
    with io.open(os.path.join(HERE, "head-checks.md"), encoding="utf-8") as handle:
        head_checks = handle.read()
    with io.open(os.path.join(HERE, "head-provided.md"), encoding="utf-8") as handle:
        head_provided = handle.read()
    return {
        "README.md": index_head + "\n".join(index) + "\n" + index_tail,
        "review-checklist.md": head_checks + "\n".join(checks_out),
        "providing-capabilities.md": head_provided + "\n".join(provided_out),
        "catalogue.json": json.dumps({"guide": "elsa-4-best-practices", "pages": catalogue}, indent=2, ensure_ascii=False) + "\n",
    }


def main():
    check = "--check" in sys.argv[1:]
    stale = []
    for name, content in build().items():
        path = os.path.join(ROOT, name)
        if check:
            current = read(name) if os.path.exists(path) else None
            if current != content:
                stale.append(name)
        else:
            with io.open(path, "w", encoding="utf-8", newline="\n") as handle:
                handle.write(content)
    if stale:
        print("Out of date: " + ", ".join(stale) + ". Run python tools/docs/best-practices/generate.py")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
