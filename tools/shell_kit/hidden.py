"""What shines through the gaps around the caps and does not belong there: the inner wall of a trigger behind the ring of a button.

From each texel rays go out to the side it looks to and to its back, with the triggers at rest and fully pressed. Where fewer than 13 in
100 get out of the controller on either side, nobody sees more of it than a line through a gap. Where such a place of a bumper or a trigger
shows through the front shell, it takes the region and the shading of the floor beside it, and the ring has one color all the way round."""
import time
from families import *
import cv2

HINGE = {"XboxSeries": ((43.9, -3.29, 40.15), 12), "DualSense": ((49.4, 4.99, 41.0), 16), "DualSenseEdge": ((49.4, 5.08, 41.8), 16), "DS4": ((38.061, -0.34, 18.59), 16), "DS3": ((45.991, 7.838, 37.676), 16), "SwitchPro": ((42.8, -2.0, 38.0), 6), "Switch2Pro": ((42.8, 3.91, 42.45), 8)}
HIDDEN, ENOUGH = 0.13, 0.24


@nb.njit(cache=True)
def _build(lo, hi, c, leaf):
    n = len(c); order = np.arange(n); cap = 2 * n + 2; bl = np.empty((cap, 3), np.float32); bh = np.empty((cap, 3), np.float32); kid = np.empty((cap, 2), np.int32); stack = np.empty((128, 3), np.int64); used = 1; top = 1; stack[0] = (0, 0, n)
    while top:
        top -= 1; node, a, b = stack[top]
        for k in range(3):
            bl[node, k] = 1e9; bh[node, k] = -1e9
            for i in range(a, b): bl[node, k] = min(bl[node, k], lo[order[i], k]); bh[node, k] = max(bh[node, k], hi[order[i], k])
        if b - a <= leaf: kid[node, 0] = -a - 1; kid[node, 1] = b; continue
        best = 0; w = -1.0
        for k in range(3):
            l = 1e9; h = -1e9
            for i in range(a, b): l = min(l, c[order[i], k]); h = max(h, c[order[i], k])
            if h - l > w: w = h - l; best = k
        s = order[a:b].copy(); order[a:b] = s[np.argsort(c[s, best])]; m = (a + b) // 2
        kid[node, 0] = used; kid[node, 1] = used + 1; stack[top] = (used, a, m); stack[top + 1] = (used + 1, m, b); top += 2; used += 2
    return order, bl[:used], bh[:used], kid[:used]


@nb.njit(cache=True)
def _blocked(o, d, v, e1, e2, bl, bh, kid, stack):
    iv0 = 1 / d[0] if abs(d[0]) > 1e-9 else 1e9; iv1 = 1 / d[1] if abs(d[1]) > 1e-9 else 1e9; iv2 = 1 / d[2] if abs(d[2]) > 1e-9 else 1e9; top = 1; stack[0] = 0
    while top:
        top -= 1; n = stack[top]
        a = (bl[n, 0] - o[0]) * iv0; b = (bh[n, 0] - o[0]) * iv0; t0 = min(a, b); t1 = max(a, b); a = (bl[n, 1] - o[1]) * iv1; b = (bh[n, 1] - o[1]) * iv1; t0 = max(t0, min(a, b)); t1 = min(t1, max(a, b)); a = (bl[n, 2] - o[2]) * iv2; b = (bh[n, 2] - o[2]) * iv2; t0 = max(t0, min(a, b)); t1 = min(t1, max(a, b))
        if t1 < max(t0, 0.0): continue
        if kid[n, 0] >= 0: stack[top] = kid[n, 0]; stack[top + 1] = kid[n, 1]; top += 2; continue
        for i in range(-kid[n, 0] - 1, kid[n, 1]):
            px = d[1] * e2[i, 2] - d[2] * e2[i, 1]; py = d[2] * e2[i, 0] - d[0] * e2[i, 2]; pz = d[0] * e2[i, 1] - d[1] * e2[i, 0]; det = e1[i, 0] * px + e1[i, 1] * py + e1[i, 2] * pz
            if abs(det) < 1e-12: continue
            f = 1 / det; sx = o[0] - v[i, 0]; sy = o[1] - v[i, 1]; sz = o[2] - v[i, 2]; u = f * (sx * px + sy * py + sz * pz)
            if u < 0 or u > 1: continue
            qx = sy * e1[i, 2] - sz * e1[i, 1]; qy = sz * e1[i, 0] - sx * e1[i, 2]; qz = sx * e1[i, 1] - sy * e1[i, 0]; w = f * (d[0] * qx + d[1] * qy + d[2] * qz)
            if w < 0 or u + w > 1: continue
            if f * (e2[i, 0] * qx + e2[i, 1] * qy + e2[i, 2] * qz) > 0: return True
    return False


@nb.njit(parallel=True, cache=True)
def _open(P, N, H, v, e1, e2, bl, bh, kid, enough, out):
    """Share of the rays that get out, on the better of the two sides"""
    K = len(H)
    for i in nb.prange(len(P)):
        stack = np.empty(96, np.int32); o = np.empty(3, np.float64); d = np.empty(3, np.float64); n = N[i]; best = 0.0
        ax = np.array([1.0, 0, 0]) if abs(n[0]) < 0.7 else np.array([0, 1.0, 0]); t = np.cross(n, ax); t /= (t ** 2).sum() ** 0.5; s = np.cross(n, t); r = (i * 0.61803398875) % 1.0 * 6.283185307; cr = np.cos(r); sr = np.sin(r)
        for side in (1.0, -1.0):
            got = 0
            for k in range(3): o[k] = P[i, k] + side * 0.03 * n[k]
            for q in range(K):
                j = (q * 37) % K; a = H[j, 0] * cr - H[j, 1] * sr; b = H[j, 0] * sr + H[j, 1] * cr
                for k in range(3): d[k] = t[k] * a + s[k] * b + side * n[k] * H[j, 2]
                if not _blocked(o, d, v, e1, e2, bl, bh, kid, stack):
                    got += 1
                    if got >= enough * K: break
            best = max(best, got / K)
            if best >= enough: break
        out[i] = best


def turned(v, fam, name):
    """A trigger fully pressed: it turns on its hinge. The classes give the hinges and the angles"""
    (x, y, z), deg = HINGE[fam]; a = -np.radians(deg); y0, z0 = v[..., 1] - y, v[..., 2] - z
    return np.stack([v[..., 0], y + y0 * np.cos(a) - z0 * np.sin(a), z + y0 * np.sin(a) + z0 * np.cos(a)], -1)


def factor(fam, rays=160, step=2):
    """Share of the rays that get out, per texel of the body's atlas in half its size"""
    L = layout(fam, "body"); n = L["reg"].shape[0]; ps = [(a, m, k) for a, m, k in parts(fam) if k in ("body", "stick")]; order = [a for a, _, k in ps if k == "body"]; trig = lambda a: a.startswith("Shoulder-") and a.endswith("-Trigger")
    q = (np.arange(rays) + 0.5) / rays; g = np.pi * (1 + 5 ** 0.5) * np.arange(rays); H = np.stack([np.sqrt(1 - q * q) * np.cos(g), np.sqrt(1 - q * q) * np.sin(g), q], 1); share = np.zeros((n // step, n // step), np.float32); cover = np.zeros_like(share)
    for last in (False, True):                                                # where parts share a texel, each of them is asked
        face = np.full((n, n), -1, np.int32); bary = np.zeros((n, n, 2), np.float32); mesh = [m for a, m, k in ps if k == "body"]; uv = np.concatenate([m.uv for m in mesh]).astype(np.float64) * n; V = np.concatenate([m.v for m in mesh]).astype(np.float64); own = np.concatenate([np.full(len(m), i) for i, m in enumerate(mesh)]); T = np.arange(len(V))
        if last: T = T[::-1]
        raster_uv(uv[T][:, :, 0], uv[T][:, :, 1], face, bary, n, n); f = face[step // 2::step, step // 2::step]; b = bary[step // 2::step, step // 2::step]; k = (f >= 0); f = T[f[k]]; w = np.stack([b[k][:, 0], b[k][:, 1], 1 - b[k][:, 0] - b[k][:, 1]], 1); P = (V[f] * w[:, :, None]).sum(1)
        N = np.cross(V[f, 1] - V[f, 0], V[f, 2] - V[f, 0]); N /= np.maximum(np.linalg.norm(N, axis=1, keepdims=True), 1e-12); o = np.zeros(len(P), np.float32); tr = np.array([trig(a) for a in order])[own[f]]
        for pressed in (False, True):
            B = np.concatenate([turned(m.v.astype(np.float64), fam, a) if pressed and trig(a) else m.v.astype(np.float64) for a, m, _ in ps]); area = np.linalg.norm(np.cross(B[:, 1] - B[:, 0], B[:, 2] - B[:, 0]), axis=1); B = B[area > 1e-9]
            idx, bl, bh, kid = _build(B.min(1), B.max(1), B.mean(1), 4); B = B[idx]; t = o < ENOUGH; p, m = P[t].copy(), N[t].copy()
            if pressed: s = tr[t]; a = turned(p[s], fam, ""); m[s] = turned(p[s] + m[s], fam, "") - a; p[s] = a
            r = np.zeros(t.sum(), np.float32); _open(p, m, H, B[:, 0], B[:, 1] - B[:, 0], B[:, 2] - B[:, 0], bl, bh, kid, ENOUGH, r); o[t] = np.maximum(o[t], r)
        share[k] = np.maximum(share[k], o); cover[k] = 1
    return share, cover, L


def through(fam, reg, det, W=2048):
    """The finished maps, with the walls that show through a gap in the color of the floor beside them"""
    share, cover, L = factor(fam); g = lambda a: cv2.GaussianBlur(a, (0, 0), 1.0); s = g(share * cover) / np.maximum(g(cover), 1e-3); lo, hi = box(fam); n = reg.shape[0]; m = s.shape[0]; names = list(L["names"]); k = W / (hi[0] - lo[0])
    ps = [(a, q, t) for a, q, t in parts(fam) if t in ("body", "stick")]; V = np.concatenate([q.v for _, q, _ in ps]).astype(np.float64); UV = np.concatenate([q.uv for _, q, _ in ps]); own = np.concatenate([np.full(len(q), names.index(a) if t == "body" else -1) for a, q, t in ps]); H = int((hi[2] - lo[2]) * k)
    z = np.full((H, W), 1e9, np.float32); f = np.full((H, W), -1, np.int32); b = np.zeros((H, W, 2), np.float32); raster_z((V[:, :, 0] - lo[0]) * k, (hi[2] - V[:, :, 2]) * k, V[:, :, 1], np.arange(len(V)), z, f, b, W, H, 0)
    uv = interp(UV, f, b); part = np.where(f >= 0, own[np.maximum(f, 0)], -1); at = lambda a, q: a[np.clip((uv[:, :, 1] * q).astype(int), 0, q - 1), np.clip((uv[:, :, 0] * q).astype(int), 0, q - 1)]; o = at(s, m); r = at(reg, n); shade = at(det, n); body = np.isin(part, [i for i, a in enumerate(names) if a.startswith("MainBody") or a == "FrontCover"])
    inside = cv2.morphologyEx((body & (o > 0.2)).astype(np.uint8), cv2.MORPH_CLOSE, np.ones((61, 61), np.uint8)) > 0; low = inside & (o < HIDDEN) & (part >= 0); odd = low & np.isin(r, (7, 8)); full = cv2.resize(s, (n, n), interpolation=cv2.INTER_LINEAR); reg, det = reg.copy(), det.copy()
    count, lab = cv2.connectedComponents(cv2.dilate(odd.astype(np.uint8), np.ones((5, 5), np.uint8)))
    for c in range(1, count):
        q = odd & (lab == c)
        if q.sum() < 40: continue
        y, x = np.nonzero(q); floor = (cv2.dilate(q.astype(np.uint8), np.ones((25, 25), np.uint8)) > 0) & low & body & ~odd & (r > 0)
        if floor.sum() < 30: continue
        to = int(np.bincount(r[floor]).argmax()); tone = float(np.median(shade[floor & (r == to)])); a0, a1, b0, b1 = x.min() / k + lo[0] - 8, x.max() / k + lo[0] + 8, hi[2] - y.max() / k - 8, hi[2] - y.min() / k + 8; X, Z = L["pos"][:, :, 0], L["pos"][:, :, 2]
        t = np.isin(L["part"], np.unique(part[q])) & np.isin(L["reg"], (7, 8)) & (full < HIDDEN) & (X > a0) & (X < a1) & (Z > b0) & (Z < b1); reg[t] = to; det[t] = tone
        print("  through a gap:", names[int(np.bincount(part[q]).argmax())], int(q.sum()), "pixels near", round(float(x.mean() / k + lo[0]), 1), round(float(hi[2] - y.mean() / k), 1), "->", NAMES[to], "shade", round(tone), int(t.sum()), "texels")
    return reg, det


if __name__ == "__main__":
    import sys
    for fam in sys.argv[1:]:
        t = time.time(); share, cover, L = factor(fam); np.savez(f"{CACHE}/open-{fam}.npz", share=share, cover=cover); print(fam, round(time.time() - t, 1), "s", {round(x, 2): round(float(((share < x) & (cover > 0)).sum() / cover.sum()), 3) for x in (0.01, 0.02, 0.04, 0.06, 0.12)})
