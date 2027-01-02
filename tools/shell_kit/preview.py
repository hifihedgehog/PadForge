"""Shows a shell: python -X utf8 preview.py SHELLFOLDER [--photo FRONTPHOTO] [--photo-back BACKPHOTO]
Writes preview-front.png, preview-back.png, preview-angle.png and compare.png into the folder. No graphics card, a few seconds."""
import sys, time
from compose import *

SHOW = 1000


@nb.njit(cache=True)
def _tex(img, u, v, o):
    h, w = img.shape[0], img.shape[1]; x = u / 65535.0 * w - 0.5; y = v / 65535.0 * h - 0.5; x0 = int(np.floor(x)); y0 = int(np.floor(y)); fx = x - x0; fy = y - y0
    a = min(max(x0, 0), w - 1); b = min(max(x0 + 1, 0), w - 1); c = min(max(y0, 0), h - 1); d = min(max(y0 + 1, 0), h - 1)
    for k in range(img.shape[2]): o[k] = (img[c, a, k] * (1 - fx) + img[c, b, k] * fx) * (1 - fy) + (img[d, a, k] * (1 - fx) + img[d, b, k] * fx) * fy


@nb.njit(parallel=True, cache=True)
def _draw(tex, own, bpart, buv, bsh, bsp, dtex, dpart, duv, ttex, tpart, tuv, tsh, tsp, gloss, ground, lin, S, out):
    H, W = bpart.shape; h, w = out.shape[0], out.shape[1]
    for j in nb.prange(h):
        c = np.zeros(4, np.float32); q = np.zeros(4, np.float32)
        for i in range(w):
            r = g = b = 0.0; n = 0
            for y in range(int(j * S), max(int(j * S) + 1, int((j + 1) * S))):
                for x in range(int(i * S), max(int(i * S) + 1, int((i + 1) * S))):
                    if y >= H or x >= W: continue
                    n += 1; p = bpart[y, x]
                    if p < 0: r += ground[0]; g += ground[1]; b += ground[2]; continue
                    if own[p, 3] >= 0: c[0] = own[p, 0]; c[1] = own[p, 1]; c[2] = own[p, 2]
                    if own[p, 3] != 0: _tex(tex, buv[y, x, 0], buv[y, x, 1], q); a = 1.0; c[0] = q[0]; c[1] = q[1]; c[2] = q[2]
                    if dpart.shape[0] == H and dpart[y, x] >= 0:
                        _tex(dtex, duv[y, x, 0], duv[y, x, 1], q); a = q[3] / 255
                        for k in range(3): c[k] = q[k] * a + c[k] * (1 - a)
                    f = 0.10 + 0.93 * bsh[y, x]; sp = 0.035 * (1 + 3 * gloss) * bsp[y, x] ** (1 + 2 * gloss)
                    if tpart.shape[0] == H and tpart[y, x] >= 0:              # clear plastic on top, mixed in gamma values as the program does
                        _tex(ttex, tuv[y, x, 0], tuv[y, x, 1], q); a = q[3] / 255; f = 0.10 + 0.93 * tsh[y, x]; sp = 0.10 * tsp[y, x] ** 3
                        for k in range(3): c[k] = q[k] * a + c[k] * (1 - a)
                    l0 = lin[int(c[0])] * f + sp; l1 = lin[int(c[1])] * f + sp; l2 = lin[int(c[2])] * f + sp
                    r += min(l0, 1.0); g += min(l1, 1.0); b += min(l2, 1.0)
            n = max(n, 1); out[j, i, 0] = r / n; out[j, i, 1] = g / n; out[j, i, 2] = b / n


LIN = ((np.arange(256) / 255) ** 2.2).astype(np.float32)


def gone(fam, look):
    """Names of the parts that the shell leaves out, and of the letters that are pieces of their caps' meshes, made ready without them"""
    out = left_out(look.get("recipe") or {}); names = set()
    if not out: return ()
    for n, m, _ in parts(fam):
        there = region_of(fam, n, m); most = NAMES[int(np.bincount(there).argmax())]
        if most in out: names.add(n)
        elif most == "buttons": names |= {NAMES[i] for i in np.unique(there)} & out
    names = tuple(sorted(names))
    there = view_folder(fam, "angle", names) + "/view.json"
    if names and not (os.path.exists(there) and os.path.getmtime(there) > newest(fam)):
        import build; build.views(fam, without=names)
    return names


def draw(fam, look, view, gloss=0.0, ground=(246, 246, 247)):
    d = view_folder(fam, view, gone(fam, look)); V = json.load(open(d + "/view.json")); B = lambda l, k: np.load(f"{d}/{l}-{k}.npy")
    kinds = [k for _, k in V["parts"]]; n = len(kinds); own = np.full((n, 4), -1, np.float32); tex = look.get("body"); E = (np.zeros((1, 1), np.int16), np.zeros((1, 1, 2), np.uint16), np.zeros((1, 1), np.float32))
    if look.get("parts"):                                                   # a color per part, own[p,3]: 0 flat, 1 the picture
        for i, (name, _) in enumerate(V["parts"]): own[i, :3] = look["parts"].get(name, (90, 90, 90)); own[i, 3] = 1 if name in look["row"] else 0
        tex = look["main"] if look.get("main") is not None else NONE
    for i, (name, _) in enumerate(V["parts"]):
        if name in look.get("plain", {}): own[i, :3] = look["plain"][name]; own[i, 3] = 0
    part, uv, sh, sp = B("body", "part"), B("body", "uv"), B("body", "shade").astype(np.float32), B("body", "spec").astype(np.float32)
    if look.get("parts"): line = np.array([look["row"].get(name, 0) for name, _ in V["parts"]] + [0]); uv = uv.copy(); uv[:, :, 1] = (uv[:, :, 1].astype(np.float32) + 65535 * line[part]) / look["rows"]      # each region with a picture has a row of its own
    if "stick" in look: s = np.isin(part, [i for i, k in enumerate(kinds) if k == "stick"]); tex = np.concatenate([tex, look["stick"]], 1); uv = uv.copy(); uv[:, :, 0] = uv[:, :, 0] // 2 + (s * 32768).astype(np.uint16)
    dl = (B("decal", "part"), B("decal", "uv")) if "decal" in V["layers"] and look.get("decal") is not None else E[:2]; tl = (B("trans", "part"), B("trans", "uv"), B("trans", "shade").astype(np.float32), B("trans", "spec").astype(np.float32)) if "trans" in V["layers"] and look.get("trans") is not None else E + (E[2],)
    S = (V["crop"][2] - V["crop"][0]) / SHOW; H, W = part.shape; out = np.empty((int(H / S), int(W / S), 3), np.float32)
    _draw(np.ascontiguousarray(tex), own, part, uv, sh, sp, np.ascontiguousarray(look["decal"]) if look.get("decal") is not None else NONE, dl[0], dl[1], np.ascontiguousarray(look["trans"]) if look.get("trans") is not None else NONE, tl[0], tl[1], tl[2], tl[3], float(gloss), LIN[list(ground)], LIN, S, out)
    return (np.clip(out, 0, 1) ** (1 / 2.2) * 255 + 0.5).astype(np.uint8)


def fit(img, w, h, ground=246):
    s = min(w / img.shape[1], h / img.shape[0]); r = cv2.resize(img, (max(1, int(img.shape[1] * s)), max(1, int(img.shape[0] * s))), interpolation=cv2.INTER_AREA if s < 1 else cv2.INTER_CUBIC)
    o = np.full((h, w, 3), ground, np.uint8); y, x = (h - r.shape[0]) // 2, (w - r.shape[1]) // 2; o[y:y + r.shape[0], x:x + r.shape[1]] = r; return o


def subject(path):
    """A photo cut to the controller on its plain ground"""
    im = Image.open(path).convert("RGBA"); a = np.asarray(im)
    if a[:, :, 3].min() < 250: k = a[:, :, 3] > 8
    else:
        e = np.concatenate([a[0], a[-1], a[:, 0], a[:, -1]])[:, :3].astype(int); g = np.median(e, 0); k = np.abs(a[:, :, :3].astype(int) - g).max(2) > 14
    flat = Image.new("RGBA", im.size, (246, 246, 247, 255)); flat.alpha_composite(im); y, x = np.nonzero(cv2.morphologyEx(k.astype(np.uint8), cv2.MORPH_OPEN, np.ones((5, 5), np.uint8)))
    if len(y) < 100: return np.asarray(flat.convert("RGB"))
    p = int(0.02 * a.shape[1]); return np.asarray(flat.convert("RGB"))[max(0, y.min() - p):y.max() + p, max(0, x.min() - p):x.max() + p]


def previews(folder, look, photo=None, photo_back=None):
    fam = look["recipe"]["family"]; g = float(look["recipe"].get("gloss", 0) or 0); P = {}
    for v in ("front", "back", "angle"):
        P[v] = draw(fam, look, v, g); Image.fromarray(P[v]).save(f"{folder}/preview-{v}.png", compress_level=2)
    rows = []
    for ph, v in ((photo, "front"), (photo_back, "back")):
        if ph:
            a = P[v]; b = subject(ph); h = max(a.shape[0], int(b.shape[0] * a.shape[1] / b.shape[1])); h = min(h, int(1.25 * a.shape[0])); rows.append(np.concatenate([fit(b, a.shape[1], h), fit(a, a.shape[1], h)], 1))
    if not rows: rows = [np.concatenate([P["front"], fit(P["back"], P["front"].shape[1], P["front"].shape[0])], 1)]
    w = max(r.shape[1] for r in rows); rows = [np.pad(r, ((0, 0), (0, w - r.shape[1]), (0, 0)), constant_values=246) for r in rows]; Image.fromarray(np.concatenate(rows, 0)).save(f"{folder}/compare.png", compress_level=2)
    return P


def main(argv):
    f = argv[0].replace("\\", "/").rstrip("/"); arg = lambda n: argv[argv.index(n) + 1].replace("\\", "/") if n in argv else None; t = time.time()
    look = compose(f); save(f, look); previews(f, look, arg("--photo"), arg("--photo-back")); print(f"{look['recipe']['name']}: out/, preview-front.png, preview-back.png, preview-angle.png, compare.png in {f}  ({time.time() - t:.1f} s)")


if __name__ == "__main__": main(sys.argv[1:])
