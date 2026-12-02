# Finda AI Service

The AI "brain" of Finda (formerly Rafiq): understands natural requests in
Egyptian Arabic, Franco-Arabic, or English, asks clarifying questions, and
decides when to search. It NEVER touches the database — the .NET backend
owns that.

## Setup

Requires Python 3.10+.

```bash
pip install -r requirements.txt
cp .env.example .env   # fill in your keys yourself; never commit .env
```

`.env` keys:
- `LLM_PROVIDER`: `openai_compat`, `gemini_native`, or `chatgpt_http`
- `LLM_API_KEY`: your key
- `LLM_BASE_URL`: e.g. `https://generativelanguage.googleapis.com` (gemini_native)
  or `https://api.openai.com/v1` (openai_compat) — leave empty for Gemini default
- `LLM_MODEL`: e.g. `gemini-3.8-flash` (current default per Google docs, Oct 2026)
- `REQUEST_TIMEOUT_SECONDS`: whole `POST /parse` budget (default 25)
- `CIRCUIT_BREAKER_FAILURES` / `CIRCUIT_BREAKER_COOLDOWN_SECONDS`: open after N consecutive failures, then one trial (defaults 5 and 30)
- `RATE_LIMIT_REQUESTS` / `RATE_LIMIT_WINDOW_SECONDS`: per `X-User-Id`; missing header shares one anonymous bucket (defaults 30 and 60)

## Layout

- `app/ai/base.py` — abstract `LLMProvider` (unchanged)
- `app/ai/openai_compat.py` — OpenAI-compatible implementation
- `app/ai/gemini_native.py` — native Gemini API (google-genai SDK, Interactions API)
- `app/ai/chatgpt_http.py` — internal ChatGPT HTTP server (`LLM_PROVIDER=chatgpt_http`)
- `app/ai/schemas.py` — Pydantic `Intent` enum, per-intent field models,
  `REQUIRED_FIELDS`, `ExtractionResult`
- `app/ai/parser.py` — `parse_request(text, history, intent=None)`:
  classify (temporary LLM fallback until the router lands) → extract fields
  for the intent → compute `missing_fields` in code → one clarifying question
  if anything required is missing
- `prompts/classify.txt` — temporary classifier prompt (replaces `intent.txt`)
- `prompts/extract_<intent>.txt` — one extraction prompt per intent that has
  fields, with Egyptian Arabic + Franco-Arabic few-shot examples.
  `app_help` and `unknown` have no fields, so they have no extract prompt.
- `app/ai/app_help.py` — app-help handler interface. Callers use
  `get_app_help_handler()` only. A teammate owns the RAG implementation.
- `prompts/app_info.md` — obsolete. App help answers come from the RAG
  handler, not from this file.

## Tests

Unit tests (no network, FakeProvider). `eval/eval_set.csv` has multi-turn rows via the `history` column; the caller must pass the assistant's clarifying questions in history.

```bash
python -m pytest
```

Run the API (this process does not touch the database and does not call
the .NET backend):

```bash
uvicorn app.main:app --host 0.0.0.0 --port 8000
```

Manual smoke test (uses the REAL provider from .env, needs a key):

```bash
python scripts/manual_test.py
```


## App-help RAG integration

The RAG module is integrated behind the existing `get_app_help_handler()` interface.
The existing intent router/parser/replies flow is unchanged: `app_help` calls the
handler, while action intents continue through their existing paths.

### Files
- `app/ai/help_app/rag.py`: Cohere embeddings + local Qdrant retrieval/chunking.
- `app/ai/help_app/app_help.py`: retrieval + optional grounded answer generation.
- `app/ai/help_app/llm.py`: optional Cohere Chat generation.
- `app/ai/app_help.py`: async Finda adapter; blocking work runs in FastAPI's threadpool.
- `app/ai/help_app/docs/`: add reviewed Markdown app documentation here.

### Configure and build
1. Install `requirements.txt`.
2. Set `COHERE_API_KEY` in your local `.env` (never commit it).
3. Add reviewed `.md` docs under `app/ai/help_app/docs/`.
4. Stop the API and run:
   `python scripts/build_app_help_index.py --force`
5. Start the API normally. No separate endpoint or change to the request schema is needed.

If docs are not present, the service remains available and app-help safely falls back
to its existing `NOT_AVAILABLE` reply. The RAG uses a local on-disk Qdrant store;
run one application worker per shared local Qdrant path. Rebuild the index after docs
change. The first query can initialize/build the index if docs are present, so prefer
running the build script before deployment.

### Python version / tests
The source syntax is compatible with Python 3.12, but dependency/runtime compatibility
must be confirmed in a clean Python 3.12 environment. Run `python -m pytest` there.
The actual Cohere API calls also require a valid key and network access.
