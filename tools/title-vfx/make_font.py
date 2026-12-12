"""Make the bundled Fredoka SemiBold from Google Fonts' variable Fredoka, reproducibly.

    python -I tools/title-vfx/make_font.py --src "<Fredoka[wdth,wght].ttf>" --licence "<OFL.txt>"

Dev-only (requirements-dev.txt: fonttools). fontTools is only ever run as the recorded command below, in a subprocess, so
the pinned output SHA is the one that command makes. Change OUTPUT_SHA only together with INSTANCER_ARGS and
FONTTOOLS_VERSION.
"""
import argparse
import hashlib
import shutil
import subprocess
import sys
from pathlib import Path

SOURCE_SHA = "2ba02e68b152868aef9ba28e24b3648c7d457fe6f25c761f2c2c53fb61a73fc8"   # Fredoka[wdth,wght].ttf, 159,184 bytes
LICENCE_SHA = "5c9e7eee5c6b25f4b05b8d53b2e470ea4962f9ced742d044a98f7d95d1375bab"  # ofl/fredoka/OFL.txt, 4,388 bytes
OUTPUT_SHA = "2663f28819e41dab4dc7c62dd7526982a024ba443dd3fc87535d955cf44e4cce"   # Fredoka-SemiBold.ttf, 50,104 bytes
FONTTOOLS_VERSION = "4.66.1"
INSTANCER_ARGS = ["-I", "-m", "fontTools.varLib.instancer", "{src}", "wght=600", "wdth=100",
                  "--update-name-table", "--no-recalc-timestamp", "-o", "{out}"]

ROOT = Path(__file__).resolve().parents[2]
FONTS = ROOT / "PicklesPlayback" / "TitleVfx" / "Fonts"


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def need(what: str, got: str, want: str) -> None:
    if got != want:
        sys.exit(f"make_font: {what} is {got}, expected {want}")


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", required=True, type=Path)
    ap.add_argument("--licence", required=True, type=Path)
    a = ap.parse_args()

    here = Path(__file__).resolve().parent   # never the downloads folder: no stray module there can be imported
    version = subprocess.run([sys.executable, "-I", "-c", "import fontTools; print(fontTools.version)"],
                             check=True, capture_output=True, text=True, cwd=here).stdout.strip()
    need("the fontTools version", version, FONTTOOLS_VERSION)
    need("the source font's SHA-256", sha(a.src), SOURCE_SHA)
    need("the licence's SHA-256", sha(a.licence), LICENCE_SHA)

    FONTS.mkdir(parents=True, exist_ok=True)
    out = FONTS / "Fredoka-SemiBold.ttf"
    part = FONTS / "Fredoka-SemiBold.ttf.part"   # checked before it replaces the committed font
    args = [x.format(src=str(a.src.resolve()), out=str(part)) for x in INSTANCER_ARGS]
    try:
        subprocess.run([sys.executable, *args], check=True, cwd=here)
        need("the output font's SHA-256", sha(part), OUTPUT_SHA)
        part.replace(out)
    finally:
        part.unlink(missing_ok=True)

    licence = FONTS / "OFL.txt"
    shutil.copyfile(a.licence, licence)
    need("the copied licence's SHA-256", sha(licence), LICENCE_SHA)
    print(f"wrote {out.relative_to(ROOT)} ({out.stat().st_size:,} bytes) and {licence.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
