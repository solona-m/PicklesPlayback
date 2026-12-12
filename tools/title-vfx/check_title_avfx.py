"""Check Cue-cumber's title scroller AVFX against its two sources (stdlib only). Exit code 1 on any failure.

Usage:
  python -I check_title_avfx.py <title_scroller.avfx> --template <pickles7.avfx> --donor <Test 22 .pmp> \
      --constants PicklesPlayback/TitleVfx/title-vfx.json
Checks (tools/title-vfx/README.md, "Checks on every build"): structure and counts, field orders against the shell
(Rainbow Adventure) and the donor particle (Test 22 particle 39), references, binder, texture binding, model layout,
material, one live particle, budgets, scroll, culling box, and that nothing else differs from the sources.
"""
from __future__ import annotations

import argparse
import json
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import avfx_chunks as A  # noqa: E402
import build_title_avfx as B  # noqa: E402

FAILS: list[str] = []


def check(cond, msg):
    if not cond:
        FAILS.append(msg)


def tags(node):
    return [k for k, _ in node]


def keys_of(curve_node):
    data = B.one(curve_node, "Keys")
    return list(struct.iter_unpack("<hhfff", data))


def walk_curves(node, path, out):
    for k, v in node:
        if isinstance(v, list):
            if any(t == "Keys" for t, _ in v):
                out.append((path + [k], v))
            walk_curves(v, path + [k], out)
    return out


def run(avfx: bytes, template: bytes, donor: bytes, c: dict):
    (rt, root), = A.tree(avfx)
    check(rt == "AVFX", "root tag")
    check(A.write([(rt, root)]) == avfx, "chunk tree does not round-trip byte for byte")
    (_, troot), = A.tree(template)
    (_, droot), = A.tree(donor)
    g, one = B.get, B.one

    # structure and counts
    counts = {k: A.i32(one(root, k)) for k in ("ScCn", "TlCn", "EmCn", "PrCn", "EfCn", "BdCn", "TxCn", "MdCn")}
    check(counts == {"ScCn": 1, "TlCn": 4, "EmCn": 1, "PrCn": 1, "EfCn": 0, "BdCn": 1, "TxCn": 1, "MdCn": 1},
          f"counts {counts}")
    for tag, n in (("Schd", 1), ("TmLn", 4), ("Emit", 1), ("Ptcl", 1), ("Bind", 1), ("Tex", 1), ("Modl", 1)):
        check(len(g(root, tag)) == n, f"{tag} nodes: {len(g(root, tag))} != {n}")
    dedup = lambda ts: [t for i, t in enumerate(ts) if i == 0 or t != ts[i - 1]]
    check(dedup(tags(root)) == dedup(tags(troot)), "root field order differs from the template's")

    # root values: only the listed changes
    for k, v in root:
        if isinstance(v, bytes) and k not in ("Tex",):
            tv = g(troot, k)
            if k in ("EmCn", "PrCn", "TxCn", "MdCn", "DLST", "CBPy"):
                continue
            check(tv and tv[0] == v, f"root {k} differs from the template")
    check(A.i32(one(root, "DLST")) == B.DLST_IN_GAME, "DLST is not the donor's InGame")
    check(A.f32(one(root, "CBPy")) == struct.unpack("<f", struct.pack("<f", c["panelY"]))[0], "culling box centre")
    half = [A.f32(one(root, k)) for k in ("CBSx", "CBSy", "CBSz")]
    extent = max(c["panelWidth"], c["panelHeight"]) / 2
    check(all(h / 2 >= extent for h in half), "culling box (taken as full size) does not contain the panel")

    # scheduler and clip timelines kept whole
    check(one(root, "Schd") == one(troot, "Schd"), "scheduler differs from the template's")
    tm, ttm = g(root, "TmLn"), g(troot, "TmLn")
    check(tm[1:] == ttm[1:], "timelines 1-3 (KILL/END/REST clips) differ from the template's")
    items = g(tm[0], "Item")
    check(len(items) == 1 and A.i32(one(tm[0], "TICn")) == 1, "timeline 0 must hold one item")
    rec = dict(A.chunks(items[0])) if items else {}
    check(rec and A.i32(rec["EmNo"]) == 0 and A.i32(rec["BdNo"]) == 0 and A.i32(rec["bEna"]) == 1,
          "timeline 0 item must enable emitter 0 on binder 0")

    # binder: the template's null binder, unchanged
    bind = one(root, "Bind")
    check(bind == one(troot, "Bind"), "binder differs from the template's")
    prp = one(bind, "PrpS")
    check([A.i32(one(prp, k)) for k in ("BPT", "BPTP", "BPID")] == [0, 0, 0], "binder must be BPT 0, BPTP 0, BPID 0")

    # emitter: one item -> particle 0, the donor's one-shot creation, life -1
    emit = one(root, "Emit")
    check(tags(emit) == tags(g(troot, "Emit")[0]), "emitter field order differs from template emitter 0")
    itpr = g(emit, "ItPr")
    check(len(itpr) == 1, "emitter must have one ItPr")
    it = itpr[0]
    check(tags(it) == tags(g(g(troot, "Emit")[0], "ItPr")[0]), "ItPr field order differs from the template's")
    iv = {k: A.i32(one(it, k)) for k in ("bEnb", "TgtB", "CrTm", "CrCn", "bOvr")}
    check(iv == {"bEnb": 1, "TgtB": 0, "CrTm": 1, "CrCn": 1, "bOvr": 0}, f"emitter item {iv}")
    check(A.f32(one(one(emit, "Life"), "Val")) == -1.0, "emitter life must be -1")
    check(A.i32(one(emit, "PrCn")) == 1 and A.i32(one(emit, "EmCn")) == 0, "emitter child counts")

    # particle: donor particle 39 with only the listed changes
    p, dp = one(root, "Ptcl"), g(droot, "Ptcl")[B.DONOR_PARTICLE]
    check(tags(p) == tags(dp), "particle field order differs from the donor's")
    changed = {"RBDT", "Scl", "Rot", "Pos", "Col", "UvSt", "Data", "TC1"}
    for (k, v), (dk, dv) in zip(p, dp):
        if k not in changed:
            check(v == dv, f"particle {k} differs from the donor's")
    check(A.i32(one(p, "PrVT")) == 5, "particle must be a Model particle")
    check(A.i32(one(p, "RMT")) == 8, "draw mode must be the donor's Opacity (8)")
    check(A.i32(one(p, "RBDT")) == B.BILLBOARD_AXIS_Y, "particle must billboard on Y")
    check(A.f32(one(one(p, "Life"), "Val")) == -1.0, "particle life must be -1 (one live particle, no respawn)")
    data, ddata = one(p, "Data"), one(dp, "Data")
    check(tags(data) == tags(ddata), "Data field order differs from the donor's")
    for (k, v), (_, dv) in zip(data, ddata):
        if k != "MdNo":
            check(v == dv, f"Data {k} differs from the donor's")
    check(one(data, "MdNo") == b"\x00", "MdNo must be the one-byte model 0")
    tc1, dtc1 = one(p, "TC1"), one(dp, "TC1")
    check(tags(tc1) == tags(dtc1) and not g(tc1, "TxNo"), "TC1 field order differs, or a TxNo was added")
    for (k, v), (_, dv) in zip(tc1, dtc1):
        if k != "TLst":
            check(v == dv, f"TC1 {k} differs from the donor's")
    tv = {k: A.i32(one(tc1, k)) for k in ("bEna", "TFT", "TBUT", "TBVT", "TCCT", "TCAT", "UvSN")}
    check(tv == {"bEna": 1, "TFT": 1, "TBUT": 0, "TBVT": 0, "TCCT": 1, "TCAT": 1, "UvSN": 0}, f"TC1 {tv}")
    check(one(tc1, "TLst") == bytes(len(one(dtc1, "TLst"))), "TLst must select texture 0 at the donor's width")
    for stage in ("TC2", "TN", "TR", "TD", "TP"):
        check(one(p, stage) == one(dp, stage) and A.i32(one(one(p, stage), "bEna")) == 0, f"{stage} must stay off")
    col = one(p, "Col")
    check(not g(col, "RGB"), "particle colour must leave RGB unassigned")
    alpha = keys_of(one(col, "A"))
    check(len(alpha) == 1 and alpha[0][4] == c["alpha"], f"alpha must be one constant key {c['alpha']}")
    pos = {ax: keys_of(one(one(p, "Pos"), ax)) for ax in ("X", "Y", "Z")}
    check([pos[a][0][4] for a in "XYZ"] == [0.0, struct.unpack("<f", struct.pack("<f", c["panelY"]))[0], 0.0],
          "particle position must be (0, panelY, 0)")

    # UV set: the donor's CUvT, then Scl and Scr; scroll linear 0 -> 1 over scrollFrames, repeating
    uv = one(p, "UvSt")
    check(tags(uv) == ["CUvT", "Scl", "Scr"] and one(uv, "CUvT") == one(one(dp, "UvSt"), "CUvT"), "UvSt layout")
    sx = keys_of(one(one(uv, "Scl"), "X"))
    check(len(sx) == 1 and abs(sx[0][4] - c["visibleWidth"] / c["stripWidth"]) < 1e-6, "UV scale X")
    scr = one(one(uv, "Scr"), "X")
    sk = keys_of(scr)
    check([(k[0], k[1], k[4]) for k in sk] == [(0, 1, 0.0), (c["scrollFrames"], 1, 1.0)], f"scroll keys {sk}")
    check(A.i32(one(scr, "BvPo")) == B.BEHAVIOR_REPEAT, "scroll must repeat")

    # texture: the placeholder path, once
    tex = one(root, "Tex")
    want = (c["texturePrefix"] + c["placeholderId"] + c["textureSuffix"]).encode() + b"\0"
    check(tex == want, f"texture path {tex!r}")
    check(avfx.count(c["placeholderId"].encode()) == 1, "placeholder id must occur exactly once in the file")

    # model: four vertices, pinned layout, donor winding, centred UVs in all four sets, white
    m = one(root, "Modl")
    check(tags(m) == ["VDrw", "VIdx"], "model layout")
    verts = list(struct.iter_unpack("<4e4B4B4B2e2e2e2e", one(m, "VDrw")))
    idx = struct.unpack(f"<{len(one(m, 'VIdx')) // 2}H", one(m, "VIdx"))
    check(len(one(m, "VDrw")) == 4 * 36 and len(verts) == 4, "model must have four 36-byte vertices")
    check(idx == (0, 1, 2, 0, 2, 3), "winding must be the donor's (0,1,2)(0,2,3)")
    hx, hy = c["panelWidth"] / 2, c["panelHeight"] / 2
    for v in verts:
        x, y, z, w = v[0:4]
        check(abs(abs(x) - hx) < 1e-3 and abs(abs(y) - hy) < 1e-3 and z == 0 and w == 1, f"vertex position {v[:4]}")
        check(v[12:16] == (255, 255, 255, 255), "vertex colour must be white")
        uvs = [v[16:18], v[18:20], v[20:22], v[22:24]]
        check(all(u == uvs[0] for u in uvs) and all(abs(abs(t) - 0.5) < 1e-3 for t in uvs[0]),
              "UVs must be centred (+-0.5) and equal in all four sets")
        check(v[4:8] == (128, 128, 255, 127) and v[8:12] == (255, 128, 128, 127), "normal/tangent bytes")

    # budgets: frames, keys per curve, no step keys
    for path, cnode in walk_curves(root, [], []):
        ks = keys_of(cnode)
        check(len(ks) <= 127, f"{'/'.join(path)}: {len(ks)} keys")
        check(all(k[0] <= 15000 for k in ks), f"{'/'.join(path)}: frame past 15000")
        check(all(k[1] != 2 for k in ks), f"{'/'.join(path)}: step key")
        check(A.i32(one(cnode, "KeyC")) == len(ks), f"{'/'.join(path)}: KeyC != key count")
    return FAILS


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("avfx")
    ap.add_argument("--template", required=True)
    ap.add_argument("--donor", required=True)
    ap.add_argument("--constants", required=True)
    a = ap.parse_args(argv)
    c = json.load(open(a.constants, encoding="utf-8"))
    fails = run(open(a.avfx, "rb").read(), B.load_template(a.template), B.load_donor(a.donor), c)
    for f in fails:
        print("FAIL:", f)
    print("offline parse: PASS" if not fails else f"offline parse: {len(fails)} failure(s)")
    sys.exit(1 if fails else 0)


if __name__ == "__main__":
    main()
