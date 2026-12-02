from app.ai.app_help import RagAppHelpHandler


def test_missing_docs_returns_none(monkeypatch, tmp_path):
    from app.ai.help_app import rag

    monkeypatch.setattr(rag, "DOCS_DIR", tmp_path / "not-created")
    assert RagAppHelpHandler._answer_sync("ازاي استخدم التطبيق؟") is None
