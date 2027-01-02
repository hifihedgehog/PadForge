"""Builds every shell anew: python -X utf8 build_all.py [SHELLS] [--only FAMILY[/ID]] [--sheets FOLDER] [--jobs N] [--sheets-only]

SHELLS is the folder with FAMILY/ID/shell.json (the folder shells beside this one without a word). Each shell gets its out/ and its previews as from shell.py.
A compare.png with a photo on the left and a former drawing on the right gets the new drawing beside the same photo, any other one stays.
Prints one line per fault, then writes the contact sheets FAMILY-n.jpg, each shell from the front and the back with its name under it,
into FOLDER (a folder of the system's temporary files without a word)."""
import glob, multiprocessing as mp, os, sys, tempfile, time, traceback
os.environ.setdefault("NUMBA_NUM_THREADS", "4")

KNOWN = {"padforgeShell", "family", "name", "author", "credits", "about", "edition", "colors", "front", "back", "layout", "gloss", "signs"}
SIDE = 420


def faults(folder, r):
    """What a look at the recipe alone shows"""
    from families import box
    from PIL import Image
    fam, out = os.path.basename(os.path.dirname(folder)), []
    if r.get("padforgeShell") != 1: out.append("padforgeShell is not 1")
    if r["family"] != fam: out.append(f"family {r['family']} lies in the folder {fam}")
    for k in ("name", "credits"):
        if not str(r.get(k) or "").strip(): out.append(f"{k} is empty")
    out += [f"unknown field {k}" for k in r if k not in KNOWN]
    lo, hi = box(fam); want = (hi[0] - lo[0]) / (hi[2] - lo[2])
    for k in ("front", "back", "layout", "signs"):
        q = r.get(k); name = q.get("picture") if isinstance(q, dict) else q
        if not name: continue
        if "/" in name or "\\" in name: out.append(f"{k}: {name} is not at the top level")
        if not os.path.exists(f"{folder}/{name}"): out.append(f"{k}: {name} is missing"); continue
        if os.path.getsize(f"{folder}/{name}") > 16 * 1024 * 1024: out.append(f"{k}: {name} is larger than 16 MB")
        w, h = Image.open(f"{folder}/{name}").size
        if k in ("front", "back") and abs(w / h / want - 1) > 0.01: out.append(f"{k}: {name} is {w} x {h}, the frame wants {w} x {round(w / want)}")
        if k in ("layout", "signs") and w != h: out.append(f"{k}: {name} is {w} x {h} and not square")
    if not os.path.exists(folder + "/sources.txt"): out.append("sources.txt is missing")
    return out


def renew(folder, after):
    """compare.png with the new previews in its right half, when a former drawing of the same views stands there. Returns whether it did."""
    import numpy as np
    from PIL import Image
    p = folder + "/compare.png"
    if not os.path.exists(p): return False
    im = np.asarray(Image.open(p).convert("RGB")).copy(); H, W = im.shape[:2]; at = done = 0
    for b in after:
        h, w = b.shape[:2]
        if W != 2 * w or at + h > H: break
        off = [np.abs(im[y:y + h:4, w::4].astype(np.int16) - b[::4, ::4]).mean() for y in range(at, min(at + h // 7, H - h) + 1)]; y = at + int(np.argmin(off))
        if min(off) > 14: break
        im[at:y + h, w:] = im[at, W - 1]; im[y:y + h, w:] = b; done += 1; at = 2 * y - at + h
    if done: Image.fromarray(im).save(p, compress_level=2)
    return done > 0


def one(folder):
    from PIL import Image
    import compose, preview
    t = time.time(); who = "/".join(folder.split("/")[-2:])
    try:
        r = compose.recipe(folder); bad = faults(folder, r)
        look = compose.compose(folder); compose.save(folder, look); g = float(r.get("gloss", 0) or 0); after = {}
        for v in ("front", "back", "angle"):
            after[v] = preview.draw(r["family"], look, v, g); Image.fromarray(after[v]).save(f"{folder}/preview-{v}.png", compress_level=2)
        new = renew(folder, [after["front"], after["back"]]); return who, bad, new, time.time() - t
    except SystemExit as e: return who, [str(e)], False, time.time() - t
    except Exception as e: return who, [f"{type(e).__name__}: {e} ({traceback.extract_tb(e.__traceback__)[-1].name})"], False, time.time() - t


def sheets(folders, out, per=12, cols=2):
    from PIL import Image, ImageDraw, ImageFont
    os.makedirs(out, exist_ok=True); font = ImageFont.truetype("C:/Windows/Fonts/segoeuib.ttf", 17); fams = {}
    for f in folders: fams.setdefault(f.split("/")[-2], []).append(f)
    for fam, fs in fams.items():
        tiles = []
        for f in fs:
            if not os.path.exists(f + "/preview-front.png"): continue
            t = []
            for v in ("front", "back"):
                im = Image.open(f"{f}/preview-{v}.png").convert("RGB"); t.append(im.resize((SIDE, round(im.height * SIDE / im.width)), Image.LANCZOS))
            h = max(i.height for i in t); tile = Image.new("RGB", (2 * SIDE, h + 26), (246, 246, 247))
            for i, im in enumerate(t): tile.paste(im, (i * SIDE, (h - im.height) // 2))
            ImageDraw.Draw(tile).text((SIDE, h + 1), f.split("/")[-1], font=font, fill=(20, 22, 26), anchor="ma"); tiles.append(tile)
        for k in range(0, len(tiles), per):
            b = tiles[k:k + per]; H = max(t.height for t in b); s = Image.new("RGB", (cols * 2 * SIDE, -(-len(b) // cols) * H), (246, 246, 247))
            for i, t in enumerate(b): s.paste(t, (i % cols * 2 * SIDE, i // cols * H))
            s.save(f"{out}/{fam}-{k // per + 1}.jpg", quality=90)
        print(f"sheets: {fam}, {len(tiles)} shells, {-(-len(tiles) // per)} pages in {out}")


def main(argv):
    arg = lambda n, d=None: argv[argv.index(n) + 1].replace("\\", "/") if n in argv else d
    root = argv[0].replace("\\", "/").rstrip("/") if argv and not argv[0].startswith("--") else os.path.dirname(os.path.dirname(os.path.abspath(__file__))).replace("\\", "/") + "/shells"
    from families import FAMILIES
    only = arg("--only"); folders = [p.replace("\\", "/")[:-len("/shell.json")] for p in sorted(glob.glob(f"{root}/*/*/shell.json"))]
    folders = [f for f in folders if f.split("/")[-2] in FAMILIES and not f.split("/")[-1].startswith("_") and (not only or f.endswith("/" + only) or f"/{only}/" in f)]
    t = time.time(); n = bad = new = 0
    if "--sheets-only" not in argv:
        with mp.get_context("spawn").Pool(int(arg("--jobs", 8))) as pool:
            for who, faulty, renewed, s in pool.imap_unordered(one, folders, chunksize=2):
                n += 1; new += renewed; bad += bool(faulty)
                for q in faulty: print(f"FAULT {who}: {q}", flush=True)
        print(f"{n} shells built in {time.time() - t:.0f} s, {bad} with a fault, {new} times compare.png with the new preview")
    sheets(folders, arg("--sheets", tempfile.gettempdir().replace("\\", "/") + "/padforge-shell-sheets"))


if __name__ == "__main__": main(sys.argv[1:])
