"""Read-only scan: which dance PAPs in a DJ pack call the scroller's trigger, and whether any option maps it.

Usage:
  python -I scan_trigger_paps.py <pack folder> --constants PicklesPlayback/TitleVfx/title-vfx.json

It reads the pack's option lists (default_mod.json / group_*.json, or their .bak copies), finds every PAP an option
maps, and looks in each PAP's embedded TMB for C012 (VFX) commands whose path is the trigger. For each it prints the
frame of the call. A C012 entry is: magic 'C012', size, id (int16), time (int16), duration, unknown, path offset
(relative to the entry start + 8), as VFXEditor's TmbFormat/Entries/C012.cs and TmbItem.cs read it.
Nothing is written to the pack.
"""
from __future__ import annotations

import argparse
import collections
import glob
import json
import os
import struct
import sys


def option_lists(root):
    lists = []
    for name in ("default_mod.json", "default_mod.json.bak"):
        p = os.path.join(root, name)
        if os.path.exists(p):
            lists.append(p)
            break
    groups = sorted(glob.glob(os.path.join(root, "group_*.json"))) or sorted(glob.glob(os.path.join(root, "group_*.json.bak")))
    return lists + groups


def read_options(root):
    """Yield (group name, option name, files dict) for the default option and every group option."""
    for path in option_lists(root):
        d = json.load(open(path, encoding="utf-8-sig"))
        if "Options" in d:
            for o in d["Options"]:
                yield d.get("Name", os.path.basename(path)), o.get("Name"), o.get("Files") or {}
        else:
            yield "(default)", "(default)", d.get("Files") or {}


def c012_calls(blob: bytes, trigger: str):
    """Frames of the C012 entries in blob whose path is trigger (case-insensitive)."""
    frames, start = [], 0
    want = trigger.lower()
    while True:
        i = blob.find(b"C012", start)
        if i < 0:
            return frames
        start = i + 4
        if i + 24 > len(blob):
            continue
        size = struct.unpack_from("<i", blob, i + 4)[0]
        if size != 0x48:
            continue
        time = struct.unpack_from("<h", blob, i + 10)[0]
        offset = struct.unpack_from("<i", blob, i + 20)[0]
        p = i + 8 + offset
        if not 0 <= p < len(blob):
            continue
        end = blob.find(b"\0", p)
        path = blob[p:end if end >= 0 else len(blob)].decode("ascii", "replace").lower()
        if path == want:
            frames.append(time)


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("pack")
    ap.add_argument("--constants", required=True)
    a = ap.parse_args(argv)
    trigger = json.load(open(a.constants, encoding="utf-8"))["trigger"].lower()

    mappers = []
    paps = collections.defaultdict(list)   # local PAP path -> [(group, option, game path)]
    for group, option, files in read_options(a.pack):
        for game, local in files.items():
            if game.lower() == trigger:
                mappers.append((group, option, local))
            if game.lower().endswith(".pap"):
                paps[local].append((group, option, game.lower()))

    print(f"trigger: {trigger}")
    print(f"options mapping the trigger: {len(mappers)}" + "".join(f"\n  {g} / {o} -> {l}" for g, o, l in mappers))
    calling, kinds = 0, collections.Counter()
    dances = collections.defaultdict(lambda: [0, 0])   # (group, option) -> [PAPs, PAPs that call]
    rows = []
    for local, users in sorted(paps.items()):
        f = os.path.join(a.pack, local)
        if not os.path.exists(f):
            continue
        frames = c012_calls(open(f, "rb").read(), trigger)
        kind = "start" if any("_start" in g for _, _, g in users) else "loop" if any("_loop" in g for _, _, g in users) else "other"
        for g, o, _ in users:
            dances[(g, o)][0] += 1
            if frames:
                dances[(g, o)][1] += 1
        if frames:
            calling += 1
            kinds[kind] += 1
        rows.append((kind, local, users[0][2], frames))
    print(f"PAP files mapped by the pack: {len(paps)}; calling the trigger: {calling} ({dict(kinds)})")
    print("PAP table (kind, local file, first game path, call frames):")
    for kind, local, game, frames in rows:
        print(f"  {kind:5} {local[:72]:72} {game[-40:]:40} {frames if frames else '-'}")
    covered = [(g, o) for (g, o), (n, c) in dances.items() if c]
    missing = [(g, o) for (g, o), (n, c) in dances.items() if not c]
    print(f"options with a PAP that calls the trigger: {len(covered)}; options with PAPs but no call: {len(missing)}")
    for g, o in sorted(missing, key=lambda x: (str(x[0]), str(x[1]))):
        print(f"  no call: {g} / {o}")
    return 0 if not mappers else 1


if __name__ == "__main__":
    sys.exit(main())
