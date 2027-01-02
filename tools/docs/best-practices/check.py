#!/usr/bin/env python3
"""Checks the best-practices guide against TEMPLATE.md. It writes nothing.

Run from anywhere:  python tools/docs/best-practices/check.py
"""
import io
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
DOCS = os.path.normpath(os.path.join(HERE, "..", "..", "..", "website", "docs"))
GUIDE = os.path.join(DOCS, "best-practices")
SECTIONS = ["The problem", "What to do", "When to use this", "Common mistakes", "Model it in Elsa 4",
            "Check yourself", "How sure are we?", "Sources"]
LABELS = {"**Measured**", "**Defined**", "**Established practice**", "**Our choice**"}
CATALOGUE = "building-blocks.md"
BLOCKS = "### Building blocks to ask for"
ENTRY = ["Ask for it when", "Add to your request", "How you use it", "Know this"]
NO_BLOCKS = {"ask-for-a-building-block.md"}
NOT_YET = "*Not yet run by the default host.*"
MAX_WORDS = 25


def read(path):
    with io.open(path, encoding="utf-8") as handle:
        return handle.read()


def without_code(text):
    return re.sub(r"^```.*?^```", "", text, flags=re.S | re.M)


def section(text, name):
    match = re.search(r"^## " + re.escape(name) + r"\n(.*?)(?=^## |\Z)", text, re.S | re.M)
    return match.group(1) if match else ""


def anchors(text):
    return {re.sub(r"[^\w\- ]", "", line.lstrip("#").strip().lower()).replace(" ", "-")
            for line in without_code(text).splitlines() if line.startswith("#")}


def broken_links(path, text):
    for target in re.findall(r"\]\(([^)\s]+)\)", without_code(text)):
        if re.match(r"[a-z]+:", target):
            continue
        name, _, anchor = target.partition("#")
        full = os.path.normpath(os.path.join(os.path.dirname(path), name)) if name else path
        if not os.path.exists(full):
            yield f"link to a missing file: {target}"
        elif anchor and full.endswith(".md") and anchor not in anchors(read(full)):
            yield f"link to a missing heading: {target}"


def long_sentences(text):
    text = re.sub(r"`[^`]*`|\[[^\]]*\]\([^)]*\)", "Link", without_code(text))
    for line in text.splitlines():
        for cell in line.strip("|").split("|") if line.startswith("|") else [line]:
            for sentence in re.split(r"(?<=[.!?:])\s+", cell):
                if len(re.findall(r"\w[\w'’-]*", sentence)) > MAX_WORDS:
                    yield f"sentence of more than {MAX_WORDS} words: {sentence.strip()[:80]}"


def page_problems(path, text):
    found = [line[3:].strip() for line in without_code(text).splitlines() if line.startswith("## ")]
    if found != SECTIONS:
        yield f"the sections are {found}, and the template asks for {SECTIONS}"
        return
    if not re.match(r"# [^\n]+\n\n> \*\*In one sentence:\*\* \S", text):
        yield "the page does not start with a title and 'In one sentence'"
    elsa = section(text, "Model it in Elsa 4")
    if text.count(NOT_YET) != elsa.count(NOT_YET) or text.count(NOT_YET) > 1:
        yield "the marker belongs once, in 'Model it in Elsa 4'"
    if NOT_YET in elsa and "**Until then:**" not in elsa:
        yield "the marker needs an 'Until then' text"
    for name in ("The problem", "What to do"):
        if "Elsa" in section(text, name):
            yield f"'{name}' names the product"
    if len(re.findall(r"^\| .+ \| .+ \| .+ \|$", section(text, "Common mistakes"), re.M)) < 3:
        yield "'Common mistakes' needs a table with three columns"
    if not 3 <= section(text, "Check yourself").count("- [ ] ") <= 5:
        yield "'Check yourself' needs three to five items"
    if os.path.basename(path) not in NO_BLOCKS and (BLOCKS not in elsa or CATALOGUE + "#" not in elsa.split(BLOCKS)[-1]):
        yield f"'Model it in Elsa 4' needs '{BLOCKS}' with links to {CATALOGUE}"
    rows = [row.strip().strip("|").split("|") for row in section(text, "How sure are we?").splitlines() if row.startswith("|")][2:]
    if not rows or any(len(row) != 3 or row[1].strip() not in LABELS for row in rows):
        yield "'How sure are we?' has a row without a known label"
    if not re.search(r"^- .*\]\(https://.+\)", section(text, "Sources"), re.M):
        yield "'Sources' has no source"


def catalogue_problems(text):
    for entry in re.findall(r"^## (.+)$", text, re.M):
        body = section(text, entry)
        if "- **" in body and re.findall(r"^- \*\*(.+?):\*\*", body, re.M) != ENTRY:
            yield f"the entry '{entry}' needs {ENTRY} in this order"
        if NOT_YET in body and "**Until then:**" not in body:
            yield f"the entry '{entry}' needs an 'Until then' text"


def main():
    problems = []
    index = read(os.path.join(GUIDE, "README.md"))
    summary = read(os.path.join(DOCS, "SUMMARY.md"))
    for name in sorted(os.listdir(GUIDE)):
        path = os.path.join(GUIDE, name)
        if not name.endswith(".md"):
            problems.append(f"{name}: not a page")
            continue
        text = read(path)
        found = list(broken_links(path, text)) + list(long_sentences(text))
        if re.search(r"elsa[ -]?3|\bELS3", text, re.I):
            found.append("names Elsa 3")
        if name != "README.md":
            found += catalogue_problems(text) if name == CATALOGUE else page_problems(path, text)
            if f"]({name})" not in index:
                found.append("not in README.md")
            if f"](best-practices/{name})" not in summary:
                found.append("not in SUMMARY.md")
        problems += [f"{name}: {problem}" for problem in found]
    print("\n".join(problems) if problems else "The guide follows the template.")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
