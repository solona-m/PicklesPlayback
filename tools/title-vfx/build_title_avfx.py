"""Build Cue-cumber's song-title scroller AVFX (stdlib only).

The effect is spliced from two confirmed-working sources and nothing else:
  * the shell (root settings, the null binder BPID 0 / Origin, the scheduler with its trigger/kill timelines, the
    timelines and the emitter) from the DJ Pickles pack's Rainbow Adventure `pickles7.avfx`;
  * the textured model particle (the owner-approved Test 14/15 material: draw mode Opacity, TC1 Add/Max, Repeat,
    double-sided) from the approved Test 22 parent's `effects/night_100.avfx`, particle 39, which also supplies the
    gap-free lifecycle: emitter life -1, one creation (CrTm 1, CrCn 1), particle life -1.
Only the changes listed in tools/title-vfx/README.md are made; check_title_avfx.py verifies them on every build.

Usage:
  python -I build_title_avfx.py --template <pickles7.avfx> --donor <Test 22 .pmp> \
      --constants PicklesPlayback/TitleVfx/title-vfx.json --out PicklesPlayback/TitleVfx/title_scroller.avfx
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import struct
import sys
import zipfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import avfx_chunks as A  # noqa: E402

PINS = {
    # Rainbow Adventure / All VFX, DJ Pickles Base Mod Pack For All V5.0.7
    "template": "7f079d23adcc94b4a52579d2206ff544dcb43e4f62d4b59e22a6961f77e47832",
    # DJ_Pickles_Three_Heart_Laser_Volume_Test_22.pmp (owner-approved parent)
    "donor_pmp": "4c067527e69e5ab12a4f12aa0dac627d13ac6c8038569640c4fb1ebff010393c",
}
DONOR_ENTRY = "effects/night_100.avfx"
DONOR_PARTICLE = 39
BILLBOARD_AXIS_Y = 4      # Enums.RotationDirectionBase.BillboardAxisY
DLST_IN_GAME = 2          # Enums.DirectionalLightSource.InGame (the donor root's value)
KEY_LINEAR = 1            # Enums.KeyType.Linear
BEHAVIOR_REPEAT = 1       # Enums.CurveBehavior.Repeat


def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def get(node, tag):
    return [v for k, v in node if k == tag]


def one(node, tag):
    found = get(node, tag)
    if len(found) != 1:
        raise ValueError(f"expected one {tag}, found {len(found)}")
    return found[0]


def setv(node, tag, value: bytes):
    """Replace the single leaf `tag` in node, keeping its position; the new value keeps the old width."""
    for i, (k, v) in enumerate(node):
        if k == tag:
            if isinstance(v, list) or len(v) != len(value):
                raise ValueError(f"{tag}: width {len(v) if isinstance(v, bytes) else 'node'} != {len(value)}")
            node[i] = (k, value)
            return
    raise KeyError(tag)


def seti(node, tag, value: int):
    old = one(node, tag)
    width = len(old)
    if width == 4:
        setv(node, tag, struct.pack("<i", value))
    elif width == 2:
        setv(node, tag, struct.pack("<h", value))
    elif width == 1:
        setv(node, tag, struct.pack("<B", value & 0xFF))
    else:
        raise ValueError(f"{tag}: unsupported width {width}")


def setf(node, tag, value: float):
    setv(node, tag, struct.pack("<f", value))


def curve(keys, behavior_pre=0, behavior_post=0, random=True):
    """A 1-axis curve node: KeyC BvPr BvPo [RanT] Keys, keys as (frame, value) with Linear type."""
    data = b"".join(struct.pack("<hhfff", t, KEY_LINEAR, 1.0, 1.0, v) for t, v in keys)
    rows = [("KeyC", struct.pack("<i", len(keys))), ("BvPr", struct.pack("<i", behavior_pre)),
            ("BvPo", struct.pack("<i", behavior_post))]
    if random:
        rows.append(("RanT", struct.pack("<i", 0)))
    rows.append(("Keys", data))
    return rows


def replace_node(node, tag, new):
    for i, (k, v) in enumerate(node):
        if k == tag:
            node[i] = (k, new)
            return
    raise KeyError(tag)


def set_axis_constant(axes_node, values: dict):
    """Set each named axis curve (X/Y/Z) of a 3-axis curve node to one constant key; other axes are left out."""
    head = [(k, v) for k, v in axes_node if k in ("ACT", "ACTR")]
    return head + [(axis, curve([(0, val)])) for axis, val in values.items()]


def split_items(rows):
    items, cur = [], []
    for k, v in rows:
        if k == "bEnb" and cur:
            items.append(cur)
            cur = []
        cur.append((k, v))
    if cur:
        items.append(cur)
    return items


def load_template(path: str) -> bytes:
    data = open(path, "rb").read()
    if sha256(data) != PINS["template"]:
        raise SystemExit(f"template hash {sha256(data)} is not the pinned Rainbow Adventure file")
    return data


def load_donor(pmp: str) -> bytes:
    raw = open(pmp, "rb").read()
    if sha256(raw) != PINS["donor_pmp"]:
        raise SystemExit(f"donor PMP hash {sha256(raw)} is not the approved Test 22 parent")
    with zipfile.ZipFile(pmp) as z:
        return z.read(DONOR_ENTRY)


def quad_model(width: float, height: float):
    """Two triangles in the XY plane (z = 0), wound like the donor's model (0,1,2)(0,2,3), centred UVs in all 4 sets."""
    hx, hy = width / 2, height / 2
    corners = [(-hx, hy, -0.5, -0.5), (hx, hy, 0.5, -0.5), (hx, -hy, 0.5, 0.5), (-hx, -hy, -0.5, 0.5)]
    normal = (128, 128, 255, 127)    # (0, 0, +127, -1) stored as value + 128, W as the donor's
    tangent = (255, 128, 128, 127)   # (+127, 0, 0, -1)
    colour = (255, 255, 255, 255)
    verts = b"".join(struct.pack("<4e4B4B4B2e2e2e2e", x, y, 0.0, 1.0, *normal, *tangent, *colour, u, v, u, v, u, v, u, v)
                     for x, y, u, v in corners)
    idx = struct.pack("<6H", 0, 1, 2, 0, 2, 3)
    return [("VDrw", verts), ("VIdx", idx)]


def build(template: bytes, donor: bytes, c: dict) -> bytes:
    (troot_tag, troot), = A.tree(template)
    (_, droot), = A.tree(donor)
    assert troot_tag == "AVFX"
    if one(troot, "Ver") != one(droot, "Ver"):
        raise SystemExit("template and donor AVFX versions differ")

    # --- the particle: donor particle 39 copied whole, then the listed changes ---
    ptcl = list(get(droot, "Ptcl")[DONOR_PARTICLE])
    seti(ptcl, "RBDT", BILLBOARD_AXIS_Y)
    replace_node(ptcl, "Scl", set_axis_constant(one(ptcl, "Scl"), {"X": 1.0, "Y": 1.0, "Z": 1.0}))
    replace_node(ptcl, "Rot", set_axis_constant(one(ptcl, "Rot"), {"X": 0.0, "Y": 0.0, "Z": 0.0}))
    replace_node(ptcl, "Pos", set_axis_constant(one(ptcl, "Pos"), {"X": 0.0, "Y": c["panelY"], "Z": 0.0}))
    col = one(ptcl, "Col")
    replace_node(col, "A", curve([(0, c["alpha"])]))
    if get(col, "RGB"):
        raise SystemExit("donor particle has an RGB colour track; the material rule wants it unassigned")
    uvst = [(k, v) for k, v in one(ptcl, "UvSt") if k == "CUvT"]
    scale = c["visibleWidth"] / c["stripWidth"]
    uvst.append(("Scl", [("ACT", struct.pack("<i", 0)), ("ACTR", struct.pack("<i", 0)),
                         ("X", curve([(0, scale)])), ("Y", curve([(0, 1.0)]))]))
    uvst.append(("Scr", [("ACT", struct.pack("<i", 0)), ("ACTR", struct.pack("<i", 0)),
                         ("X", curve([(0, 0.0), (c["scrollFrames"], 1.0)], behavior_post=BEHAVIOR_REPEAT)),
                         ("Y", curve([(0, 0.0)]))]))
    replace_node(ptcl, "UvSt", uvst)
    data = one(ptcl, "Data")
    seti(data, "MdNo", 0)
    tc1 = one(ptcl, "TC1")
    if get(tc1, "TxNo"):
        raise SystemExit("donor TC1 has TxNo; the approved material binds through TLst")
    tlst = one(tc1, "TLst")
    setv(tc1, "TLst", bytes(len(tlst)))   # every mask entry -> texture 0 (the donor has exactly one)

    # --- the emitter: Rainbow Adventure emitter 0, one ItPr -> particle 0 with the donor's one-shot creation ---
    emit = list(get(troot, "Emit")[0])
    seti(emit, "PrCn", 1)
    seti(emit, "EmCn", 0)
    demit_item = None
    for e in get(droot, "Emit"):
        containers = get(e, "ItPr")
        if not containers:
            continue
        # ItPr chunks are cumulative (the n-th holds items 0..n-1, as VFXEditor's AvfxEmitterItemContainer writes
        # them): split the last one into items at each bEnb.
        for it in split_items(containers[-1]):
            if A.i32(one(it, "TgtB")) == DONOR_PARTICLE:
                demit_item, demit = it, e
    if demit_item is None:
        raise SystemExit("no donor emitter item creates particle 39")
    replace_node(emit, "Life", one(demit, "Life"))
    replace_node(emit, "CrC", one(demit, "CrC"))
    replace_node(emit, "CrI", one(demit, "CrI"))
    replace_node(emit, "Pos", set_axis_constant(one(emit, "Pos"), {"X": 0.0, "Y": 0.0}))
    replace_node(emit, "Rot", set_axis_constant(one(emit, "Rot"), {"X": 0.0, "Y": 0.0}))
    items = [i for i, (k, _) in enumerate(emit) if k == "ItPr"]
    item = list(emit[items[0]][1])
    for tag in ("CrTm", "CrCn", "bOvr", "OvrV"):
        seti(item, tag, A.i32(one(demit_item, tag)))
    seti(item, "TgtB", 0)
    emit = [row for i, row in enumerate(emit) if i not in items[1:]]
    emit[items[0]] = ("ItPr", item)

    # --- timelines: TmLn 0 reduced to one item -> emitter 0; TmLn 1-3 (the clips) unchanged ---
    tmlns = [list(t) for t in get(troot, "TmLn")]
    t0 = tmlns[0]
    first_item = next(v for k, v in t0 if k == "Item")
    rec = A.encode([(k, struct.pack("<i", 0) if k == "EmNo" else v) for k, v in A.chunks(first_item)])
    t0 = [(k, v) for k, v in t0 if k != "Item"]
    seti(t0, "TICn", 1)
    t0.append(("Item", rec))
    tmlns[0] = t0

    # --- root: shell order kept; counts, light source and culling-box centre changed ---
    out = []
    texture = (c["texturePrefix"] + c["placeholderId"] + c["textureSuffix"]).encode("ascii") + b"\0"
    emitted = {"Emit": False, "Ptcl": False, "Tex": False, "Modl": False, "TmLn": 0}
    for k, v in troot:
        if k == "TmLn":
            out.append((k, tmlns[emitted["TmLn"]]))
            emitted["TmLn"] += 1
        elif k in ("Emit", "Ptcl", "Tex", "Modl"):
            if not emitted[k]:
                emitted[k] = True
                out.append((k, {"Emit": emit, "Ptcl": ptcl, "Tex": texture,
                                "Modl": quad_model(c["panelWidth"], c["panelHeight"])}[k]))
        else:
            out.append((k, v))
    for tag, n in (("EmCn", 1), ("PrCn", 1), ("TxCn", 1), ("MdCn", 1), ("TlCn", 4)):
        seti(out, tag, n)
    seti(out, "DLST", DLST_IN_GAME)
    setf(out, "CBPy", c["panelY"])
    return A.write([("AVFX", out)])


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--template", required=True)
    ap.add_argument("--donor", required=True, help="the Test 22 PMP")
    ap.add_argument("--constants", required=True)
    ap.add_argument("--out", required=True)
    a = ap.parse_args(argv)
    c = json.load(open(a.constants, encoding="utf-8"))
    data = build(load_template(a.template), load_donor(a.donor), c)
    open(a.out, "wb").write(data)
    print(f"wrote {a.out}: {len(data)} bytes, sha256 {sha256(data)}")


if __name__ == "__main__":
    main()
