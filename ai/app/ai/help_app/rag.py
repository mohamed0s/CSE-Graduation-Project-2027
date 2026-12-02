"""RAG for help_app: Cohere embeddings + local Qdrant.

Docs live in prompts/app_docs/*.md. Each "## heading" section is one chunk.
"""
from __future__ import annotations

import hashlib
import os
import re
import threading
from dataclasses import dataclass
from pathlib import Path
from typing import Callable

from qdrant_client import QdrantClient
from qdrant_client.models import Distance, PointStruct, VectorParams

PACKAGE_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = PACKAGE_DIR.parents[2]
DOCS_DIR = Path(os.getenv("RAG_DOCS_DIR", str(PACKAGE_DIR / "docs"))).resolve()
QDRANT_PATH = os.getenv("QDRANT_PATH", str(PROJECT_ROOT / "data" / "qdrant_app_help"))
COLLECTION = os.getenv("QDRANT_COLLECTION", "app_docs")
EMBED_MODEL = os.getenv("COHERE_EMBED_MODEL", "embed-multilingual-v3.0")
EMBED_DIM = int(os.getenv("COHERE_EMBED_DIM", "1024"))
TOP_K = int(os.getenv("RAG_TOP_K", "3"))
MAX_CHUNK_CHARS = 1500

# embed_fn(texts, input_type) -> list of vectors.  input_type: "search_document" | "search_query"
EmbedFn = Callable[[list[str], str], list[list[float]]]


@dataclass
class Chunk:
    source: str
    heading: str
    text: str          # used for embedding (title + heading + question variants + body)
    answer: str = ""   # shown to the user (no title, no question-variants line)


@dataclass
class Hit:
    chunk: Chunk
    score: float


# ---------- chunking ----------
def _split_long(text: str, limit: int = MAX_CHUNK_CHARS) -> list[str]:
    if len(text) <= limit:
        return [text]
    parts, cur = [], ""
    for para in text.split("\n\n"):
        if cur and len(cur) + len(para) > limit:
            parts.append(cur.strip())
            cur = ""
        cur += para + "\n\n"
    if cur.strip():
        parts.append(cur.strip())
    return parts


EXCLUDE_FILES = {"README.md"}  # files in the docs folder that are not app content

# Draft "needs review" marker used while writing the docs. It must never reach the user
# (answers are returned as-is), so it is removed before chunking. scripts/check_docs.py
# still reports it so the underlying facts get verified.
_DRAFT_MARK = re.compile("[ \\t]*\u26a0\ufe0f?")


def strip_draft_marks(text: str) -> str:
    return _DRAFT_MARK.sub("", text)

_VARIANTS_LINE = re.compile(r"[?؟]")


def _split_variants(piece: str) -> tuple[str, str]:
    """If the first line is a list of alternative phrasings of the question
    ("a? / b / how to c"), keep it for embedding only. Returns (text_for_embedding_body, answer)."""
    first, _, rest = piece.partition("\n")
    if " / " in first and _VARIANTS_LINE.search(first) and rest.strip():
        return piece, rest.strip()
    return piece, piece


_FRONTMATTER = re.compile(r"\A\s*---\s*\n(.*?)\n---\s*\n", re.S)
_HEADING = re.compile(r"(?m)^#{1,3}[ \t]+")


def _strip_frontmatter(raw: str) -> tuple[str, str | None]:
    """Remove a YAML front-matter block; return (body, title-if-any)."""
    m = _FRONTMATTER.match(raw)
    if not m:
        return raw, None
    t = re.search(r"(?m)^title:\s*(.+)$", m.group(1))
    return raw[m.end():], (t.group(1).strip().strip("\"'") if t else None)


def load_chunks(docs_dir: Path = DOCS_DIR) -> list[Chunk]:
    """One chunk per heading section (#, ## or ###). Front-matter is ignored."""
    chunks: list[Chunk] = []
    for path in sorted(Path(docs_dir).glob("*.md")):
        if path.name in EXCLUDE_FILES or path.name.startswith("_"):
            continue
        body_all, fm_title = _strip_frontmatter(strip_draft_marks(path.read_text(encoding="utf-8")))
        doc_title = fm_title or path.stem
        sections = _HEADING.split(body_all)
        if len(sections) < 2:  # no headings at all: paragraph-based chunks
            for piece in _split_long(body_all.strip(), 800):
                if piece:
                    chunks.append(Chunk(path.name, doc_title, f"{doc_title}\n{piece}", piece))
            continue
        for sec in sections[1:]:  # sections[0] = text before the first heading
            heading, _, body = sec.partition("\n")
            heading, body = heading.strip(), body.strip()
            if not body:
                continue
            for piece in _split_long(body):
                emb_body, answer = _split_variants(piece)
                chunks.append(Chunk(path.name, heading, f"{doc_title} - {heading}\n{emb_body}", answer))
    return chunks


def docs_fingerprint(chunks: list[Chunk]) -> str:
    h = hashlib.sha256()
    for c in chunks:
        h.update((c.text + "\x00" + c.answer).encode("utf-8"))
    return h.hexdigest()


# ---------- Cohere embedder ----------
_co_client = None


def _cohere_client():
    global _co_client
    if _co_client is None:
        import cohere

        api_key = os.getenv("COHERE_API_KEY")
        if not api_key:
            raise RuntimeError("COHERE_API_KEY is not set")
        _co_client = cohere.ClientV2(
            api_key=api_key,
            timeout=float(os.getenv("COHERE_TIMEOUT_SECONDS", "20")),
        )
    return _co_client


def cohere_embed(texts: list[str], input_type: str) -> list[list[float]]:
    client = _cohere_client()
    out: list[list[float]] = []
    for i in range(0, len(texts), 90):  # Cohere limit: 96 texts per call
        resp = client.embed(
            texts=texts[i : i + 90],
            model=EMBED_MODEL,
            input_type=input_type,
            embedding_types=["float"],
        )
        out.extend(resp.embeddings.float_)
    return out


# ---------- retriever ----------
class Retriever:
    def __init__(self, embed_fn: EmbedFn = cohere_embed, client: QdrantClient | None = None):
        self.embed_fn = embed_fn
        if client is None:
            Path(QDRANT_PATH).parent.mkdir(parents=True, exist_ok=True)
            self.client = QdrantClient(path=QDRANT_PATH)
        else:
            self.client = client
        self._chunks: list[Chunk] = []

    def build_index(self, docs_dir: Path = DOCS_DIR, force: bool = False) -> int:
        """(Re)build the collection if the docs changed. Returns number of chunks."""
        chunks = load_chunks(docs_dir)
        if not chunks:
            raise RuntimeError(f"No markdown chunks found in {docs_dir} (need '## ' sections)")
        fp = docs_fingerprint(chunks)
        self._chunks = chunks

        if not force and self.client.collection_exists(COLLECTION):
            info = self.client.get_collection(COLLECTION)
            if info.points_count == len(chunks) and self._stored_fp() == fp:
                return len(chunks)

        if self.client.collection_exists(COLLECTION):
            self.client.delete_collection(COLLECTION)
        self.client.create_collection(
            COLLECTION, vectors_config=VectorParams(size=EMBED_DIM, distance=Distance.COSINE)
        )
        vectors = self.embed_fn([c.text for c in chunks], "search_document")
        points = [
            PointStruct(
                id=i,
                vector=vec,
                payload={"source": c.source, "heading": c.heading, "text": c.text,
                         "answer": c.answer, "fp": fp},
            )
            for i, (c, vec) in enumerate(zip(chunks, vectors))
        ]
        self.client.upsert(COLLECTION, points=points)
        return len(chunks)

    def _stored_fp(self) -> str | None:
        pts, _ = self.client.scroll(COLLECTION, limit=1, with_payload=True)
        return pts[0].payload.get("fp") if pts else None

    def search(self, query: str, top_k: int = TOP_K) -> list[Hit]:
        qvec = self.embed_fn([query], "search_query")[0]
        res = self.client.query_points(COLLECTION, query=qvec, limit=top_k, with_payload=True)
        return [
            Hit(
                Chunk(p.payload["source"], p.payload["heading"], p.payload["text"], p.payload.get("answer", "")),
                p.score,
            )
            for p in res.points
        ]


_retriever: Retriever | None = None
_retriever_lock = threading.Lock()


def get_retriever() -> Retriever:
    """Lazy singleton: opens Qdrant and builds the index on first use if needed.

    Thread-safe: requests run in a threadpool, and local Qdrant allows only one
    client per folder, so two first requests must not both create a Retriever.
    """
    global _retriever
    if _retriever is None:
        with _retriever_lock:
            if _retriever is None:
                r = Retriever()
                try:
                    r.build_index()
                except Exception:
                    r.client.close()  # release the folder lock so the next call can retry
                    raise
                _retriever = r
    return _retriever
