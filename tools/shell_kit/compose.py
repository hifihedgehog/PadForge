"""Puts a shell recipe together: python -X utf8 compose.py SHELLFOLDER   ->  SHELLFOLDER/out/Body.png, Decal.png, Transparent.png (or parts.json and MainBody.png)

The steps are the ones of the format: for every texel whose region has a color or a picture
  1. c = the region's color, else the base atlas' own texel (then step 3 is left out)
  2. a "front" or "back" picture that names the region lies over it by its alpha, placed by the texel's place on the model
  3. c = clamp(c * Detail / 128)
  4. "layout" lies over it by its alpha, in the atlas' own layout
  5. families with signs printed into the atlas: Signs.png on top
"""
import sys
from families import *
import cv2

GROUPS = {"letterA": "letters", "letterB": "letters", "letterX": "letters", "letterY": "letters", "backsigns": "signs", "arrows": "signs", "mute": "small"}


def hexrgb(s):
    s = s.strip().lstrip("#"); s = "".join(c * 2 for c in s) if len(s) == 3 else s
    return np.array([int(s[i:i + 2], 16) for i in (0, 2, 4)], np.float32)


def recipe(folder):
    r = json.load(open(folder + "/shell.json", encoding="utf-8-sig")); bad = [k for k in r.get("colors", {}) if k not in NAMES + ["letters"]]
    if bad: raise SystemExit(f"shell.json: unknown color name {', '.join(bad)}. Known: {', '.join(NAMES[1:] + ['letters'])}")
    if r["family"] not in FAMILIES: raise SystemExit(f"family {r['family']} is not in the kit. Known: {', '.join(FAMILIES)}")
    return r


def colors(r):
    """Index of the region -> color"""
    C = r.get("colors", {}); out = {}
    for i, n in enumerate(NAMES):
        v = C.get(n) or C.get(GROUPS.get(n, "")); out[i] = hexrgb(v) if v and v != "none" else None
    return out


def left_out(r):
    """Names of the signs the shell leaves out: "mark": "none" takes the printed logo away"""
    C = r.get("colors", {}); return {n for n in NAMES[1:] if (C.get(n) or C.get(GROUPS.get(n, ""))) == "none"}


# The caps of the Xbox Series below their letters A, B, X and Y: the middle of each face as one looks straight at the model, and in the
# atlas, both 0 to 1. The family's picture and its fine shading hold the letter's shadow there (the program's ShellCaps.cs).
CAPS = {"letterA": ((0.75346, 0.36674), (0.03796, 0.65402)), "letterB": ((0.82181, 0.26429), (0.95903, 0.78236)),
        "letterX": ((0.68665, 0.26414), (0.97058, 0.64406)), "letterY": ((0.75366, 0.16224), (0.19773, 0.67244))}
CAP_RADIUS, CAP_SCALE, CAP_COLOR = 42 / 2048, (0.6296, 0.4068), (44, 44, 44)


def below(letter, x, y):
    """The place in the atlas of the cap below a letter, for a place on the model"""
    (mx, my), (ax, ay) = CAPS[letter]; return ax + (x - mx) * CAP_SCALE[0], ay + (y - my) * CAP_SCALE[1]


def even_caps(r, base, det):
    """Base picture and fine shading with an even cap where the shell leaves the letter out"""
    gone = [n for n in CAPS if n in left_out(r)] if r["family"] == "XboxSeries" else []
    if not gone: return base, det
    base, det = base.copy(), det.copy(); h, w = det.shape; y, x = np.mgrid[:h, :w]
    for n in gone:
        ax, ay = CAPS[n][1]; q = np.hypot((x + 0.5) / w - ax, (y + 0.5) / h - ay) < CAP_RADIUS; base[q, :3] = CAP_COLOR; det[q] = 128
    return base, det


def picture(folder, name):
    return np.ascontiguousarray(np.asarray(Image.open(f"{folder}/{name}").convert("RGBA")))


_maps = {}


def maps(fam, kind="body"):
    """Regions, detail and the place on the model of every texel"""
    if (fam, kind) in _maps: return _maps[fam, kind]
    a, b = ("Regions.png", "Detail.jpg") if kind == "body" else ("DecalRegions.png", "DecalDetail.jpg") if kind == "decal" else (f"{kind.title()}Regions.png", f"{kind.title()}Detail.jpg")
    d = f"{MAPS}/{fam}/Shell"
    if not os.path.exists(f"{d}/{a}"): return None
    reg = np.asarray(Image.open(f"{d}/{a}")); det = np.asarray(Image.open(f"{d}/{b}").convert("L")); c = f"{CACHE}/place-{fam}-{kind}.npy"
    place = None
    if kind == "body" and not (os.path.exists(c) and os.path.getmtime(c) > max(os.path.getmtime(f"{d}/{a}"), newest(fam))):
        L = layout(fam, kind); _, idx, _ = widen(L["reg"], L["part"] >= 0); lo, hi = box(fam); q = L["pos"][idx[0], idx[1]]
        place = np.stack([(q[:, :, 0] - lo[0]) / (hi[0] - lo[0]), (hi[2] - q[:, :, 2]) / (hi[2] - lo[2])], 2).astype(np.float32); own = f"{c}.{os.getpid()}.npy"; np.save(own, place)
        try: os.replace(own, c)
        except OSError: os.remove(own)                                       # another run reads the old file just now, the next one writes it
    _maps[fam, kind] = (reg, det, place if place is not None else np.load(c, mmap_mode="r") if kind == "body" else None); return _maps[fam, kind]


@nb.njit(cache=True)
def _at(img, x, y, o):
    h, w = img.shape[0], img.shape[1]; x = x * w - 0.5; y = y * h - 0.5; x0 = int(np.floor(x)); y0 = int(np.floor(y)); fx = x - x0; fy = y - y0
    a = min(max(x0, 0), w - 1); b = min(max(x0 + 1, 0), w - 1); c = min(max(y0, 0), h - 1); d = min(max(y0 + 1, 0), h - 1)
    p0 = (1 - fx) * (1 - fy) * img[c, a, 3]; p1 = fx * (1 - fy) * img[c, b, 3]; p2 = (1 - fx) * fy * img[d, a, 3]; p3 = fx * fy * img[d, b, 3]; o[3] = p0 + p1 + p2 + p3      # weighed by their alpha, so what is clear brings no color in
    for k in range(3): o[k] = (img[c, a, k] * p0 + img[c, b, k] * p1 + img[d, a, k] * p2 + img[d, b, k] * p3) / o[3] if o[3] > 0 else 0


@nb.njit(parallel=True, cache=True)
def _paint(base, reg, det, place, C, has, F, Fon, B, Bon, Y, hasY, out):
    H, W = reg.shape
    for y in nb.prange(H):
        q = np.zeros(4, np.float32); c = np.zeros(3, np.float32)
        for x in range(W):
            r = reg[y, x]
            for k in range(out.shape[2]): out[y, x, k] = base[y, x, k]
            if r == 0: continue
            touched = has[r] or Fon[r] or Bon[r]
            if touched:
                for k in range(3): c[k] = C[r, k] if has[r] else base[y, x, k]
                if Fon[r]:
                    _at(F, place[y, x, 0], place[y, x, 1], q); a = q[3] / 255
                    for k in range(3): c[k] = q[k] * a + c[k] * (1 - a)
                if Bon[r]:
                    _at(B, 1 - place[y, x, 0], place[y, x, 1], q); a = q[3] / 255
                    for k in range(3): c[k] = q[k] * a + c[k] * (1 - a)
                if has[r]:
                    for k in range(3): c[k] = min(max(c[k] * det[y, x] / 128, 0), 255)
            else:
                for k in range(3): c[k] = base[y, x, k]
            if hasY and Y[y, x, 3] > 0:
                a = Y[y, x, 3] / 255
                for k in range(3): c[k] = Y[y, x, k] * a + c[k] * (1 - a)
            for k in range(3): out[y, x, k] = int(min(max(c[k] + 0.5, 0), 255))


NONE = np.zeros((1, 1, 4), np.uint8)


def paint(base, fam, kind, C, r=None, folder=None):
    """One atlas. base: (h,w,3 or 4) uint8"""
    M = maps(fam, kind)
    if M is None: return base
    reg, det, place = M; n = len(NAMES); has = np.array([c is not None for c in C.values()]); col = np.array([c if c is not None else np.zeros(3) for c in C.values()], np.float32); on = {}; pic = {}
    if base.shape[:2] != reg.shape: base = np.asarray(Image.fromarray(base).resize(reg.shape[::-1], Image.LANCZOS))
    if r and kind == "body": base, det = even_caps(r, base, det)
    for side in ("front", "back"):
        on[side] = np.zeros(n, bool); pic[side] = NONE; q = r.get(side) if r else None
        if q:
            names = q.get("on", ["shell"] if side == "front" else ["back"]); bad = [i for i in names if i not in NAMES]
            if bad: raise SystemExit(f"shell.json: {side}.on names an unknown region {bad}")
            on[side][[NAMES.index(i) for i in names]] = True; pic[side] = picture(folder, q["picture"])
    Y = NONE
    if r and r.get("layout"):
        Y = picture(folder, r["layout"]); Y = Y if Y.shape[:2] == reg.shape else np.asarray(Image.fromarray(Y).resize(reg.shape[::-1], Image.LANCZOS))
    out = np.empty(base.shape, np.uint8); place = place if place is not None else np.zeros((1, 1, 2), np.float32)
    _paint(np.ascontiguousarray(base), np.ascontiguousarray(reg), np.ascontiguousarray(det), np.ascontiguousarray(place), col, has, pic["front"], on["front"], pic["back"], on["back"], Y, Y is not NONE, out)
    return out


def without(fam, signs, r):
    """A picture of the signs, clear where the shell leaves one out"""
    gone = [NAMES.index(n) for n in left_out(r)]
    if gone: signs = signs.copy(); signs[np.isin(maps(fam, "decal")[0], gone)] = 0
    return signs


def compose(folder):
    """The finished pictures of a recipe: {body, decal, trans, stick}, as arrays"""
    r = recipe(folder); fam = r["family"]; F = FAMILIES[fam]; C = colors(r); d = f"{MODELS}/{F['dir']}"; out = dict(recipe=r)
    if not F.get("atlas"): return parts_look(folder, r, C, out)
    if fam == "DS4" and C[3] is None: C[3] = C[1]                             # the round plates are the shell's color without one of their own
    out["body"] = paint(rgb(f"{d}/{F['atlas']}"), fam, "body", C, r, folder)
    D = dict(C); D[11] = C[11] if C[11] is not None else C[1]                  # the X of the Xbox button without a color of its own is the shell's
    own = r.get("signs")                                                      # a picture in the layout of Decal.png that takes its place before the colors go in
    if F.get("decal"): out["decal"] = without(fam, paint(np.asarray(Image.open(f"{folder}/{own}" if own else f"{d}/{F['decal']}").convert("RGBA")), fam, "decal", D), r)
    if F.get("label"): out["decal"] = np.asarray(Image.open(f"{d}/{F['label']}").convert("RGBA"))
    if F.get("printed"):                                                    # signs that are printed into the atlas: put together like Decal.png, then laid on the body
        q = without(fam, paint(np.asarray(Image.open(f"{folder}/{own}" if own else f"{MAPS}/{fam}/Shell/Signs.png").convert("RGBA")), fam, "decal", D), r).astype(np.float32); a = q[:, :, 3:4] / 255; out["body"] = (q[:, :, :3] * a + out["body"] * (1 - a) + 0.5).astype(np.uint8)
    if F.get("trans"): out["trans"] = paint(np.asarray(Image.open(f"{d}/{F['trans']}").convert("RGBA")), fam, "trans", C)
    if F.get("plain"):                                                      # parts beside the atlas: the color of their region, or their own
        out["plain"] = {}
        for n, m, k in parts(fam):
            if k != "plain": continue
            g = int(np.bincount(region_of(fam, n, m)).argmax()); c = C[g] if g else None; out["plain"][n] = tuple(int(v) for v in (c if c is not None else hexrgb(next(v for q, v in F["plain"].items() if fnmatch.fnmatch(n, q)))))
    if F.get("stick"): out["stick"] = paint(rgb(f"{d}/{F['stick']}"), fam, "stick", C)
    return out


@nb.njit(parallel=True, cache=True)
def _half(img, back, half, h, out, C):
    for y in nb.prange(h):
        q = np.zeros(4, np.float32)
        for x in range(half):
            _at(img, (x + 0.5) / half, (y + 0.5) / h, q); a = q[3] / 255
            for k in range(3): out[y, x, k] = q[k] * a + out[y, x, k] * (1 - a)


def two_halves(folder, r, front, back):
    """The body's picture: the front half on the left, the back half on the right, each as one looks straight at it. front, back: (region, color) under them"""
    lo, hi = box(r["family"]); half = 1024; h = int(round(half * (hi[2] - lo[2]) / (hi[0] - lo[0]))); out = np.empty((h, 2 * half, 3), np.float32)
    for i, (reg, c) in enumerate((front, back)):
        t = np.empty((h, half, 3), np.float32); t[:] = c
        for side in ("front", "back"):
            q = r.get(side)
            if not q or NAMES[reg] not in q.get("on", ["shell"] if side == "front" else ["back"]): continue
            im = picture(folder, q["picture"]); im = im if (side == "front") == (i == 0) else np.ascontiguousarray(im[:, ::-1]); _half(im, False, half, h, t, np.zeros(3, np.float32))
        out[:, i * half:(i + 1) * half] = t
    return (np.clip(out, 0, 255) + 0.5).clip(0, 255).astype(np.uint8)


def parts_look(folder, r, C, out):
    """A family without an atlas: a color per part, and the body in a picture of its two halves. A picture that names another region lies on the parts of that region the same way."""
    fam = r["family"]; F = FAMILIES[fam]; own = F["own"]; P = {}; T = []; row = {}; rows = []; named = {NAMES.index(n) for s in ("front", "back") if r.get(s) for n in r[s].get("on", ["shell"] if s == "front" else ["back"])}
    def base(n):
        s = (own.get(n) or next((v for q, v in sorted(own.items(), key=lambda i: -len(i[0])) if fnmatch.fnmatch(n, q)))).lstrip("#"); return [int(s[i:i + 2], 16) for i in range(0, len(s), 2)]
    under = lambda i, n: C[i] if C[i] is not None else np.array(base(n)[:3], np.float32)
    rows.append(two_halves(folder, r, (1, under(1, "MainBody")), (2, under(2, "MainBody"))))
    for n, m, k in parts(fam):
        g = region_of(fam, n, m); g = int(np.bincount(g).argmax()); b = base(n); c = C[g] if g else None
        P[n] = tuple(int(v) for v in (c if c is not None else b[:3])); T.append([*P[n], b[3] if len(b) > 3 else 255] if k == "trans" else [0, 0, 0, 0])
        if n in F["halves"] and (n not in F.get("stays", []) or c is not None or g in named): row[n] = 0
        elif n not in F["halves"] and g in named and k == "body" and (g != 2 or n in F.get("rear", [])): u = np.array(P[n], np.float32); rows.append(two_halves(folder, r, (g, u), (g, u))); row[n] = len(rows) - 1
    out.update(parts=P, row=row, main=np.concatenate(rows), rows=len(rows), halves=rows[0], trans=np.array([T], np.uint8)); return out


def save(folder, look):
    o = folder + "/out"; os.makedirs(o, exist_ok=True)
    for k, n in (("body", "Body.png"), ("decal", "Decal.png"), ("trans", "Transparent.png"), ("stick", "StickModule.png"), ("halves", "MainBody.png")):
        if k in look and look[k] is not None and not (k == "trans" and "parts" in look): Image.fromarray(look[k]).save(f"{o}/{n}", compress_level=1)
    if "parts" in look: json.dump(look["parts"], open(f"{o}/parts.json", "w"), indent=1)
    return o


if __name__ == "__main__":
    f = sys.argv[1].replace("\\", "/").rstrip("/"); print("written:", save(f, compose(f)))
