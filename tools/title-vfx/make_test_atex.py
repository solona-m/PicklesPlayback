"""Build tools/title-vfx/test_strip.atex: a seamless 4096x128 BC3 test strip with 11 mips (dev-only; needs Pillow).

Usage:
  python make_test_atex.py --constants PicklesPlayback/TitleVfx/title-vfx.json --out tools/title-vfx/test_strip.atex

The strip is transparent with "CUE-CUMBER TEST" in white with a dark outline, repeated every visibleWidth pixels so
it wraps without a seam, and a transparent band at least 4 px deep at the top and bottom so the V repeat never bleeds.
Mips are averaged premultiplied, then un-premultiplied before BC3 encoding; levels under 4x4 are padded to 4x4.
Pillow writes one DDS level per save, so each level is saved on its own and its 128-byte DDS header dropped.
The ATEX header (80 bytes) is: Type 0x00800000, Format 0x3431 (BC3), width, height, depth 1, mip count, array size 0,
LodOffset {0, 1, 2}, OffsetToSurface[13] (80 + the sizes of the levels before), as Penumbra's and Lumina's TexFile
header reads it.
"""
from __future__ import annotations

import argparse
import io
import json
import struct

from PIL import Image, ImageDraw, ImageFont

ATEX_TYPE_2D = 0x00800000
ATEX_FORMAT_BC3 = 0x3431
HEADER_SIZE = 80


def mip_dims(w: int, h: int, count: int):
    dims = [(w, h)]
    for _ in range(count - 1):
        w, h = max(1, w // 2), max(1, h // 2)
        dims.append((w, h))
    return dims


def strip(c: dict) -> Image.Image:
    w, h, period = c["stripWidth"], c["stripHeight"], c["visibleWidth"]
    tile = Image.new("RGBA", (period, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(tile)
    font = ImageFont.load_default(size=72)
    text = "CUE-CUMBER TEST"
    box = d.textbbox((0, 0), text, font=font, stroke_width=4)
    tw, th = box[2] - box[0], box[3] - box[1]
    x, y = (period - tw) // 2 - box[0], (h - th) // 2 - box[1]
    d.text((x, y), text, font=font, fill=(255, 255, 255, 255), stroke_width=4, stroke_fill=(20, 20, 20, 255))
    d.rectangle((8, h // 2 - 6, 20, h // 2 + 6), fill=(255, 64, 160, 255))   # a marker to see the scroll
    out = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    for i in range(w // period):
        out.paste(tile, (i * period, 0))
    px = out.load()
    for yy in list(range(4)) + list(range(h - 4, h)):
        for xx in range(w):
            px[xx, yy] = (0, 0, 0, 0)
    return out


def bc3(img: Image.Image) -> bytes:
    w, h = img.size
    pw, ph = max(4, w), max(4, h)
    if (pw, ph) != (w, h):
        padded = Image.new("RGBA", (pw, ph), (0, 0, 0, 0))
        padded.paste(img, (0, 0))
        img = padded
    buf = io.BytesIO()
    img.save(buf, "DDS", pixel_format="DXT5")
    data = buf.getvalue()[128:]
    want = max(4, w) * max(4, h)
    assert len(data) == want, f"level {w}x{h}: {len(data)} bytes, expected {want}"
    return data


def build(c: dict) -> bytes:
    base = strip(c)
    w, h = base.size
    count = 11
    dims = mip_dims(w, h, count)
    levels, img = [], base.convert("RGBa")
    for i, (lw, lh) in enumerate(dims):
        if i:
            img = img.resize((lw, lh), Image.Resampling.BOX)
        levels.append(bc3(img.convert("RGBA")))
    offsets, pos = [], HEADER_SIZE
    for data in levels:
        offsets.append(pos)
        pos += len(data)
    offsets += [0] * (13 - len(offsets))
    header = struct.pack("<IIHHHBB3I13I", ATEX_TYPE_2D, ATEX_FORMAT_BC3, w, h, 1, count, 0, 0, 1, 2, *offsets)
    assert len(header) == HEADER_SIZE
    return header + b"".join(levels)


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--constants", required=True)
    ap.add_argument("--out", required=True)
    a = ap.parse_args(argv)
    c = json.load(open(a.constants, encoding="utf-8"))
    data = build(c)
    assert len(data) == 699_456, len(data)
    open(a.out, "wb").write(data)
    print(f"wrote {a.out}: {len(data)} bytes")


if __name__ == "__main__":
    main()
