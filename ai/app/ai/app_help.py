"""Finda app-help adapter backed by the local Cohere + Qdrant RAG package.

The docs are intentionally optional at checkout time. Until docs are supplied and
indexed, the handler returns None and Finda uses its existing safe fallback.
"""
from __future__ import annotations

import logging
from typing import Protocol

from fastapi.concurrency import run_in_threadpool
from pydantic import BaseModel

from .base import Message

logger = logging.getLogger(__name__)


class AppHelpAnswer(BaseModel):
    text: str
    score: float | None = None


class AppHelpHandler(Protocol):
    async def answer(self, question: str, history: list[Message]) -> AppHelpAnswer | None:
        ...


class RagAppHelpHandler:
    """Run blocking document, embedding, Qdrant and LLM calls off the event loop."""

    async def answer(self, question: str, history: list[Message]) -> AppHelpAnswer | None:
        # The current RAG is single-turn; history is accepted for Finda's interface
        # but not used until conversational query rewriting is implemented.
        return await run_in_threadpool(self._answer_sync, question)

    @staticmethod
    def _answer_sync(question: str) -> AppHelpAnswer | None:
        from .help_app.rag import DOCS_DIR, load_chunks
        if not DOCS_DIR.exists() or not load_chunks(DOCS_DIR):
            logger.warning("app_help_docs_missing; add reviewed Markdown docs to %s", DOCS_DIR)
            return None

        from .help_app.app_help import NOT_FOUND_REPLY, handle_app_help
        result = handle_app_help(question)
        if not result.get("reply_text") or result.get("next_action") != "reply":
            return None
        if result["reply_text"] == NOT_FOUND_REPLY:
            return None
        return AppHelpAnswer(text=result["reply_text"], score=result.get("score"))


_handler: AppHelpHandler | None = None


def get_app_help_handler() -> AppHelpHandler:
    """Return the process-wide RAG handler; callers should use this factory."""
    global _handler
    if _handler is None:
        _handler = RagAppHelpHandler()
    return _handler
