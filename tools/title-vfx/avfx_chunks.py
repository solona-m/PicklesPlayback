"""Stdlib reader/writer for AVFX chunk trees (Cue-cumber title scroller tooling).

An AVFX file is a tree of chunks: 4-byte tag (ASCII stored reversed), uint32 size, payload, padding to 4 bytes.
Leaves are kept as raw bytes; containers are listed in CONTAINERS (decided by tag, as VFXEditor's readers do).
The raw tag order is preserved so a parse followed by a write reproduces the input byte for byte.
"""
from __future__ import annotations

import struct

# Tags whose payload is itself a list of chunks (VFXEditor: AvfxMain, Schd, TmLn, Emit, Ptcl, Bind, Modl and their
# nested groups and curves). Anything else is a leaf.
CONTAINERS = {
    "AVFX", "Schd", "TmLn", "Emit", "Ptcl", "Bind", "Modl", "Effc",
    # binder properties
    "PrpS", "Prp1", "Prp2", "PrpG",
    # particle sub-groups
    "Data", "UvSt", "Smpl", "TC1", "TC2", "TC3", "TC4", "TN", "TR", "TD", "TP",
    # emitter sub-groups
    "ItEm", "ItPr",
}


def tag_of(raw: bytes) -> str:
    return raw[::-1].decode("ascii").lstrip("\0")


def raw_of(tag: str) -> bytes:
    return tag.encode("ascii").rjust(4, b"\0")[::-1]   # "Ver" is stored as b"reV\0"


def chunks(blob: bytes):
    """Yield (tag, payload) for each chunk directly in blob."""
    i = 0
    while i < len(blob):
        if len(blob) - i < 8:
            raise ValueError(f"truncated chunk header at {i}")
        tag = tag_of(blob[i:i + 4])
        size = struct.unpack_from("<I", blob, i + 4)[0]
        start = i + 8
        if start + size > len(blob):
            raise ValueError(f"chunk {tag} at {i} overruns ({size} bytes)")
        yield tag, blob[start:start + size]
        i = start + size + (-size % 4)


def encode(rows) -> bytes:
    return b"".join(struct.pack("<4sI", raw_of(k), len(v)) + v + bytes(-len(v) % 4) for k, v in rows)


# Leaves whose bytes could happen to look like chunks: never treated as containers.
LEAVES = {"Item", "Trgr", "Clip", "VDrw", "VIdx", "VNum", "VEmt", "Keys", "Path", "Name", "Ver"}


def is_container(tag: str, payload: bytes) -> bool:
    """A container is a payload that is a whole, re-encodable list of chunks with plain alphanumeric tags."""
    if tag in LEAVES or len(payload) < 8:
        return False
    if tag not in CONTAINERS and len(payload) <= 8:
        return False
    try:
        rows = list(chunks(payload))
    except (ValueError, UnicodeDecodeError):
        return False
    return bool(rows) and encode(rows) == payload and all(k and k.isascii() and k.isalnum() for k, _ in rows)


def tree(blob: bytes):
    """Parse into nested lists: [(tag, payload_bytes_or_children)]."""
    out = []
    for k, v in chunks(blob):
        out.append((k, tree(v) if is_container(k, v) else v))
    return out


def write(nodes) -> bytes:
    return encode([(k, write(v) if isinstance(v, list) else v) for k, v in nodes])


def i32(v: bytes) -> int:
    return struct.unpack("<i", v)[0]


def f32(v: bytes) -> float:
    return struct.unpack("<f", v)[0]


def dump(nodes, depth=0, out=None):
    out = [] if out is None else out
    for k, v in nodes:
        if isinstance(v, list):
            out.append("  " * depth + f"{k} [{len(v)}]")
            dump(v, depth + 1, out)
        else:
            val = ""
            if k == "Keys" and len(v) % 16 == 0:
                val = " " + " ".join(f"[t{t} k{kind} {x:.4g},{y:.4g},{z:.4g}]" for t, kind, x, y, z in struct.iter_unpack("<hhfff", v))
            elif len(v) == 4:
                val = f" i={i32(v)} f={f32(v):.4g}"
            elif len(v) == 1:
                val = f" b={v[0]}"
            elif len(v) <= 64 and all(32 <= c < 127 or c == 0 for c in v):
                val = f" s={v.rstrip(bytes(1)).decode('ascii', 'replace')!r}"
            out.append("  " * depth + f"{k} ({len(v)}){val}")
    return out


if __name__ == "__main__":
    import sys
    data = open(sys.argv[1], "rb").read()
    root = tree(data)
    assert write(root) == data, "round trip mismatch"
    print("\n".join(dump(root)))
