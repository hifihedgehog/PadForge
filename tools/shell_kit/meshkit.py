"""Meshes, families and rasterizers shared by the shell kit.

Model space is PadForge's own: millimeters, x to the right, z up, the front looks to -y.
"""
import os, sys, json, hashlib, tempfile
import numpy as np
import numba as nb
from PIL import Image
Image.MAX_IMAGE_PIXELS = None

HERE = os.path.dirname(os.path.abspath(__file__)).replace("\\", "/")
WHERE = json.load(open(HERE + "/where.json")) if os.path.exists(HERE + "/where.json") else {}         # another checkout's models, another place for what is made
MODELS = (os.environ.get("PF_MODELS") or WHERE.get("models") or os.path.abspath(HERE + "/../../PadForge.App/3DModels")).replace("\\", "/")
MAPS = (os.environ.get("PF_MAPS") or WHERE.get("maps") or MODELS).replace("\\", "/")                                            # FAMILY/Shell with the finished maps
KIT = (os.environ.get("PF_KIT") or WHERE.get("kit") or os.path.join(tempfile.gettempdir(), "padforge-shell-kit")).replace("\\", "/")
CACHE = KIT + "/cache"
os.makedirs(CACHE, exist_ok=True)


def view_folder(fam, view, without=()):
    """Where one view of a family is kept. The names of the parts that are not there follow, or a short sign for them when they are too long for a folder's name."""
    left = "".join("-no" + n for n in sorted(without)); return f"{CACHE}/view-{fam}-{view}" + (left if len(left) <= 100 else "-no-" + hashlib.sha1(left.encode()).hexdigest()[:12])


REGIONS = ["none", "shell", "back", "middle", "buttons", "dpad", "sticks", "bumpers", "triggers",
           "touchpad", "small", "guide", "grips", "rings"]
R = {n: i for i, n in enumerate(REGIONS)}


# ---------------------------------------------------------------- meshes
class Mesh:
    """Triangles with their own corners: v (n,3,3) positions, uv (n,3,2) with v down (0 at the picture's top), vn (n,3,3)."""
    def __init__(self, v, uv, vn, vi):
        self.v, self.uv, self.vn, self.vi = v, uv, vn, vi

    def __len__(self):
        return len(self.v)


def keep(path, **arrays):
    """Writes a cache file whole. Another run that reads the old one just now keeps it, and the next run writes it."""
    own = f"{path}.{os.getpid()}.npz"; np.savez(own, **arrays)
    try: os.replace(own, path)
    except OSError: os.remove(own)


def load_obj(path):
    st = os.stat(path)
    key = hashlib.md5(f"{path}|{st.st_size}|{int(st.st_mtime)}|3".encode()).hexdigest()[:16]
    c = f"{CACHE}/{key}.npz"
    if os.path.exists(c):
        z = np.load(c)
        return Mesh(z["v"], z["uv"], z["vn"], z["vi"])
    vs, ts, ns, tri = [], [], [], []
    with open(path, encoding="utf-8", errors="replace") as f:
        for line in f:
            if line.startswith("v "):
                vs.append(line[2:])
            elif line.startswith("vt "):
                ts.append(" ".join(line[3:].split()[:2]))
            elif line.startswith("vn "):
                ns.append(line[3:])
            elif line.startswith("f "):
                c_ = []
                for q in line[2:].split():
                    a = (q.split("/") + ["", ""])[:3]
                    c_.append((int(a[0]) - 1, int(a[1]) - 1 if a[1] else -1, int(a[2]) - 1 if a[2] else -1))
                for i in range(1, len(c_) - 1):
                    tri.append((c_[0], c_[i], c_[i + 1]))
    V = np.array(" ".join(vs).split(), np.float64).reshape(len(vs), -1)[:, :3]
    T = np.array(" ".join(ts).split(), np.float64).reshape(-1, 2) if ts else np.zeros((1, 2))
    N = np.array(" ".join(ns).split(), np.float64).reshape(-1, 3) if ns else None
    F = np.array(tri, np.int64).reshape(-1, 3, 3)
    v = V[F[:, :, 0]]
    uv = T[np.maximum(F[:, :, 1], 0)].copy()
    uv[:, :, 1] = 1.0 - uv[:, :, 1]
    fn = np.cross(v[:, 1] - v[:, 0], v[:, 2] - v[:, 0])
    ln = np.linalg.norm(fn, axis=1, keepdims=True)
    fn = fn / np.maximum(ln, 1e-12)
    if N is not None and (F[:, :, 2] >= 0).all():
        vn = N[F[:, :, 2]]
    else:
        vn = np.repeat(fn[:, None], 3, 1)
    vi = F[:, :, 0]
    v, uv, vn, vi = v.astype(np.float32), uv.astype(np.float32), vn.astype(np.float32), vi.astype(np.int32)
    keep(c, v=v, uv=uv, vn=vn, vi=vi)
    return Mesh(v, uv, vn, vi)


# ---------------------------------------------------------------- rasterizers
@nb.njit(cache=True)
def raster_uv(px, py, face, bary, w, h):
    """Fills `face` (index of the triangle) and `bary` for every texel whose middle lies in a triangle. The first triangle wins."""
    n = px.shape[0]
    for t in range(n):
        x0, x1, x2 = px[t, 0], px[t, 1], px[t, 2]
        y0, y1, y2 = py[t, 0], py[t, 1], py[t, 2]
        d = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
        if abs(d) < 1e-12:
            continue
        xa = max(0, int(np.floor(min(x0, x1, x2) - 0.5)))
        xb = min(w - 1, int(np.ceil(max(x0, x1, x2) - 0.5)))
        ya = max(0, int(np.floor(min(y0, y1, y2) - 0.5)))
        yb = min(h - 1, int(np.ceil(max(y0, y1, y2) - 0.5)))
        for y in range(ya, yb + 1):
            for x in range(xa, xb + 1):
                if face[y, x] >= 0:
                    continue
                cx, cy = x + 0.5, y + 0.5
                a = ((x1 - cx) * (y2 - cy) - (x2 - cx) * (y1 - cy)) / d
                b = ((x2 - cx) * (y0 - cy) - (x0 - cx) * (y2 - cy)) / d
                c = 1.0 - a - b
                if a >= -1e-6 and b >= -1e-6 and c >= -1e-6:
                    face[y, x] = t
                    bary[y, x, 0] = a
                    bary[y, x, 1] = b


@nb.njit(cache=True)
def raster_z(px, py, pz, ids, zbuf, face, bary, w, h, layer):
    """Orthographic drawing with a depth buffer. Smaller pz is nearer."""
    n = px.shape[0]
    for t in range(n):
        x0, x1, x2 = px[t, 0], px[t, 1], px[t, 2]
        y0, y1, y2 = py[t, 0], py[t, 1], py[t, 2]
        d = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
        if abs(d) < 1e-9:
            continue
        xa = max(0, int(np.floor(min(x0, x1, x2) - 0.5)))
        xb = min(w - 1, int(np.ceil(max(x0, x1, x2) - 0.5)))
        ya = max(0, int(np.floor(min(y0, y1, y2) - 0.5)))
        yb = min(h - 1, int(np.ceil(max(y0, y1, y2) - 0.5)))
        for y in range(ya, yb + 1):
            for x in range(xa, xb + 1):
                cx, cy = x + 0.5, y + 0.5
                a = ((x1 - cx) * (y2 - cy) - (x2 - cx) * (y1 - cy)) / d
                b = ((x2 - cx) * (y0 - cy) - (x0 - cx) * (y2 - cy)) / d
                c = 1.0 - a - b
                if a >= -1e-6 and b >= -1e-6 and c >= -1e-6:
                    z = a * pz[t, 0] + b * pz[t, 1] + c * pz[t, 2]
                    if z < zbuf[y, x]:
                        zbuf[y, x] = z
                        face[y, x] = ids[t]
                        bary[y, x, 0] = a
                        bary[y, x, 1] = b


def interp(attr, face, bary):
    """attr (n,3,k) at the drawn pixels -> (h,w,k), zero where nothing is."""
    m = face >= 0
    f = face[m]
    a, b = bary[m][:, 0:1], bary[m][:, 1:2]
    out = np.zeros(face.shape + (attr.shape[2],), np.float32)
    out[m] = attr[f, 0] * a + attr[f, 1] * b + attr[f, 2] * (1 - a - b)
    return out


def components(mesh, tol=1e-3):
    """Label of the connected piece each triangle belongs to (corners that share a place are one)."""
    from scipy.sparse import coo_matrix
    from scipy.sparse.csgraph import connected_components
    p = np.round(mesh.v.reshape(-1, 3) / tol).astype(np.int64)
    _, idx = np.unique(p, axis=0, return_inverse=True)
    idx = idx.reshape(-1, 3)
    n = idx.max() + 1
    i = np.concatenate([idx[:, 0], idx[:, 1]])
    j = np.concatenate([idx[:, 1], idx[:, 2]])
    g = coo_matrix((np.ones(len(i), np.int8), (i, j)), (n, n))
    _, lab = connected_components(g, directed=False)
    return lab[idx[:, 0]]


def charts(mesh, tol=1e-6):
    """Label of the island in the texture layout each triangle belongs to."""
    from scipy.sparse import coo_matrix
    from scipy.sparse.csgraph import connected_components
    k = np.concatenate([np.round(mesh.v.reshape(-1, 3) / 1e-3), np.round(mesh.uv.reshape(-1, 2) / 2e-6)], 1).astype(np.int64)
    _, idx = np.unique(k, axis=0, return_inverse=True)
    idx = idx.reshape(-1, 3)
    n = idx.max() + 1
    i = np.concatenate([idx[:, 0], idx[:, 1]])
    j = np.concatenate([idx[:, 1], idx[:, 2]])
    g = coo_matrix((np.ones(len(i), np.int8), (i, j)), (n, n))
    _, lab = connected_components(g, directed=False)
    return lab[idx[:, 0]]


def area(mesh):
    return np.linalg.norm(np.cross(mesh.v[:, 1] - mesh.v[:, 0], mesh.v[:, 2] - mesh.v[:, 0]), axis=1) / 2


def face_normal(mesh):
    n = np.cross(mesh.v[:, 1] - mesh.v[:, 0], mesh.v[:, 2] - mesh.v[:, 0])
    return n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-12)


def sample(img, uv):
    """The picture's color at (n,2) places of the layout, nearest texel."""
    h, w = img.shape[:2]
    x = np.clip((uv[:, 0] * w).astype(int), 0, w - 1)
    y = np.clip((uv[:, 1] * h).astype(int), 0, h - 1)
    return img[y, x]


def rgb(path):
    return np.asarray(Image.open(path).convert("RGB"))
