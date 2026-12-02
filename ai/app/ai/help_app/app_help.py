"""Synchronous RAG orchestration used by Finda's async adapter."""
from __future__ import annotations

import logging
import os
from pathlib import Path
from typing import Callable

from .rag import Hit, Retriever, get_retriever

log = logging.getLogger(__name__)
MIN_SCORE = float(os.getenv("APP_HELP_MIN_SCORE", "0.35"))
USE_LLM = os.getenv("APP_HELP_USE_LLM", "1").strip().lower() in {"1", "true", "yes", "on"}
NOT_FOUND_REPLY = "معلش، دي المعلومة ملقيتش."
ERROR_REPLY = "معلش، حصلت مشكلة وأنا بدور على الإجابة. جرّب تاني بعد شوية."
PROMPT_PATH = Path(__file__).resolve().parent / "app_help_prompt.txt"
LLMFn = Callable[[str], str]


def _build_prompt(question: str, hits: list[Hit]) -> str:
    template = PROMPT_PATH.read_text(encoding="utf-8")
    context = "\n\n---\n\n".join(
        f"{h.chunk.heading}\n{h.chunk.answer or h.chunk.text}" for h in hits
    )
    return template.replace("{context}", context).replace("{question}", question)


_NOT_FOUND_CORE = NOT_FOUND_REPLY.rstrip(".")


def _is_not_found(text: str) -> bool:
    """True if the model said "not found", even with quotes or no final period."""
    return text.strip().strip('"\'\u201c\u201d\u00ab\u00bb.').strip() == _NOT_FOUND_CORE


def _direct_reply(hit: Hit) -> str:
    return (hit.chunk.answer or hit.chunk.text.split("\n", 1)[-1]).strip()


def _result(text: str, score: float | None = None) -> dict:
    return {
        "intent": "app_help",
        "fields": {},
        "missing_fields": [],
        "clarifying_question": None,
        "reply_text": text,
        "next_action": "reply",
        "score": score,
    }


def handle_app_help(
    question: str,
    retriever: Retriever | None = None,
    llm_fn: LLMFn | None = None,
    min_score: float = MIN_SCORE,
) -> dict:
    try:
        retriever = retriever or get_retriever()
        hits = retriever.search(question)
    except Exception:
        log.exception("RAG retrieval failed")
        return _result(ERROR_REPLY)

    if not hits or hits[0].score < min_score:
        return _result(NOT_FOUND_REPLY)
    good = [h for h in hits if h.score >= min_score]

    if llm_fn is None and USE_LLM:
        from .llm import cohere_chat
        llm_fn = cohere_chat
    if llm_fn is None:
        return _result(_direct_reply(good[0]), good[0].score)

    try:
        text = llm_fn(_build_prompt(question, good)).strip()
    except Exception:
        log.exception("RAG generation failed; falling back to best chunk")
        return _result(_direct_reply(good[0]), good[0].score)
    if not text or _is_not_found(text):
        return _result(NOT_FOUND_REPLY, good[0].score)
    return _result(text, good[0].score)
