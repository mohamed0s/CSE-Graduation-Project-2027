"""Optional LLM step for help_app: turns the retrieved chunks into a short Egyptian-Arabic reply.

Uses Cohere Chat (same COHERE_API_KEY as the embeddings).  If your service already has an
LLM client (the one the intent parser uses), skip this file and pass your own function:

    handle_app_help(question, llm_fn=lambda prompt: my_client_call(prompt))
"""
from __future__ import annotations

import os

CHAT_MODEL = os.getenv("COHERE_CHAT_MODEL", "command-a-03-2025")
MAX_TOKENS = int(os.getenv("APP_HELP_MAX_TOKENS", "300"))

_client = None


def _get_client():
    global _client
    if _client is None:
        import cohere

        api_key = os.getenv("COHERE_API_KEY")
        if not api_key:
            raise RuntimeError("COHERE_API_KEY is not set")
        _client = cohere.ClientV2(
            api_key=api_key,
            timeout=float(os.getenv("COHERE_TIMEOUT_SECONDS", "20")),
        )
    return _client


def cohere_chat(prompt: str) -> str:
    """prompt -> reply text (temperature 0 so the 'not found' rule is applied consistently)."""
    resp = _get_client().chat(
        model=CHAT_MODEL,
        messages=[{"role": "user", "content": prompt}],
        temperature=0.0,
        max_tokens=MAX_TOKENS,
    )
    # content may also contain "thinking" items on reasoning models; keep text only
    return "".join(c.text for c in resp.message.content if getattr(c, "type", "") == "text").strip()
