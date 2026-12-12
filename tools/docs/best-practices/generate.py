#!/usr/bin/env python3
"""Generates the collected pages of the best-practices guide from its problem pages.

Reads the problem pages in website/docs/best-practices/ and writes:

  best-practices/README.md            the index of the guide
  best-practices/review-checklist.md  the Checks of every page
  best-practices/catalogue.json       one entry per page, for skills
  solution/building-capabilities.md   the "Building blocks" table of every page, in Building and running

Every problem page follows TEMPLATE.md beside this script. The script refuses a page whose
sections differ from the template, or whose Checks or Building blocks are empty.

Run from the repository root:

  python tools/docs/best-practices/generate.py          write the files
  python tools/docs/best-practices/generate.py --check  fail when a file is out of date

The introductions of the two collected pages are head-checks.md and head-building.md beside
this script. The principles, capabilities and evidence of each page are in pages.json beside
this script, so that a page holds only what a reader needs. To add a page, add its id to GROUPS
below and an entry to pages.json.
"""
import io
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DOCS = os.path.normpath(os.path.join(HERE, "..", "..", "..", "website", "docs"))
ROOT = os.path.join(DOCS, "best-practices")
# Building capabilities is for the platform team, so it lives in Building and running.
BUILDING = "../solution/building-capabilities.md"
GUIDE_FROM_BUILDING = "../best-practices/"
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
    ("Running and changing", ["keep-contracts-stable", "change-a-running-process", "operate-and-recover"]),
    ("Waiting, time and parallel work", ["wait-for-an-event", "deadlines", "parallel-work", "long-running-process"]),
]


def read(*parts):
    with io.open(os.path.join(ROOT, *parts), encoding="utf-8") as handle:
        return handle.read()


def page_meta():
    with io.open(os.path.join(HERE, "pages.json"), encoding="utf-8") as handle:
        return json.load(handle)


def title_of(text):
    return re.search(r"^# (.+)$", text, re.M).group(1).strip()


SECTIONS = [
    "Problem",
    "What Elsa 4 does for you",
    "Practice",
    "Why",
    "Rules",
    "In the workflow",
    "Building blocks",
    "Elsa 4 capabilities used",
    "Checks",
]
NOT_YET = "*Not yet run by the default host.*"


class PageError(Exception):
    pass


def headings(text):
    # Level-2 headings outside fenced code blocks.
    found, fenced = [], False
    for line in text.splitlines():
        if line.startswith("```"):
            fenced = not fenced
        elif not fenced and line.startswith("## "):
            found.append(line[3:].strip())
    return found


def table_rows(text):
    rows = [line for line in text.splitlines() if line.startswith("|")]
    return [[cell.strip() for cell in row.strip("|").split("|")] for row in rows[2:]], "\n".join(rows)


def from_building(table):
    # The tables are written relative to the guide; Building capabilities sits beside it.
    def rebase(match):
        target = match.group(1)
        if re.match(r"[a-z]+:|#|\.\./|/", target):
            return match.group(0)
        return "](" + GUIDE_FROM_BUILDING + target + ")"
    return re.sub(r"\]\(([^)]+)\)", rebase, table)


def section(text, name):
    match = re.search(r"^## " + re.escape(name) + r"\n(.*?)(?=^## |\Z)", text, re.S | re.M)
    return match.group(1).strip() if match else ""


def build():
    catalogue, checks_out, provided_out, index = [], [], [], []
    pages = page_meta()
    for group, ids in GROUPS:
        checks_out.append(f"## {group}\n")
        provided_out.append(f"## {group}\n")
        index.append(f"## {group}\n")
        for page_id in ids:
            text = read(page_id + ".md")
            meta = dict(pages[page_id], id=page_id, title=title_of(text))
            if headings(text) != SECTIONS:
                raise PageError(f"{page_id}.md: sections are {headings(text)}, the template asks for {SECTIONS}. See TEMPLATE.md")
            checks = [line[6:].strip() for line in section(text, "Checks").splitlines() if line.startswith("- [ ]")]
            blocks, table = table_rows(section(text, "Building blocks"))
            if not checks:
                raise PageError(f"{page_id}.md: Checks has no '- [ ] ' items")
            if not blocks or any(len(row) != 3 for row in blocks):
                raise PageError(f"{page_id}.md: Building blocks needs a table with the columns Building block, Kind, You need it when")
            not_yet = [re.sub(r"^\[(.+)\]\(.*\)$", r"\1", re.match(r"- \*\*(.+?)\*\*", line).group(1))
                       for line in section(text, "Elsa 4 capabilities used").splitlines()
                       if line.startswith("- **") and line.rstrip().endswith(NOT_YET)]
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
                "notYetOnDefaultHost": not_yet,
                "buildingBlocks": [{"name": row[0], "kind": row[1], "neededWhen": row[2]} for row in blocks],
                "checks": checks,
            })
            checks_out.append(f"### [{meta['title']}]({page_id}.md)\n\n" + "\n".join("- [ ] " + c for c in checks) + "\n")
            provided_out.append(f"### [{meta['title']}]({GUIDE_FROM_BUILDING}{page_id}.md)\n\n" + from_building(table) + "\n")
            index.append(f"- [{meta['title']}]({page_id}.md)")
        index.append("")

    index_head = (
        "# Best practices\n\n"
        "This guide shows how to solve the problems of a business process with Elsa 4 workflows. "
        "Each page takes one thing that a process must do and tells how to model it in a workflow.\n\n"
        "The guide is for the **workflow engineer**: the person who draws the workflow. "
        "Some practices need [building blocks](extending-the-toolbox.md) that the diagram does not show: activities built in code, connections, "
        "functions, permissions and settings. Each page names the building blocks that it needs and when you need them. "
        "Then you know what to ask for. "
        "The platform team builds these building blocks. "
        "[Building capabilities](../solution/building-capabilities.md), in [Building and running](../solution/README.md), tells the platform team what each page asks of it. "
        "The [glossary](../glossary.md) explains the words.\n\n"
        "The Elsa 4 documentation has three layers. Reference tells what exists. "
        "[Building and running](../solution/README.md) tells how the platform team builds building blocks, and how it configures and tests a solution. "
        "This guide tells how to model business problems. Detail about the build is in Building and running, not here.\n\n"
        "Every problem page has the same parts:\n\n"
        "- **Problem**: what the process must do, and what fails with the quick way.\n"
        "- **What Elsa 4 does for you**: what Elsa 4 already does or keeps, so that nobody draws it again.\n"
        "- **Practice**: the rule, with a small diagram, and a table where you must choose.\n"
        "- **Why**: what the practice protects.\n"
        "- **Rules**: the rules that follow from it.\n"
        "- **In the workflow**: the steps in the designer.\n"
        "- **Building blocks**: what must be in the toolbox or around the process, and the sign that it is missing.\n"
        "- **Elsa 4 capabilities used**: the activities and features that the page relies on. An activity links to its page in the [reference](../reference/README.md). "
        "The page describes a capability marked *Not yet run by the default host* in its designed form. The default host refuses it today.\n"
        "- **Checks**: what a reviewer ticks before someone publishes a workflow. "
        "The same checks find the problems in workflows that already exist.\n\n"
        "The guide is for any business process. Its examples come from an insurance company, such as a policy, a claim or an application. "
        "One domain lets the examples connect across pages. The practices do not depend on that domain.\n\n"
        "Start with the [principles](principles.md). Then read the pages for the problems of your process.\n\n"
        "AI assistants can also read the guide. Take the pages that your organisation needs. Let your own "
        "assistant make its skills from them, for example to draw workflows, to ask for building blocks or to review. "
        "`catalogue.json` gives every page in a form that a tool can read. The guide follows what Elsa 4 offers. "
        "When a capability changes, the pages that name it change with it.\n\n"
    )
    index_tail = (
        "## Building blocks\n\n"
        "- [Extending the toolbox](extending-the-toolbox.md)\n"
        "- [Building capabilities](../solution/building-capabilities.md)\n\n"
        "## For reviews\n\n"
        "- [Review checklist](review-checklist.md)\n\n"
        "## Coming from Elsa 3\n\n"
        f"- [Migrating from Elsa 3]({MIGRATION}/README.md)\n\n"
        "## Further reading\n\n"
        "The guide rests on established practice in business process automation. These sources give more detail:\n\n"
        "- Jan Mendling, Hajo Reijers and Wil van der Aalst, *Seven Process Modeling Guidelines*: rules for a model people can read.\n"
        "- Bruce Silver, *BPMN Method and Style*: labels, hierarchy and named end states.\n"
        "- Jakob Freund and Bernd Ruecker, *Real-Life BPMN*: executable models, and business against technical errors.\n"
        "- The Workflow Patterns initiative: patterns for control flow, data, people and exceptions.\n"
        "- The Decision Model and Notation (DMN) standard: decisions apart from the process flow.\n"
        "- Gregor Hohpe and Bobby Woolf, *Enterprise Integration Patterns*: correlation, repeat-safe receivers, claim check.\n"
        "- Hector Garcia-Molina and Kenneth Salem, *Sagas*: undoing completed steps.\n"
        "- Marlon Dumas, Marcello La Rosa, Jan Mendling and Hajo Reijers, *Fundamentals of Business Process Management*: the lifecycle from discovery to monitoring.\n\n"
        "## For tools\n\n"
        "`catalogue.json` in this folder lists every page with its id, principles, capabilities, building blocks and checks. "
        "It also lists the capabilities that the default host does not run yet. "
        "A script makes `catalogue.json` from the pages. The same script makes this index, the review checklist and the tables on Building capabilities. "
        "Change a page. Then run `python tools/docs/best-practices/generate.py`.\n"
    )
    with io.open(os.path.join(HERE, "head-checks.md"), encoding="utf-8") as handle:
        head_checks = handle.read()
    with io.open(os.path.join(HERE, "head-building.md"), encoding="utf-8") as handle:
        head_building = handle.read()
    return {
        "README.md": index_head + "\n".join(index) + "\n" + index_tail,
        "review-checklist.md": head_checks + "\n".join(checks_out),
        BUILDING: head_building + "\n".join(provided_out),
        "catalogue.json": json.dumps({"guide": "elsa-4-best-practices", "pages": catalogue}, indent=2, ensure_ascii=False) + "\n",
    }


def main():
    check = "--check" in sys.argv[1:]
    stale = []
    try:
        files = build()
    except PageError as error:
        print(error)
        return 1
    for name, content in files.items():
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
