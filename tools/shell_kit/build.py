"""Makes the files of a family: python -X utf8 build.py FAMILY [regions] [views]"""
import sys, time
from families import *
import cv2
import hidden

SHELL = MAPS


def seen(fam, n=1000):
    """Which triangles of each part can be seen from outside, from 26 directions."""
    ps = [(a, m) for a, m, k in parts(fam) if k in ("body", "stick")]
    V = np.concatenate([m.v for _, m in ps]).astype(np.float64); c = (V.reshape(-1, 3).min(0) + V.reshape(-1, 3).max(0)) / 2; r = np.linalg.norm(V.reshape(-1, 3) - c, axis=1).max()
    hit = np.zeros(len(V), np.int64)
    for x in (-1, 0, 1):
        for y in (-1, 0, 1):
            for z in (-1, 0, 1):
                if x == y == z == 0: continue
                d = np.array([x, y, z], float); d /= np.linalg.norm(d); u = np.cross(d, [0.3, 0.5, 0.81]); u /= np.linalg.norm(u); w = np.cross(d, u)
                q = (V - c) @ np.stack([u, w, d], 1); zb = np.full((n, n), 1e9, np.float32); f = np.full((n, n), -1, np.int32); b = np.zeros((n, n, 2), np.float32)
                raster_z((q[:, :, 0] / r + 1) * n / 2, (q[:, :, 1] / r + 1) * n / 2, -q[:, :, 2], np.arange(len(V)), zb, f, b, n, n, 0)
                hit += np.bincount(f[f >= 0], minlength=len(V))
    out = {}; i = 0
    for a, m in ps: out[a] = hit[i:i + len(m)]; i += len(m)
    return out


def dots(light, det, reg, r):
    """The dots of region `r`, as the plain atlas has them. The map's own making takes small things out, prints and dots alike, so a colored handle came out smooth.
    Each dot is a small bright point with little shade beside it, as in photos of colored handles."""
    from scipy.ndimage import distance_transform_edt
    m = reg == r; near = distance_transform_edt(~m, return_indices=True)[1]                                       # outside the region the nearest texel of it, so that no edge is a dot
    light = light[near[0], near[1]]; soft = cv2.GaussianBlur(det.astype(np.float32)[near[0], near[1]], (0, 0), 7)
    around = cv2.GaussianBlur(cv2.medianBlur(np.clip(light * 3, 0, 255).astype(np.uint8), 23).astype(np.float32) / 3, (0, 0), 4); d = light / np.maximum(around, 1) - 1
    up = np.clip(d, 0, None); up *= 1.5 * np.clip(up / np.percentile(up[m], 99.7), 0, 1) ** 1.5
    return np.where(m, np.clip(soft * (1 + up + 0.5 * np.clip(d, None, 0)), 0, 255), det)


def regions(fam):
    F = FAMILIES[fam]
    if F.get("own_shading"): return regions_ds3(fam)
    dst = f"{SHELL}/{F.get('shell', fam)}/Shell"; os.makedirs(dst, exist_ok=True); os.makedirs(f"{KIT}/{fam}", exist_ok=True)
    L = layout(fam); cov = L["part"] >= 0
    if "fix" in F: L["reg"] = F["fix"](L, L["reg"].copy())
    reg, idx, k = widen(L["reg"], cov); clean = printed(fam, dst) if "printed" in F else F["clean"](L) if "clean" in F else None
    # ---- the fine shading
    vis = seen(fam); names = list(L["names"]); seen_tex = np.zeros(cov.shape, bool)
    for i, n in enumerate(names):
        m = dict((a, b) for a, b, c in parts(fam))[n]; f = np.full(cov.shape, -1, np.int32); b = np.zeros(cov.shape + (2,), np.float32)
        raster_uv(m.uv[:, :, 0].astype(np.float64) * 2048, m.uv[:, :, 1].astype(np.float64) * 2048, f, b, 2048, 2048)
        q = (L["part"] == i) & (f >= 0); seen_tex[q] = vis[n][f[q]] > 0
    det = np.full(cov.shape, 128.0, np.float32); info = {}
    for r in np.unique(L["reg"]):
        if r == 0: continue
        src, ch = F["detail"].get(int(r), F["detail"]["*"]); im = (rgb(f"{MODELS}/{src}") if clean is None else clean).astype(np.float32); s = cov & (L["reg"] == r)
        for part_ in ([None] if r not in F.get("ref_by_part", ()) else np.unique(L["part"][s])):
            t = s if part_ is None else s & (L["part"] == part_)
            v = im[t & seen_tex] if (t & seen_tex).sum() > 200 else im[t]; med = np.median(v, 0)
            c = ch if ch is not None else (None if med.max() - med.min() < 40 else int(np.argmax(med)))
            lum = im.sum(2) if c is None else im[:, :, c]; w = lum[t & seen_tex] if (t & seen_tex).sum() > 200 else lum[t]
            front = t & seen_tex & (L["nor"][:, :, 1] < -0.93 * np.maximum(np.linalg.norm(L["nor"], axis=2), 1e-6))
            if r in (4, 5, 6, 9, 10, 11, 13) and front.sum() > 300: w = lum[front]; w = w[(w >= np.percentile(w, 25)) & (w <= np.percentile(w, 75))]     # a cap, a key, the top of a stick: what looks straight to the front is flat
            else: w = w[w >= np.median(w)]
            h, e = np.histogram(w, bins=np.arange(0, 772, 2)); h = np.convolve(h, np.ones(3), "same"); i = int(np.argmax(h)); u = w[(w >= e[max(i - 1, 0)]) & (w < e[min(i + 2, len(e) - 1)])]; ref = max(float(np.median(u)), 1)   # the flat part
            if ref > (740 if c is None else 249): ref = 765.0 if c is None else 255.0
            d = 128 * lum / ref
            if ref < (240 if c is None else 80):                          # a dark atlas has few steps, so its noise is smoothed inside the region
                w0 = t.astype(np.float32); sg = 1.2 if ref > 110 or c is not None else 3.0; g = cv2.GaussianBlur(cv2.medianBlur(np.clip(d, 0, 255).astype(np.uint8), 5).astype(np.float32) * w0, (0, 0), sg); d = g / np.maximum(cv2.GaussianBlur(w0, (0, 0), sg), 1e-3)
            if r in F.get("grain", {}):                                     # rubber: the grain of a black cap is too rough for a light one
                raw = 128 * lum / ref; w0 = t.astype(np.float32); soft = lambda sg: cv2.GaussianBlur(raw * w0, (0, 0), sg) / np.maximum(cv2.GaussianBlur(w0, (0, 0), sg), 1e-3); d = soft(5) + F["grain"][r] * (raw - soft(2))
            if r in F.get("flat", ()):                                      # light that was painted into the atlas goes, seams and holes stay
                keep = cv2.dilate((cv2.GaussianBlur(np.clip(d, 0, 255), (0, 0), 2) < 58).astype(np.uint8), np.ones((9, 9), np.uint8)) > 0; w0 = (t & ~keep).astype(np.float32); low = cv2.GaussianBlur(np.clip(d, 0, 255) * w0, (0, 0), 9) / np.maximum(cv2.GaussianBlur(w0, (0, 0), 9), 1e-3)
                d = np.where(keep, np.minimum(d, 128), np.clip(d / np.maximum(low, 8) * np.clip(low, 114, 132), 70, 150))
            det[t] = np.clip(d, 0, 255)[t]; info[f"{NAMES[r]}{'' if part_ is None else '/' + names[part_]}"] = (src, c, round(float(ref), 1), int(t.sum()))
    det = np.where(k, det[idx[0], idx[1]], 128); det = np.where(reg == 0, 128, det)
    if "touch_detail" in F: det = F["touch_detail"](det, L, reg)
    reg, det = hidden.through(fam, reg, det)
    if "dots" in F: det = dots(rgb(f"{MODELS}/{F['dots'][0]}").astype(np.float32).mean(2), det, reg, F["dots"][1])
    Image.fromarray(reg).save(f"{dst}/Regions.png", optimize=True)
    Image.fromarray(np.clip(det + 0.5, 0, 255).astype(np.uint8)).save(f"{dst}/Detail.jpg", quality=93, optimize=True)
    for q in ("Regions.png", "Detail.jpg"): open(f"{KIT}/{fam}/{q}", "wb").write(open(f"{dst}/{q}", "rb").read())
    print(fam, "regions", {NAMES[r]: int((L["reg"] == r).sum()) for r in np.unique(L["reg"])}); print("  detail", info)


def regions_ds3(fam="DS3"):
    import ds3_maps
    dst = f"{SHELL}/{fam}/Shell"; os.makedirs(dst, exist_ok=True); os.makedirs(f"{KIT}/{fam}", exist_ok=True); ds3_maps.make(dst, printed)
    for q in ("Regions.png", "Detail.jpg"): open(f"{KIT}/{fam}/{q}", "wb").write(open(f"{dst}/{q}", "rb").read())


def printed(fam, dst):
    """Cuts the signs out of an atlas that has them printed in: Signs.png and their regions. Returns the atlas without them."""
    F = FAMILIES[fam]; im = rgb(f"{MODELS}/{F['dir']}/{F['atlas']}"); f = im.astype(np.float32); hole = np.zeros(im.shape[:2], np.uint8); cut = np.zeros(im.shape[:2] + (4,), np.uint8); sreg = np.zeros(im.shape[:2], np.uint8)
    for r, x0, y0, x1, y1 in F["printed"]:
        t = f[y0:y1, x0:x1]; edge = np.concatenate([t[:3].reshape(-1, 3), t[-3:].reshape(-1, 3), t[:, :3].reshape(-1, 3), t[:, -3:].reshape(-1, 3)]); bg = np.median(edge, 0); d = np.abs(t - bg).max(2); top = np.percentile(d, 99.5); noise = max(np.percentile(np.abs(edge - bg).max(1), 97) * 1.25, 0.12 * top)
        a = np.clip((d - noise) / max(0.72 * top - noise, 1), 0, 1); core = np.median(t[a >= min(0.9, a.max() * 0.95)], 0); cut[y0:y1, x0:x1, :3] = core; cut[y0:y1, x0:x1, 3] = (a * 255).astype(np.uint8); sreg[y0:y1, x0:x1] = r; hole[y0:y1, x0:x1] |= (cv2.dilate((d > noise * 0.8).astype(np.uint8), np.ones((5, 5), np.uint8)) > 0).astype(np.uint8)
    Image.fromarray(cut).save(f"{dst}/Signs.png", optimize=True); Image.fromarray(sreg).save(f"{dst}/DecalRegions.png", optimize=True); Image.fromarray(np.full(im.shape[:2], 128, np.uint8)).save(f"{dst}/DecalDetail.jpg", quality=90)
    for q in ("Signs.png", "DecalRegions.png", "DecalDetail.jpg"): open(f"{KIT}/{fam}/{q}", "wb").write(open(f"{dst}/{q}", "rb").read())
    return cv2.inpaint(im, hole, 5, cv2.INPAINT_TELEA)


def paints(fam, L, s, lum):
    """The shading of parts that have more than one paint, as a glossy ring on a satin housing: each piece of the layout is measured against the paint it has"""
    vis = seen(fam); mesh = {a: b for a, b, _ in parts(fam)}; n = lum.shape[0]; det = np.full(lum.shape, 128.0, np.float32)
    for i in np.unique(L["part"][s]):
        m = mesh[str(L["names"][i])]; f = np.full((n, n), -1, np.int32); b = np.zeros((n, n, 2), np.float32); raster_uv(m.uv[:, :, 0].astype(np.float64) * n, m.uv[:, :, 1].astype(np.float64) * n, f, b, n, n); t = s & (L["part"] == i) & (f >= 0); face = f[t]; w = lum[t]; look = vis[str(L["names"][i])][face] > 0
        h, e = np.histogram(w[look] if look.sum() > 200 else w, bins=np.arange(0, 772, 4)); h = np.convolve(h, np.ones(3), "same"); own = []
        for j in np.argsort(-h):                                          # the paints: levels that many of the seen texels have, each a quarter away from the others
            if h[j] < 0.1 * look.sum(): break
            if all(abs(np.log((e[j] + 2) / q)) > 0.25 for q in own): own.append(float(e[j] + 2))
        own = np.array(own or [max(float(np.median(w)), 1)]); ch = charts(m)[face]; ref = np.empty(len(w), np.float32)
        for c in np.unique(ch): k = ch == c; ref[k] = own[np.argmin(np.abs(np.log(own / max(np.percentile(w[k], 75), 1))))]
        det[t] = np.clip(128 * w / ref, 0, 255); print("  paints of", L["names"][i], own)
    return det


def clear(fam):
    """Regions and shading of the clear plastic, and of the Edge's stick modules"""
    F = FAMILIES[fam]; dst = f"{SHELL}/{F.get('shell', fam)}/Shell"
    for kind, name, base in (("trans", "Trans", F.get("trans")), ("stick", "Stick", F.get("stick"))):
        if not base: continue
        im = np.asarray(Image.open(f"{MODELS}/{F['dir']}/{base}").convert("RGBA")).astype(np.float32); L = layout(fam, kind, im.shape[0])
        if not L["reg"].any(): continue
        cov = L["part"] >= 0; reg, idx, k = widen(L["reg"], cov); lum = im[:, :, :3].sum(2); det = np.full(cov.shape, 128.0, np.float32)
        if kind == "stick":
            for r in np.unique(L["reg"][L["reg"] > 0]):
                s = L["reg"] == r
                if r in F.get("ref_by_part", ()): det[s] = paints(fam, L, s, lum)[s]
                else: v = lum[s]; v = v[v >= np.median(v)]; det[s] = np.clip(128 * lum[s] / np.median(v), 0, 255)
        det = np.where(k, det[idx[0], idx[1]], 128); Image.fromarray(reg).save(f"{dst}/{name}Regions.png", optimize=True); Image.fromarray(np.clip(det + 0.5, 0, 255).astype(np.uint8)).save(f"{dst}/{name}Detail.jpg", quality=92, optimize=True)
        for q in (f"{name}Regions.png", f"{name}Detail.jpg"): open(f"{KIT}/{fam}/{q}", "wb").write(open(f"{dst}/{q}", "rb").read())
        print(" ", kind, {NAMES[r]: int((L["reg"] == r).sum()) for r in np.unique(L["reg"])})


def decals(fam):
    """Regions and shading of the sign atlas: signs flat, knurled rings with their texture, words pressed into triggers and bumpers a little darker than those."""
    F = FAMILIES[fam]
    if not F.get("decal"): return
    dst = f"{SHELL}/{F.get('shell', fam)}/Shell"; os.makedirs(dst, exist_ok=True); os.makedirs(f"{KIT}/{fam}", exist_ok=True); L = layout(fam, "decal"); im = np.asarray(Image.open(f"{MODELS}/{F['dir']}/{F['decal']}").convert("RGBA")).astype(np.float32); cov = L["part"] >= 0; reg = L["reg"].copy(); lum = im[:, :, :3].sum(2); det = np.full(cov.shape, 128.0, np.float32)
    if "decal_fix" in F: reg, det = F["decal_fix"](L, reg, det, im)
    s = reg == 6
    if s.any(): det[s] = np.clip(128 * lum / np.median(lum[s]) * F.get("knurl", 0.97), 0, 255)[s]
    s = (reg == 7) | (reg == 8); det[s] = F.get("pressed", 104)
    reg2, idx, k = widen(reg, cov); det = np.where(k, det[idx[0], idx[1]], 128)
    Image.fromarray(reg2).save(f"{dst}/DecalRegions.png", optimize=True); Image.fromarray(np.clip(det + 0.5, 0, 255).astype(np.uint8)).save(f"{dst}/DecalDetail.jpg", quality=92, optimize=True)
    for q in ("DecalRegions.png", "DecalDetail.jpg"): open(f"{KIT}/{fam}/{q}", "wb").write(open(f"{dst}/{q}", "rb").read())
    print("  decal", {NAMES[r]: int((reg == r).sum()) for r in np.unique(reg)})


# ---------------------------------------------------------------- the straight views
def rot(yaw, pitch):
    """Model to eye: x to the right, y away from the eye, z up."""
    a, b = np.radians(yaw), np.radians(pitch)
    z = np.array([[np.cos(a), -np.sin(a), 0], [np.sin(a), np.cos(a), 0], [0, 0, 1]]); x = np.array([[1, 0, 0], [0, np.cos(b), -np.sin(b)], [0, np.sin(b), np.cos(b)]])
    return x @ z


VIEWS = {"front": (0, 0), "back": (180, 0), "angle": (-28, 24)}


@nb.njit(parallel=True, cache=True)
def _lit(P, N, zb, M, c, d, r, n, w, out):
    for i in nb.prange(len(P)):
        dot = N[i, 0] * d[0] + N[i, 1] * d[1] + N[i, 2] * d[2]
        if dot <= 0: continue
        a0, a1, a2 = P[i, 0] + N[i, 0] * 0.25 - c[0], P[i, 1] + N[i, 1] * 0.25 - c[1], P[i, 2] + N[i, 2] * 0.25 - c[2]
        x = int(((a0 * M[0, 0] + a1 * M[1, 0] + a2 * M[2, 0]) / r + 1) * n / 2); y = int(((a0 * M[0, 1] + a1 * M[1, 1] + a2 * M[2, 1]) / r + 1) * n / 2); z = a0 * M[0, 2] + a1 * M[1, 2] + a2 * M[2, 2]
        x = min(max(x, 0), n - 1); y = min(max(y, 0), n - 1)
        if -z < zb[y, x] + 0.35: out[i] += w * dot


_zmaps = {}


def zmaps(fam, n, K):
    """The controller's shadow map from every direction of the sky, made once per run"""
    if fam in _zmaps: return _zmaps[fam]
    ps = [m for a, m, k in parts(fam) if k in ("body", "stick")]; V = np.concatenate([m.v for m in ps]).astype(np.float64); c = (V.reshape(-1, 3).min(0) + V.reshape(-1, 3).max(0)) / 2; r = np.linalg.norm(V.reshape(-1, 3) - c, axis=1).max() + 1; g = (1 + 5 ** 0.5) / 2; L = []
    for i in range(K):
        zc = 1 - 2 * (i + 0.5) / K; a = 2 * np.pi * i / g; h = (1 - zc * zc) ** 0.5; d = np.array([h * np.cos(a), h * np.sin(a), zc]); u = np.cross(d, [0.31, 0.52, 0.79]); u /= np.linalg.norm(u); M = np.stack([u, np.cross(d, u), d], 1); q = (V - c) @ M
        zb = np.full((n, n), 1e9, np.float32); f = np.full((n, n), -1, np.int32); b = np.zeros((n, n, 2), np.float32); raster_z((q[:, :, 0] / r + 1) * n / 2, (q[:, :, 1] / r + 1) * n / 2, -q[:, :, 2], np.arange(len(V)), zb, f, b, n, n, 0); L.append((d, M, zb))
    _zmaps[fam] = (L, c, r); return _zmaps[fam]


def light(fam, P, N, n=900, K=110):
    """Soft daylight at the places P with normals N: many directions with real shadows, brighter from above and from the front."""
    L, c, r = zmaps(fam, n, K); out = np.zeros(len(P), np.float64); tot = 0; P = P.astype(np.float64); N = N.astype(np.float64)
    for d, M, zb in L:
        w = 0.35 + 0.75 * max(0, d[2]) + 0.9 * abs(d[1]); _lit(P, N, zb, M, c, d, r, n, w, out); tot += w * 0.25
    return (out / tot).astype(np.float32)




def views(fam, names=None, W=2048, without=()):
    """without: names of parts that are not there, and of letters that are pieces of their caps' meshes, for a shell that leaves a printed sign out. Its views stand in a folder of their own."""
    os.makedirs(f"{KIT}/{fam}", exist_ok=True); lo, hi = box(fam); ps = [p for p in parts(fam) if p[0] not in without]
    left = [NAMES.index(n) for n in without if n in NAMES]
    if left: ps = [(n, Mesh(*(a[~np.isin(region_of(fam, n, m), left)] for a in (m.v, m.uv, m.vn, m.vi))), k) for n, m, k in ps]
    for name in (names or VIEWS):
        yaw, pitch = VIEWS[name]; M = rot(yaw, pitch); allv = np.concatenate([m.v.reshape(-1, 3) for _, m, k in ps]) @ M.T
        if name in ("front", "back"):
            s = W / (hi[0] - lo[0]); a0, a1 = allv.min(0), allv.max(0); e0, e1 = (np.array([lo[0], lo[2]]), np.array([hi[0], hi[2]])) if name == "front" else (np.array([-hi[0], lo[2]]), np.array([-lo[0], hi[2]]))
            H = int(round((hi[2] - lo[2]) * s)); m0 = int(np.ceil(max(0, (e0[0] - a0[0]) * s, (a1[0] - e1[0]) * s))) + 24; mt = int(np.ceil(max(0, (a1[2] - e1[1]) * s))) + 24; mb = int(np.ceil(max(0, (e0[1] - a0[2]) * s))) + 24
            ox, oz = e0[0] * s - m0, e1[1] * s + mt; w, h = W + 2 * m0, H + mt + mb; crop = (m0, mt, m0 + W, mt + H)
        else:
            s = W / (allv[:, 0].max() - allv[:, 0].min()); ox, oz = allv[:, 0].min() * s - 24, allv[:, 2].max() * s + 24; w, h = W + 48, int((allv[:, 2].max() - allv[:, 2].min()) * s) + 48; crop = (0, 0, w, h)
        buf = {}
        for layer, kinds in (("body", ("body", "stick", "plain")), ("decal", ("decal",)), ("trans", ("trans",))):
            L = [(i, n, m, k) for i, (n, m, k) in enumerate(ps) if k in kinds]
            if not L: continue
            v = np.concatenate([m.v for _, _, m, _ in L]).astype(np.float64) @ M.T; z = np.full((h, w), 1e9, np.float32); f = np.full((h, w), -1, np.int32); b = np.zeros((h, w, 2), np.float32)
            raster_z(v[:, :, 0] * s - ox, oz - v[:, :, 2] * s, v[:, :, 1], np.arange(len(v)), z, f, b, w, h, 0)
            if layer == "body": zbody = z
            else: f[z > zbody + 0.12] = -1
            uv = interp(np.concatenate([m.uv for _, _, m, _ in L]), f, b); N = np.concatenate([m.vn for _, _, m, _ in L]); P = interp(np.concatenate([m.v for _, _, m, _ in L]), f, b); nn = interp(N, f, b)
            pid = np.concatenate([np.full(len(m), i, np.int16) for i, _, m, _ in L]); reg = np.concatenate([region_of(fam, n, m) if k in ("body", "stick", "plain") else np.zeros(len(m), np.uint8) for _, n, m, k in L])
            q = f >= 0; nn[q] /= np.maximum(np.linalg.norm(nn[q], axis=1, keepdims=True), 1e-6); eye = np.array([0, -1.0, 0]) @ M; back = (nn[q] @ eye) < 0; t = nn[q]; t[back] *= -1; nn[q] = t
            sh = np.zeros((h, w), np.float32); sh[q] = light(fam, P[q], nn[q]); sh = cv2.bilateralFilter(sh, 5, 0.05, 2.0); hv = np.array([-0.28, -1.0, 0.62]); hv /= np.linalg.norm(hv); ne = nn @ M.T
            sp = np.clip((ne @ hv), 0, 1) ** 26
            if FAMILIES[fam].get("part_colors"):                            # no atlas: a color per part, and the body in a picture of its two halves
                if layer == "trans": uv = np.stack([(np.maximum(np.concatenate([np.full(len(m), i, np.int16) for i, _, m, _ in L])[np.maximum(f, 0)], 0) + 0.5) / len(ps), np.full(f.shape, 0.5)], 2)
                else:
                    c = np.clip((P[:, :, 0] - lo[0]) / (hi[0] - lo[0]), 0.0005, 0.9995) / 2; bk = np.concatenate([to_the_back(m) for _, _, m, _ in L])[np.maximum(f, 0)]; uv = np.stack([np.where(bk, 1 - c, c), np.clip((hi[2] - P[:, :, 2]) / (hi[2] - lo[2]), 0.0005, 0.9995)], 2)
            buf[layer] = dict(uv=(np.clip(uv, 0, 0.99999) * 65535).astype(np.uint16), part=np.where(q, pid[np.maximum(f, 0)], -1).astype(np.int16), reg=np.where(q, reg[np.maximum(f, 0)], 0).astype(np.uint8), shade=sh.astype(np.float16), spec=sp.astype(np.float16))
        d = view_folder(fam, name, without); os.makedirs(d, exist_ok=True)
        for layer, B in buf.items():
            for k, v in B.items(): np.save(f"{d}/{layer}-{k}.npy", v)
        json.dump(dict(crop=[int(c) for c in crop], scale=float(s), size=[w, h], parts=[[n, k] for n, _, k in ps], layers=list(buf)), open(f"{d}/view.json", "w"))
        if name in ("front", "back") and not without: outline(fam, name, buf, crop, ps)
    if not without: places(fam)


def outline(fam, name, buf, crop, ps):
    p = buf["body"]["part"]; i = [n for n, _, _ in ps].index("MainBody"); full = (p >= 0)
    lo, hi = box(fam); sgn = 1 if name == "front" else -1; m = ps[i][1]; W, H = crop[2] - crop[0], crop[3] - crop[1]; s = W / (hi[0] - lo[0])
    x = (m.v[:, :, 0] - lo[0]) * s if sgn > 0 else (hi[0] - m.v[:, :, 0]) * s; z = np.full((H, W), 1e9, np.float32); f = np.full((H, W), -1, np.int32); b = np.zeros((H, W, 2), np.float32)
    raster_z(x.astype(np.float64), ((hi[2] - m.v[:, :, 2]) * s).astype(np.float64), m.v[:, :, 1].astype(np.float64) * sgn, np.arange(len(m)), z, f, b, W, H, 0)
    Image.fromarray(((f >= 0) * 255).astype(np.uint8)).save(f"{KIT}/{fam}/outline-{name}.png"); Image.fromarray((full * 255).astype(np.uint8)).save(f"{KIT}/{fam}/full-{name}.png")


LABEL = {"B1": "A", "B2": "B", "B3": "X", "B4": "Y", "Back": "Back", "Start": "Start", "Special": "Guide", "L1": "LB", "R1": "RB", "Shoulder-Left-Trigger": "LT", "Shoulder-Right-Trigger": "RT",
         "Joystick-Left-Ring": "LeftStickCap", "Joystick-Right-Ring": "RightStickCap", "LeftStickClick": "LeftStick", "RightStickClick": "RightStick"}


def places(fam):
    lo, hi = box(fam); s = 2048 / (hi[0] - lo[0]); out = dict(family=fam, box=dict(xmin=lo[0], xmax=hi[0], ymin=lo[1], ymax=hi[1], zmin=lo[2], zmax=hi[2]), pixels_per_mm=s, width=2048, height=int(round((hi[2] - lo[2]) * s)), front={}, back={})
    for n, m, k in parts(fam):
        if n in ("MainBody",) or k in ("decal",): continue
        v = m.v.reshape(-1, 3); a, b = v.min(0), v.max(0); c = (a + b) / 2; name = LABEL.get(n, n)
        for side, x in (("front", (c[0] - lo[0]) * s), ("back", (hi[0] - c[0]) * s)):
            out[side][name] = dict(x=round(float(x), 1), y=round(float((hi[2] - c[2]) * s), 1), w=round(float((b[0] - a[0]) * s), 1), h=round(float((b[2] - a[2]) * s), 1), part=n)
    json.dump(out, open(f"{KIT}/{fam}/places.json", "w"), indent=1)


if __name__ == "__main__":
    fam = sys.argv[1]; what = sys.argv[2:] or ["regions", "views"]; t = time.time()
    if FAMILIES[fam].get("part_colors"): what = [w for w in what if w == "views"] or ["views"]
    if "regions" in what: regions(fam); decals(fam); clear(fam); print("  regions", round(time.time() - t, 1), "s")
    if "decals" in what: decals(fam)
    if "views" in what: views(fam); print("  views", round(time.time() - t, 1), "s")
