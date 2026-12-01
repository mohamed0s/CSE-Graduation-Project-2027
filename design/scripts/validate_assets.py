
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[1]

# Allowed formats for each design directory.
ALLOWED_FORMATS = {
    "assets/icons": {".svg"},
    "assets/images": {".png", ".webp"},
    "assets/logos": {".svg", ".png", ".webp"},
    "flows": {".png", ".pdf"},
}

# Lowercase letters and numbers separated by underscores.
NAME_PATTERN = re.compile(r"^[a-z0-9]+(?:_[a-z0-9]+)*$")

PNG_SIGNATURE = b"\x89PNG\r\n\x1a\n"


def validate_filename(path):
    """Check the filename follows lowercase_underscore convention."""
    return bool(NAME_PATTERN.fullmatch(path.stem))


def validate_svg(path):
    """Check that the SVG is valid XML with an SVG root element."""
    try:
        root = ET.parse(path).getroot()
        return root.tag == "{http://www.w3.org/2000/svg}svg" or root.tag == "svg"
    except (ET.ParseError, OSError):
        return False


def validate_png(path):
    """Check the PNG file signature."""
    try:
        with path.open("rb") as file:
            return file.read(8) == PNG_SIGNATURE
    except OSError:
        return False


def validate_webp(path):
    """Check the RIFF and WEBP signatures."""
    try:
        with path.open("rb") as file:
            header = file.read(12)
        return (
            len(header) == 12
            and header[:4] == b"RIFF"
            and header[8:12] == b"WEBP"
        )
    except OSError:
        return False


def validate_pdf(path):
    """Check the PDF file signature."""
    try:
        with path.open("rb") as file:
            return file.read(5) == b"%PDF-"
    except OSError:
        return False


VALIDATORS = {
    ".svg": validate_svg,
    ".png": validate_png,
    ".webp": validate_webp,
    ".pdf": validate_pdf,
}


def main():
    errors = []
    checked = 0

    for directory, allowed_extensions in ALLOWED_FORMATS.items():
        folder = ROOT / directory

        if not folder.is_dir():
            errors.append(f"Missing required directory: {directory}")
            continue

        for path in folder.rglob("*"):
            if not path.is_file():
                continue

            if path.name in {"README.md", ".gitkeep"}:
                continue

            checked += 1
            relative_path = path.relative_to(ROOT)

            # Check extension.
            extension = path.suffix.lower()

            if extension not in allowed_extensions:
                errors.append(
                    f"{relative_path}: unsupported format '{extension}'"
                )
                continue

            # Check filename convention.
            if not validate_filename(path):
                errors.append(
                    f"{relative_path}: filename must use lowercase_underscores"
                )

            # Check actual file format.
            validator = VALIDATORS[extension]

            if not validator(path):
                errors.append(
                    f"{relative_path}: invalid {extension} file"
                )

    print(f"Design assets checked: {checked}")

    if errors:
        print(f"\nValidation failed: {len(errors)} issue(s) found.")

        for error in errors:
            print(f"ERROR: {error}")

        return 1

    print("Design asset validation passed.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
