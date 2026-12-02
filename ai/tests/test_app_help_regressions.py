"""Regression tests for the app-help RAG package (prompt formatting, cold-start race)."""
import threading

from app.ai.help_app import app_help as ah
from app.ai.help_app import rag
from app.ai.help_app.rag import Chunk, Hit


def _hit(heading: str, answer: str, score: float = 0.8) -> Hit:
    return Hit(Chunk("faq.md", heading, f"faq - {heading}\n{answer}", answer), score)


def test_prompt_uses_real_newlines_not_literal_backslash_n():
    prompt = ah._build_prompt("ازاي اطلب؟", [_hit("الطلب", "اختار الخدمة"), _hit("الدفع", "كاش")])
    assert "\\n" not in prompt  # no literal backslash + n leaking into the LLM prompt
    assert "الطلب\nاختار الخدمة\n\n---\n\nالدفع\nكاش" in prompt


def test_direct_reply_drops_title_line_when_answer_is_empty():
    hit = Hit(Chunk("x.md", "عنوان", "عنوان\nسطر اول\nسطر تاني", ""), 0.9)
    assert ah._direct_reply(hit) == "سطر اول\nسطر تاني"


def test_not_found_is_detected_even_if_model_adds_quotes_or_drops_the_period():
    assert ah._is_not_found(ah.NOT_FOUND_REPLY)
    assert ah._is_not_found('"معلش، دي المعلومة ملقيتش."')
    assert ah._is_not_found("معلش، دي المعلومة ملقيتش")
    assert not ah._is_not_found("الدفع كاش عند الاستلام")


def test_get_retriever_survives_concurrent_first_requests(monkeypatch, tmp_path):
    monkeypatch.setattr(rag, "QDRANT_PATH", str(tmp_path / "q"))
    monkeypatch.setattr(rag, "_retriever", None)
    monkeypatch.setattr(rag.Retriever, "build_index", lambda self, *a, **k: 0)

    n = 8
    barrier, errors, got = threading.Barrier(n), [], []

    def worker():
        barrier.wait()
        try:
            got.append(rag.get_retriever())
        except Exception as exc:  # noqa: BLE001
            errors.append(exc)

    threads = [threading.Thread(target=worker) for _ in range(n)]
    [t.start() for t in threads]
    [t.join() for t in threads]

    assert not errors
    assert len({id(r) for r in got}) == 1  # everyone got the same singleton
    got[0].client.close()
