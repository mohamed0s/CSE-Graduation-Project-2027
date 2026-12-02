"""Static checks for prompts/app_docs/*.md.  Run BEFORE indexing (scripts/check_docs.py).

ERROR   = would make the bot answer wrongly / leak text to users -> build_index refuses.
WARNING = quality problem (unverified draft, weak retrieval) -> reported, not blocking
          (use --strict to make warnings blocking, e.g. before deploy).
"""
from __future__ import annotations

import re
from dataclasses import dataclass
from pathlib import Path

from .rag import DOCS_DIR, EXCLUDE_FILES, _split_variants, _strip_frontmatter

MIN_ANSWER_CHARS = 25

# text written for the doc author (not for end users) that must not be indexed
PLACEHOLDER = re.compile(r"TODO|TBD|XXX|اكتبي|سيبي|\(\.\.\.\)|\[\.\.\.\]|lorem ipsum|\.example\b", re.I)
# instructions to the assistant belong in prompts/app_help.txt, not in the docs
META_INSTRUCTION = re.compile(r"المساعد\s+(يقول|يوجه|يرد|مايخمنش|ميخمنش)|لو المستخدم سأل")
DRAFT_MARK = re.compile("\u26a0")
_HEADING_LINE = re.compile(r"(?m)^(#{1,3})[ \t]+(.*?)[ \t]*$")


@dataclass
class Issue:
    level: str  # "ERROR" | "WARNING"
    file: str
    heading: str
    message: str

    def __str__(self) -> str:
        where = f"{self.file} > {self.heading}" if self.heading else self.file
        return f"{self.level:<7} {where}: {self.message}"


def _sections(body: str) -> list[tuple[int, str, str]]:
    """[(level, heading, text)] using the same heading rule as rag.load_chunks."""
    ms = list(_HEADING_LINE.finditer(body))
    out = []
    for i, m in enumerate(ms):
        end = ms[i + 1].start() if i + 1 < len(ms) else len(body)
        out.append((len(m.group(1)), m.group(2).strip(), body[m.end():end].strip()))
    return out


def check_docs(docs_dir: Path = DOCS_DIR) -> list[Issue]:
    docs_dir = Path(docs_dir)
    files = [p for p in sorted(docs_dir.glob("*.md")) if p.name not in EXCLUDE_FILES and not p.name.startswith("_")]
    if not files:
        return [Issue("ERROR", str(docs_dir), "", "no .md docs found")]

    issues: list[Issue] = []
    total = no_variants = drafts = 0
    for path in files:
        raw = path.read_text(encoding="utf-8")
        body, _ = _strip_frontmatter(raw)
        secs = _sections(body)
        if not secs:
            issues.append(Issue("WARNING", path.name, "", "no headings: split by paragraphs (use '## ' sections, one question per section)"))
            continue
        seen: set[str] = set()
        for level, heading, text in secs:
            if not text:
                if level >= 2:
                    issues.append(Issue("WARNING", path.name, heading, "empty section (skipped by the indexer)"))
                continue
            if heading in seen:
                issues.append(Issue("ERROR", path.name, heading, "duplicate heading in the same file"))
            seen.add(heading)
            total += 1
            if PLACEHOLDER.search(text):
                issues.append(Issue("ERROR", path.name, heading, "placeholder text left in the section (note to the author)"))
            if META_INSTRUCTION.search(text):
                issues.append(Issue("ERROR", path.name, heading, "instruction to the assistant inside the docs (move it to prompts/app_help.txt)"))
            if DRAFT_MARK.search(text):
                drafts += 1
            emb, answer = _split_variants(DRAFT_MARK.sub("", text))
            if answer == emb:
                no_variants += 1
                first, _, rest = answer.partition("\n")
                if " / " in first and rest.strip():
                    issues.append(Issue("WARNING", path.name, heading, "first line looks like question variants but has no '?' / '؟', so it is NOT recognised and will be shown to users"))
            if len(answer.strip()) < MIN_ANSWER_CHARS:
                issues.append(Issue("WARNING", path.name, heading, f"very short answer (<{MIN_ANSWER_CHARS} chars): short chunks match too many questions"))
    if drafts:
        issues.append(Issue("WARNING", "(all files)", "", f"{drafts} of {total} sections still carry the draft marker: verify the facts, then delete the marker"))
    if no_variants:
        issues.append(Issue("WARNING", "(all files)", "", f"{no_variants} of {total} sections have no question-variants line (first line 'a? / b / how to c'): retrieval is much better with it"))
    return issues
