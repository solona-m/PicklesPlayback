"""Builds the effect browser's test fixtures from Pickles' public V6 data (see README.md).

usage: python -I make_golden.py <dj-pickles-vfx repo> <out folder> [--seed N]

Everything it reads is public (https://pickledj.download/v6/). Pickles' splitter (tools/v6-split/splitlib) is imported
read-only to compute the reference merges: assemble() over the slim base for random selections of effects.
"""
import argparse
import copy
import gzip
import hashlib
import json
import random
import shutil
import struct
import sys
import tempfile
import urllib.request
import zipfile
import zlib
from pathlib import Path

ROOT = "https://pickledj.download/v6/"
UA = {"User-Agent": "Cue-cumber-fixtures/1"}
BACK_RED = "e6183464-954e-5233-a444-1c7c60a9961a"


def get(rel):
    with urllib.request.urlopen(urllib.request.Request(ROOT + rel, headers=UA), timeout=120) as r:
        return r.read()


def get_range(url, start, end):
    """Bytes start..end (inclusive); the server must answer 206 with exactly those bytes."""
    h = dict(UA, Range=f"bytes={start}-{end}")
    with urllib.request.urlopen(urllib.request.Request(url, headers=h), timeout=300) as r:
        data = r.read()
        if r.status != 206 or len(data) != end - start + 1:
            raise IOError(f"range {start}-{end}: status {r.status}, {len(data)} bytes")
    return data


def member(url, name):
    """One member of a remote zip: by ranges when the server allows them, else by downloading the zip once."""
    try:
        return member_by_ranges(url, name)
    except IOError as e:
        print(f"ranges refused ({e}); downloading the whole file")
    with tempfile.TemporaryDirectory() as d:
        path = Path(d) / "pack.zip"
        with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=3600) as r, open(path, "wb") as f:
            shutil.copyfileobj(r, f, 1 << 22)
        with zipfile.ZipFile(path) as z:
            return z.read(name)


def member_by_ranges(url, name):
    """The end record, the central directory, then the member."""
    req = urllib.request.Request(url, method="HEAD", headers=UA)
    size = int(urllib.request.urlopen(req, timeout=60).headers["Content-Length"])
    tail = get_range(url, max(0, size - 65558), size - 1)
    eocd = tail.rindex(b"PK\x05\x06")
    cd_size, cd_off = struct.unpack("<II", tail[eocd + 12:eocd + 20])
    if cd_off == 0xFFFFFFFF or cd_size == 0xFFFFFFFF:
        loc = tail.rindex(b"PK\x06\x07")
        z64 = struct.unpack("<Q", tail[loc + 8:loc + 16])[0]
        rec = get_range(url, z64, z64 + 55)
        cd_size, cd_off = struct.unpack("<QQ", rec[40:56])
    cd = get_range(url, cd_off, cd_off + cd_size - 1)
    i = 0
    while i < len(cd):
        assert cd[i:i + 4] == b"PK\x01\x02"
        method, = struct.unpack("<H", cd[i + 10:i + 12])
        csize, usize = struct.unpack("<II", cd[i + 20:i + 28])
        nlen, xlen, clen = struct.unpack("<HHH", cd[i + 28:i + 34])
        off, = struct.unpack("<I", cd[i + 42:i + 46])
        fname = cd[i + 46:i + 46 + nlen].decode("utf-8", "replace")
        if fname == name:
            hdr = get_range(url, off, off + 29)
            hn, hx = struct.unpack("<HH", hdr[26:30])
            data = get_range(url, off + 30 + hn + hx, off + 30 + hn + hx + csize - 1)
            out = zlib.decompress(data, -15) if method == 8 else data
            assert len(out) == usize
            return out
        i += 46 + nlen + xlen + clen
    raise KeyError(name)


def sha(b):
    return hashlib.sha256(b).hexdigest()


def norm_meta(meta):
    """The comparison view both sides compute: Single defaults by option Id, groups and options sorted by Id."""
    m = copy.deepcopy(meta)
    for g in m["Groups"]:
        opts = g.get("Options") or []
        d = g.get("DefaultSettings")
        if g.get("Type") == "Single" and isinstance(d, int) and 0 <= d < len(opts):
            g["DefaultSettings"] = opts[d].get("Id")
        g["Options"] = sorted(opts, key=lambda o: o.get("Id") or "")
    m["Groups"] = sorted(m["Groups"], key=lambda g: g.get("Id") or "")
    return m


def meta_hash(meta):
    return sha(json.dumps(norm_meta(meta), separators=(",", ":"), ensure_ascii=False).encode("utf-8"))


def write_gz(path, data):
    with gzip.GzipFile(path, "wb", mtime=0) as f:
        f.write(data)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("repo")
    ap.add_argument("out")
    ap.add_argument("--seed", type=int, default=6586)
    ap.add_argument("--version", default="6.586")
    ap.add_argument("--slim", help="a local copy of the slim base meta.json, to skip the download")
    a = ap.parse_args()
    sys.path.insert(0, str(Path(a.repo) / "tools" / "v6-split"))
    from splitlib.build import assemble  # read-only use of Pickles' splitter
    from splitlib.conditions import all_refs

    out = Path(a.out)
    out.mkdir(parents=True, exist_ok=True)
    catalogue = json.loads(get("catalogue/%s/catalogue.json" % a.version))
    version = catalogue["version"]
    pickles = [e for e in catalogue["effects"] if e["creator"] == "Pickles" and not e.get("kind")]
    jars = [e for e in catalogue["effects"] if e.get("kind") == "event"]

    channel = json.loads(get("update/channel.json"))
    entry = next(r for r in channel["releases"] if r["version"] == version)
    release_bytes = get("update/" + entry["manifest"])
    assert sha(release_bytes) == entry["sha256"], "release manifest sha"
    release = json.loads(release_bytes)
    release_meta_bytes = get("update/objects/%s/%s" % (release["meta"]["sha256"][:2], release["meta"]["sha256"]))
    assert sha(release_meta_bytes) == release["meta"]["sha256"], "release meta sha"
    release_meta = json.loads(release_meta_bytes.decode("utf-8-sig"))

    slim_bytes = Path(a.slim).read_bytes() if a.slim else member(ROOT + catalogue["base"]["path"], "meta.json")
    slim_meta = json.loads(slim_bytes.decode("utf-8-sig"))

    manifests = {}
    for e in pickles:
        m = json.loads(get(e["package"][:-4] + ".json"))
        assert m["contentHash"] == e["contentHash"], e["optionId"]
        manifests[e["optionId"]] = m
    print(f"{len(manifests)} manifests")

    # the invariant the incremental merge rests on: every group that names a catalogue option belongs to some package,
    # so adding or removing one package re-prunes it (base groups stay as the slim base has them)
    owned = set()
    for m in manifests.values():
        for h in m["helpers"] + m["sharedHelpers"]:
            owned.add(h["value"]["Id"])
    broken = [g.get("Name") for g in release_meta["Groups"]
              if "Condition" in g and g["Id"] not in owned and set(all_refs(g["Condition"])) & set(manifests)]
    assert not broken, f"base groups that name a catalogue option: {broken[:5]}"

    rnd = random.Random(a.seed)
    ids = sorted(manifests)
    selections = [[BACK_RED]]
    for n in [1, 1, 2, 2, 3, 3, 5, 5, 8, 8, 12, 12, 20, 20, 30, 40]:
        selections.append(sorted(rnd.sample(ids, n)))
    # effects that share helpers, together
    shared = {}
    for oid, m in manifests.items():
        for h in m["sharedHelpers"]:
            shared.setdefault(h["value"]["Id"], []).append(oid)
    for group in sorted(shared.values(), key=len, reverse=True)[:8]:
        selections.append(sorted(group[:6]))
    golden = []
    all_m = list(manifests.values())
    for sel in selections:
        meta, _ = assemble(slim_meta, [manifests[i] for i in sel], all_m)
        order = sel[:]
        rnd.shuffle(order)
        golden.append({"ids": sel, "chainOrder": order, "sha": meta_hash(meta)})
    golden_doc = {"version": version, "slimSha": sha(slim_bytes), "releaseMetaSha": release["meta"]["sha256"],
                  "fullSha": meta_hash(release_meta), "selections": golden}

    (out / "golden.json").write_text(json.dumps(golden_doc, indent=1) + "\n", encoding="utf-8")
    v = a.version
    write_gz(out / f"release-{v}-meta.json.gz", release_meta_bytes)
    write_gz(out / f"slim-{v}-meta.json.gz", slim_bytes)
    write_gz(out / f"release-{v}-manifest.json.gz", release_bytes)
    write_gz(out / f"manifests-{v}.json.gz", json.dumps([manifests[i] for i in ids], separators=(",", ":"), ensure_ascii=False).encode("utf-8"))
    for j in jars:
        write_gz(out / f"jar-{j['optionId']}.json.gz", get(j["package"][:-4] + ".json"))
    trimmed = {k: v for k, v in catalogue.items() if k != "effects"}
    trimmed["effects"] = pickles + jars
    write_gz(out / f"catalogue-{v}.json.gz", json.dumps(trimmed, separators=(",", ":"), ensure_ascii=False).encode("utf-8"))
    back = next(e for e in pickles if e["optionId"] == BACK_RED)
    zb = get(back["package"])
    assert sha(zb) == back["packageSha256"]
    (out / "back-red.zip").write_bytes(zb)
    print("done:", len(golden), "selections")


if __name__ == "__main__":
    main()
