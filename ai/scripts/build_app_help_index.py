"""Validate app-help Markdown docs and build the local Qdrant index.

Run from the Finda project root with the API stopped:
    python scripts/build_app_help_index.py --force

Doc errors are printed as warnings and the index is still built (the docs are
drafts until the team agrees on the content). Before launch, run with --strict
to make doc errors block the build again:
    python scripts/build_app_help_index.py --force --strict
"""
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from dotenv import load_dotenv
load_dotenv(ROOT / ".env")

from app.ai.help_app.doccheck import check_docs
from app.ai.help_app.rag import Retriever

if __name__ == "__main__":
    errors = [issue for issue in check_docs() if issue.level == "ERROR"]
    if errors:
        for issue in errors:
            print(issue)
        if "--strict" in sys.argv:
            raise SystemExit(f"{len(errors)} documentation error(s); index was not built.")
        print(f"WARNING: {len(errors)} documentation error(s) ignored (use --strict to block).")
    count = Retriever().build_index(force="--force" in sys.argv)
    print(f"App-help index ready: {count} chunks")
