"""Put the letters, the words and the real small buttons on the white Xbox 360 controller.

Usage:
    pip install numpy shapely fonttools
    python tools/xbox_360_signs.py FORMER

FORMER is a folder with the former meshes of PadForge.App/3DModels/XBOX360.
The new ones go into the repository. The same former files give the same
new ones, byte for byte.

Shapes, places and sizes were measured in photos of the real controller,
laid over the model, and the letters were traced in one of them.

The caps. A, B, X and Y are bold blocks that stand on the floor of a clear
cap. The model had thin letters in the color of their own floor, and its
caps were half a millimeter too narrow. B1 to B4 are the floors now, the
letters are parts of their own, and B1Button to B4Button are the caps, fine
enough to take a highlight.

The two small buttons. BACK and START stand level with the middle of the
ring, 1.3 mm lower than the model had them, and they are nearly round. The
shell's two holes and the step around them move with them. Each has a
sunken triangle, whose walls are a part of their own.

The shell. BACK, START and the numbers 1 to 4 are sunk into the real shell.
Here they are flat shapes a tenth of a millimeter above it, in the tone
that a sunken letter shows. The low step that joins the two small buttons
with the ring is in the model already and too low to be seen, so a strip of
the same tone runs along it. The slit between the front shell and the top
edge was open, and the stems of the buttons showed through it. A band
inside the shell closes it.

The ring around the Xbox button is black and 1.4 mm wide, and its quarter
from 9 to 12 is lit, as it is for the first player. A dark line fills the
gap around each button and the directional pad, since this view casts no
shadows.

The sticks. The cap is one piece of rubber. The hollow in it ended in a
sharp edge and showed as a darker disc, so the light in it runs out level
now. No corner moves there.
"""
import os
import sys

import numpy as np
import shapely
from shapely.geometry import Polygon

import steam_controller_2026_signs as signs

OUT = os.path.join(signs.PROJ_ROOT, "PadForge.App", "3DModels", "XBOX360")
FONT = os.path.join(os.environ.get("WINDIR", "C:/Windows"), "Fonts", "seguibl.ttf")      # the nearest to the molded letters

CREDIT = "Made by tools/xbox_360_signs.py"
LIFT = 0.08                 # how far a flat sign stands above its part, in mm
STEM = -5.33                # how deep the buttons reach into the shell, as before
FRONT = np.array([0.0, -1.0, 0.0])

# The ring: its middle, and how far the black band reaches.
RING = (0.0, 20.11)
BAND = (7.18, 8.60)

# BACK and START: the middle, half the hole and half the button, in the
# former model and on the real controller. The left one is the mirror image.
WAS = (15.885, 21.435, 4.30, 3.00, 3.975, 2.665)
IS = (15.31, 20.11, 3.83, 3.28, 3.725, 3.175)

# The clear caps: their radius, how high a letter is, and the letters in a
# box one high, traced in the photo.
CAP, TALL = 5.10, 5.75
LETTERS = {
    "1": ([(-0.173, 0.5), (0.173, 0.5), (0.464, -0.5), (0.185, -0.5), (0.133, -0.26), (-0.133, -0.26),
           (-0.185, -0.5), (-0.464, -0.5)],
          [(-0.02, 0.25), (0.02, 0.25), (0.085, -0.027), (-0.085, -0.027)]),
    "2": ([(-0.41, 0.5), (0.09, 0.5), (0.22, 0.475), (0.31, 0.42), (0.362, 0.33), (0.365, 0.23), (0.33, 0.12),
           (0.24, 0.04), (0.21, 0.022), (0.3, 0.005), (0.38, -0.07), (0.414, -0.17), (0.4, -0.31), (0.335, -0.42),
           (0.23, -0.48), (0.12, -0.5), (-0.41, -0.5)],
          [(-0.12, 0.26), (0.04, 0.26), (0.075, 0.235), (0.08, 0.19), (0.065, 0.15), (0.03, 0.13), (-0.12, 0.13)],
          [(-0.12, -0.1), (0.06, -0.1), (0.1, -0.135), (0.105, -0.185), (0.09, -0.235), (0.05, -0.26),
           (-0.12, -0.26)]),
    "3": ([(-0.43, 0.5), (-0.145, 0.5), (0, 0.205), (0.145, 0.5), (0.43, 0.5), (0.187, 0.01), (0.452, -0.5),
           (0.165, -0.5), (0, -0.17), (-0.165, -0.5), (-0.452, -0.5), (-0.187, 0.01)],),
    "4": ([(-0.4, 0.5), (-0.135, 0.5), (0, 0.15), (0.135, 0.5), (0.4, 0.5), (0.13, -0.12), (0.13, -0.5),
           (-0.13, -0.5), (-0.13, -0.12)],),
}

# The directional pad: its middle, and the gap between it and the shell.
PAD = (-21.993, -3.559)
OPEN = (11.50, 12.13)

# The sticks: the middle of the left cap and of the right one, and how far
# the hollow in the cap reaches.
STICKS = (("Left", -42.1985, 21.4355), ("Right", 21.045, -3.5588))
HOLLOW = 7.95

# The words: the middle of each word's arc, its radius up to the middle of
# the letters, and how far each letter is turned to the left. Then the
# numbers around the ring. All capitals are 1.7 mm high.
HIGH = 1.7
ARC = (15.85, 19.9, 6.9)
WORDS = (("BACK", -1, (48.9, 34.8, 21.2, 7.5)), ("START", 1, (-5.9, -17.8, -29.6, -42.6, -55.1)))
NUMBERS = (("1", -7.6, 28.73), ("2", 7.6, 28.73), ("3", -7.6, 11.47), ("4", 7.6, 11.47))


# ----------------------------------------------------------------------
#  Surfaces
# ----------------------------------------------------------------------

class Mesh:
    """Triangle corners with their normals, collected piece by piece."""

    def __init__(self):
        self.points, self.normals = [], []

    def add(self, points, normals):
        """Triangles, each turned so that its front is where its normals point."""
        for p, n in zip(np.asarray(points, float), np.asarray(normals, float)):
            p, n = signs.wound(p, n)
            if np.linalg.norm(np.cross(p[1] - p[0], p[2] - p[0])) > 1e-5:
                self.points.append(p)
                self.normals.append(n)

    def sheet(self, point, along, around):
        """A surface point(s, t) over a grid. Its normals come from the
        surface itself and look away from the model's middle."""
        e = 1e-4
        grid, facing = [], []
        for s in along:
            row, look = [], []
            for t in around:
                u = point(s + e, t) - point(s - e, t)
                w = point(s, t + e) - point(s, t - e)
                row.append(point(s, t))
                look.append(np.cross(w, u))
            grid.append(row)
            facing.append(look)
        g, f = np.array(grid), np.array(facing)
        f /= np.maximum(np.linalg.norm(f, axis=2, keepdims=True), 1e-15)
        for i in range(len(along) - 1):
            for j in range(len(around) - 1):
                q = [(i, j), (i + 1, j), (i + 1, j + 1), (i, j + 1)]
                for a, b, c in ((0, 1, 2), (0, 2, 3)):
                    k = [q[a], q[b], q[c]]
                    self.add([[g[x] for x in k]], [[f[x] for x in k]])

    def save(self, name, what):
        count = signs.save(name, np.array(self.points), np.array(self.normals), [name, what, CREDIT], OUT)
        print(f"  {name:22s} {count:5,} tris  {what}")


def turns(sides, first=0.0, last=360.0):
    return np.radians(np.linspace(first, last, sides + 1))


def oval(half_x, half_z, share, t):
    """A point of an oval around the middle, and how far out it lies."""
    return half_x * share * np.cos(t), half_z * share * np.sin(t)


class Front:
    """The front of a part: how far it reaches toward the viewer at a place
    (x, z), and which way it faces there."""

    def __init__(self, points, normals):
        fn = np.cross(points[:, 1] - points[:, 0], points[:, 2] - points[:, 0])
        on = fn[:, 1] * np.sign(np.einsum("ij,ij->i", fn, normals.mean(1))) < -0.4 * np.linalg.norm(fn, axis=1)
        self.p, self.n = points[on], normals[on]
        a, b, c = self.p[:, 0], self.p[:, 1], self.p[:, 2]
        self.d = (b[:, 2] - c[:, 2]) * (a[:, 0] - c[:, 0]) + (c[:, 0] - b[:, 0]) * (a[:, 2] - c[:, 2])
        keep = np.abs(self.d) > 1e-9
        self.p, self.n, self.d = self.p[keep], self.n[keep], self.d[keep]

    def at(self, x, z):
        a, b, c = self.p[:, 0], self.p[:, 1], self.p[:, 2]
        u = ((b[:, 2] - c[:, 2]) * (x - c[:, 0]) + (c[:, 0] - b[:, 0]) * (z - c[:, 2])) / self.d
        w = ((c[:, 2] - a[:, 2]) * (x - c[:, 0]) + (a[:, 0] - c[:, 0]) * (z - c[:, 2])) / self.d
        on = np.nonzero((u > -1e-6) & (w > -1e-6) & (u + w < 1 + 1e-6))[0]
        if not len(on):
            return None
        y = u[on] * a[on, 1] + w[on] * b[on, 1] + (1 - u[on] - w[on]) * c[on, 1]
        k = on[y.argmin()]
        n = u[k] * self.n[k, 0] + w[k] * self.n[k, 1] + (1 - u[k] - w[k]) * self.n[k, 2]
        return np.array([x, y.min(), z]), n / np.linalg.norm(n)


# ----------------------------------------------------------------------
#  The shell
# ----------------------------------------------------------------------

def soft(t):
    t = np.clip(t, 0, 1)
    return t * t * (3 - 2 * t)


def settled(v):
    """The shell's corners with the two small holes, and the step around
    them, where they are in reality. What lies farther out stays, and so
    does the ring's own edge."""
    x0, z0, a0, b0, *_ = WAS
    x1, z1, a1, b1, *_ = IS
    v = v.copy()
    p = v[:, [0, 2]].copy()
    ring = np.hypot(p[:, 0], p[:, 1] - 20.1)
    for side in (-1, 1):
        q = p - [side * x0, z0]
        x, z = np.abs(q[:, 0]), np.abs(q[:, 1])
        # Two half circles with straight lines between them become an oval.
        l = a0 - b0
        r = np.maximum(x * x + z * z, 1e-12)
        t = np.where(x * b0 <= z * l, b0 / np.maximum(z, 1e-9),
                     (l * x + np.sqrt(np.maximum(l * l * x * x - r * (l * l - b0 * b0), 0))) / r)
        g = np.arctan2(q[:, 1] / b0, q[:, 0] / a0)
        far, new = 1 / t, np.stack([a1 * np.cos(g), b1 * np.sin(g)], 1) / t[:, None]
        w = (1 - soft((far - 1.08) / 1.3)) * soft((ring - 9.2) / 1.9) * (v[:, 1] < -5)
        v[:, [0, 2]] += (new + [side * x1, z1] - p) * w[:, None]
    return v


def patched(faces, places, looks, moved):
    """Lay the flat patches of the shell again where the move of the corners
    turned a triangle over: the triangle and as many flat neighbors as it
    takes become one outline, and that is cut into triangles anew, over the
    same corners and with as many triangles. Faces are three numbers of
    place, texture and normal each. Returns which faces changed."""
    def up(p, q, r):
        """Twice the area that three places cover, seen from the front."""
        p, q, r = (places[k[0] - 1] for k in (p, q, r))
        return (q[0] - p[0]) * (r[2] - p[2]) - (q[2] - p[2]) * (r[0] - p[0])

    def flat(face):
        return all(looks[k[2] - 1][1] < -0.99 for k in face) and np.ptp([places[k[0] - 1][1] for k in face]) < 0.05

    side = {}
    for i, face in enumerate(faces):
        for j in range(3):
            side[face[j][0], face[(j + 1) % 3][0]] = i
    changed = {}
    for first in sorted(moved):
        if first in changed or not flat(faces[first]) or up(*faces[first]) > 1e-3:
            continue
        patch = {first}
        while True:
            corner = {k[0]: k for i in patch for k in faces[i]}
            edges = {(faces[i][j][0], faces[i][(j + 1) % 3][0]) for i in patch for j in range(3)}
            follows = {p: q for p, q in edges if (q, p) not in edges}
            line = [min(follows)]
            while follows[line[-1]] != line[0] and len(line) <= len(follows):
                line.append(follows[line[-1]])
            cut = []
            while len(line) > 2 and len(follows) == len(patch) + 2:
                # The ear with the widest smallest angle goes first.
                best = (0.0, None)
                for j in range(len(line)):
                    p, q, r = (corner[line[(j + o) % len(line)]] for o in (-1, 0, 1))
                    if up(p, q, r) < 1e-3 or any(min(up(p, q, o), up(q, r, o), up(r, p, o)) > -1e-6 for o in
                                                 (corner[k] for k in line if k not in (p[0], q[0], r[0]))):
                        continue
                    longest = max(np.sum((places[m[0] - 1] - places[n[0] - 1]) ** 2) for m, n in ((p, q), (q, r), (r, p)))
                    best = max(best, (up(p, q, r) / longest, j))
                if best[1] is None:
                    break
                j = best[1]
                cut.append(tuple(corner[line[(j + o) % len(line)]] for o in (-1, 0, 1)))
                del line[j]
            if len(cut) == len(patch):
                changed.update(zip(sorted(patch), cut))
                break
            more = {side.get((faces[i][(j + 1) % 3][0], faces[i][j][0])) for i in patch for j in range(3)}
            more = {i for i in more if i is not None and i not in patch and i not in changed and flat(faces[i])}
            if not more:
                raise SystemExit(f"triangle {first} of the shell stays turned over")
            patch |= more
    return changed


def seam(former, points):
    """The open slit between the front shell and the top edge, where it
    meets the bumpers too: for places from left to right the depth of both
    lips and the height of the front one, as rows (x, y, y, z)."""
    parts = np.concatenate([points] + [signs.load(name, former)[0] for name in
                                       ("L1.obj", "R1.obj", "LeftShoulderBottom.obj", "RightShoulderBottom.obj")])
    depth, rows = np.arange(-13, -5, 0.05), []
    for x in np.linspace(-53.8, 53.8, 41) + 0.003:
        side = parts[:, :, 0] - x
        cut = (side.min(1) < 0) & (side.max(1) > 0)
        lines = np.array([[t[i, 1:] + w[i] / (w[i] - w[j]) * (t[j, 1:] - t[i, 1:]) for i, j in ((0, 1), (1, 2), (2, 0)) if (w[i] < 0) != (w[j] < 0)]
                          for t, w in zip(parts[cut], side[cut])])
        a, b = lines[:, 0], lines[:, 1]

        def top(y):
            on = (np.minimum(a[:, 0], b[:, 0]) <= y) & (np.maximum(a[:, 0], b[:, 0]) > y)
            return (a[on, 1] + (y - a[on, 0]) / (b[on, 0] - a[on, 0]) * (b[on, 1] - a[on, 1])).max()

        z = np.array([top(y) for y in depth])
        open_ = [i for i in range(20, len(z) - 20) if z[i] < min(z[i - 20:i].max(), z[i + 1:i + 21].max()) - 0.6]
        if open_:
            rows.append((x, depth[open_[0]] - 0.05, depth[open_[-1]] + 0.05, top(depth[open_[0]] - 0.15)))
    if len(rows) != 41 or np.ptp([q[2] - q[1] for q in rows]) > 0.2:
        raise SystemExit(f"the slit below the top edge has another shape ({len(rows)} places)")
    return np.array(rows)


def shell(former):
    """Write the shell with its moved corners and a band that closes the slit
    below the top edge. Every line of the file that names none of the
    corners stays as it is. Returns its triangles."""
    with open(os.path.join(former, "MainBody.obj"), "rb") as fh:
        lines = fh.read().split(b"\n")

    def rows(kind):
        return [i for i, line in enumerate(lines) if line.startswith(kind)]

    def numbers(at):
        return np.array([[float(x) for x in lines[i].split()[1:4]] for i in at])

    at, faces_at = rows(b"v "), rows(b"f ")
    was, looks = numbers(at), numbers(rows(b"vn "))
    looks /= np.linalg.norm(looks, axis=1, keepdims=True)
    now = np.round(settled(was), 4)
    moved = np.nonzero(np.abs(now - was).max(1) > 2e-4)[0]
    faces = [tuple(tuple(int(k) for k in c.split(b"/")) for c in lines[i].split()[1:]) for i in faces_at]
    places = set(moved)
    changed = patched(faces, now, looks, [i for i, f in enumerate(faces) if any(k[0] - 1 in places for k in f)])

    def put(i, text):
        lines[i] = text + (b"\r" if lines[i].endswith(b"\r") else b"")

    for i in moved:
        put(at[i], b"v %.4f %.4f %.4f" % tuple(now[i]))
    for i, face in changed.items():
        put(faces_at[i], b"f " + b" ".join(b"%d/%d/%d" % k for k in face))

    # The band lies 1.2 mm below the lips and runs 0.2 mm into both walls. It
    # faces up, but its directions lean to the front, which shows it a little
    # darker than the shell.
    slit = seam(former, now[np.array([[k[0] - 1 for k in f] for f in faces])])
    first, look = len(now) + 1, len(looks) + 1
    lines += [b"v %.4f %.4f %.4f" % (x, y, z - 1.2) for x, a, b, z in slit for y in (a - 0.2, b + 0.2)]
    lines += [b"vn 0.0000 -0.9500 0.3122"]
    for i in range(first, first + 2 * len(slit) - 2, 2):
        lines += [b"f " + b" ".join(b"%d/1/%d" % (k, look) for k in t) for t in ((i, i + 2, i + 3), (i, i + 3, i + 1))]
    with open(os.path.join(OUT, "MainBody.obj"), "wb") as fh:
        fh.write(b"\n".join(lines) + b"\n")
    print(f"  {'MainBody.obj':22s} {len(moved):5,} corners moved, {len(changed)} triangles laid again, {2 * len(slit) - 2} new ones")
    points, normals, _ = signs.load("MainBody.obj", OUT)
    return points, normals


def step(points):
    """The upper edge of the low step around the ring and the two small
    buttons, as closed lines of places (x, z)."""
    fn = np.cross(points[:, 1] - points[:, 0], points[:, 2] - points[:, 0])
    fn /= np.maximum(np.linalg.norm(fn, axis=1, keepdims=True), 1e-12)
    high, c = np.ptp(points[:, :, 1], axis=1), points.mean(1)
    wall = (np.abs(fn[:, 1]) < 0.35) & (high > 0.15) & (high < 0.26) & (np.abs(c[:, 0]) < 22) \
        & (c[:, 2] > 9) & (c[:, 2] < 31) & (np.hypot(c[:, 0], c[:, 2] - RING[1]) > 9)
    beside = {}
    for t in points[wall]:
        for a, b, o in ((0, 1, 2), (1, 2, 0), (2, 0, 1)):
            if max(t[a][1], t[b][1]) < t[o][1] - 0.1 and np.hypot(*(t[a] - t[b])[[0, 2]]) > 1e-3:
                p, q = tuple(np.round(t[a], 4)), tuple(np.round(t[b], 4))
                beside.setdefault(p, []).append(q)
                beside.setdefault(q, []).append(p)
    lines = []
    while beside:
        line = [min(beside)]
        while line[-1] in beside:
            ways = [q for q in beside.pop(line[-1]) if q in beside]
            if ways:
                line.append(ways[0])
        lines.append(np.array(line)[:, [0, 2]])
    if len(lines) != 1:
        raise SystemExit(f"{len(lines)} steps found around the ring, not one")
    return lines[0]


def glyph(font, letter, x, z, turn):
    """One capital or number as a flat shape, the middle of its box at
    (x, z), turned to the left by so many degrees."""
    from fontTools.pens.recordingPen import DecomposingRecordingPen
    glyphs = font.getGlyphSet()

    def outline(ch):
        pen = DecomposingRecordingPen(glyphs)
        glyphs[font.getBestCmap()[ord(ch)]].draw(pen)
        loops = []
        for how, at in pen.value:
            if how == "moveTo":
                loops.append([at[0]])
            elif how == "lineTo":
                loops[-1].append(at[0])
            elif how == "qCurveTo":
                off = list(at[:-1])
                ends = [tuple((np.array(a) + b) / 2) for a, b in zip(off, off[1:])] + [at[-1]]
                for m, e in zip(off, ends):
                    a = np.array(loops[-1][-1], float)
                    for t in (0.25, 0.5, 0.75, 1.0):
                        loops[-1].append(tuple((1 - t) ** 2 * a + 2 * (1 - t) * t * np.array(m) + t * t * np.array(e)))
            elif how not in ("closePath", "endPath"):
                raise SystemExit(f"the font has a line of a new kind: {how}")
        area = Polygon()
        for q in sorted((Polygon(l).buffer(0) for l in loops if len(l) > 2), key=lambda q: -q.area):
            area = area.difference(q) if area.contains(q.representative_point()) else area.union(q)
        return area

    x0, _, x1, _ = outline(letter).bounds
    _, y0, _, y1 = outline("H").bounds
    k, a = HIGH / (y1 - y0), np.radians(turn)
    m = np.array([[np.cos(a), np.sin(a)], [-np.sin(a), np.cos(a)]])
    return shapely.transform(outline(letter), lambda c: ((c - [(x0 + x1) / 2, (y0 + y1) / 2]) * k) @ m + [x, z]).simplify(0.012)


def shell_signs(front, edge):
    """BACK, START, the four numbers and the strip along the step."""
    from fontTools.ttLib import TTFont
    font, mesh = TTFont(FONT), Mesh()
    places = [(ch, side * ARC[0] - ARC[2] * np.sin(np.radians(a)), ARC[1] + ARC[2] * np.cos(np.radians(a)), a)
              for word, side, turned in WORDS for ch, a in zip(word, turned)]
    for ch, x, z, a in places + [(ch, x, z, 0.0) for ch, x, z in NUMBERS]:
        for t in signs.triangles(glyph(font, ch, x, z, a)):
            p, n = zip(*(front.at(*c) for c in t))
            mesh.add([np.array(p) + LIFT * np.array(n)], [n])

    # The strip reaches from just outside the step to its foot, so that it
    # covers the step's wall from every side.
    inside = Polygon(edge)
    ahead = np.roll(edge, -1, 0) - edge
    ahead /= np.linalg.norm(ahead, axis=1, keepdims=True)
    along = ahead + np.roll(ahead, 1, 0)
    along /= np.linalg.norm(along, axis=1, keepdims=True)
    out = np.stack([along[:, 1], -along[:, 0]], 1) * (1 if shapely.is_ccw(inside.exterior) else -1)
    rows = [[front.at(*(c + w * o)) for c, o in zip(edge, out)] for w in (0.06, -0.20)]
    line = np.array([[p + LIFT * n for p, n in row] for row in rows])
    for i in range(len(edge)):
        j = (i + 1) % len(edge)
        for k in (((0, i), (1, i), (1, j)), ((0, i), (1, j), (0, j))):
            p = np.array([line[a] for a in k])
            n = np.cross(p[1] - p[0], p[2] - p[0])
            n = n * -np.sign(n[1]) / np.linalg.norm(n) + FRONT          # half of its slope, which is enough to tell its two sides apart
            mesh.add([p], [np.tile(n / np.linalg.norm(n), (3, 1))])
    mesh.save("ShellSigns.obj", "BACK, START, the numbers and the step around the ring")


# ----------------------------------------------------------------------
#  Buttons
# ----------------------------------------------------------------------

def small_button(name, side, front):
    """BACK or START: a white, nearly round button with a sunken triangle.
    The triangle's walls are a part of their own."""
    x, z, a, b = side * IS[0], IS[1], IS[4], IS[5]
    rise, top, turn = 0.72, 0.80, 0.955           # how much lower the top is at its rim, where the rim begins and where it ends

    def dome(px, pz):
        return -17.74 + rise * ((px - x) ** 2 / a ** 2 + (pz - z) ** 2 / b ** 2)

    def rim(s, t):
        """From the top's edge around the rim to the side."""
        r = top + (turn - top) * np.sin(s)
        u, w = oval(a, b, r, t)
        low = -17.74 + rise * top ** 2
        return np.array([x + u, low + 0.95 * (1 - np.cos(s)) + rise * 2 * top * (turn - top) * np.sin(s) * np.cos(s), z + w])

    around = turns(40)
    mesh = Mesh()
    mesh.sheet(rim, np.radians([0, 25, 50, 75, 90]), around)
    foot = rim(np.pi / 2, 0.0)[1]
    mesh.sheet(lambda s, t: np.array([x + a * turn * np.cos(t), s, z + b * turn * np.sin(t)]), [foot, STEM], around)

    # The triangle points away from the ring. Its corners are a little round.
    corners = Polygon([(x + side * 2.05, z), (x - side * 1.025, z + 1.775), (x - side * 1.025, z - 1.775)])
    sign = corners.buffer(-0.30).buffer(0.30, quad_segs=2)
    floor, deep = sign.buffer(-0.20, quad_segs=2), 0.24

    def level(shape, down):
        for t in signs.triangles(shape):
            p = np.array([[u, dome(u, w) + down, w] for u, w in t])
            n = np.array([[2 * rise * (u - x) / a ** 2, -1, 2 * rise * (w - z) / b ** 2] for u, w in t])
            mesh.add([p], [n / np.linalg.norm(n, axis=1, keepdims=True)])

    ring = Polygon([(x + a * top * np.cos(t), z + b * top * np.sin(t)) for t in around[:-1]])
    middle = Polygon([(x + a * 0.68 * np.cos(t), z + b * 0.68 * np.sin(t)) for t in around[:-1:2]])
    level(ring.difference(middle), 0)
    level(middle.difference(sign), 0)
    level(floor, deep)
    mesh.save(f"{name}.obj", "a white, nearly round button")

    walls = Mesh()
    outer = np.array(shapely.geometry.polygon.orient(sign).exterior.coords)[:-1]
    foot = np.array([floor.exterior.interpolate(floor.exterior.project(shapely.Point(c))).coords[0] for c in outer])
    for i in range(len(outer)):
        j = (i + 1) % len(outer)
        c = [(outer[i], 0.0), (foot[i], deep), (foot[j], deep), (outer[j], 0.0)]
        p = np.array([[u, dome(u, w) + d - 0.01, w] for (u, w), d in c])
        for k in ((0, 1, 2), (0, 2, 3)):
            n = np.cross(p[k[1]] - p[k[0]], p[k[2]] - p[k[0]])
            if np.linalg.norm(n) > 1e-6:
                walls.add([p[list(k)]], [np.tile(n * -np.sign(n[1]) / np.linalg.norm(n), (3, 1))])
    walls.save(f"{name}Icon.obj", f"the walls of the triangle in {name}.obj")


def cap(former, k):
    """One of the four letter buttons: the clear cap, the floor below it
    and the letter that stands on the floor."""
    p, _, _ = signs.load(f"B{k}Button.obj", former)
    p = p.reshape(-1, 3)
    lo, hi = p.min(0), p.max(0)
    x, z = (lo[0] + hi[0]) / 2, (lo[2] + hi[2]) / 2

    # The cap's own top, a shallow bowl that may lean a little, made wider.
    was, r = (hi[0] - lo[0]) / 2, np.hypot(p[:, 0] - x, p[:, 2] - z)
    top = p[(r < 3.9) & (p[:, 1] < -15)]
    u, w = (top[:, 0] - x) * CAP / was, (top[:, 2] - z) * CAP / was
    bowl = np.linalg.lstsq(np.stack([np.ones(len(u)), u, w, u * u + w * w], 1), top[:, 1], rcond=None)[0]

    def height(a, b):
        return bowl @ [1, a, b, a * a + b * b]

    def outside(s, t):
        """From the middle of the top (0) to its edge (1) and around the rim (2)."""
        far = 0.87 * CAP * min(s, 1.0)
        if s > 1:
            far += 0.13 * CAP * np.sin((s - 1) * np.pi / 2)
        a, b = far * np.cos(t), far * np.sin(t)
        return np.array([x + a, height(a, b) + (0.75 * (1 - np.cos((s - 1) * np.pi / 2)) if s > 1 else 0), z + b])

    around = turns(36)
    mesh = Mesh()
    mesh.sheet(outside, [2e-4, 0.25, 0.5, 0.75, 1.0], around)
    mesh.sheet(outside, [1.0 + 2e-4, 1.3, 1.6, 1.9998], around)
    rim = np.array([outside(2.0, t)[1] for t in around])
    mesh.sheet(lambda s, t: np.array([x + CAP * np.cos(t), (1 - s) * np.interp(t, around, rim) + s * STEM, z + CAP * np.sin(t)]),
               [0.0, 1.0], around)
    mesh.save(f"B{k}Button.obj", "a clear cap")

    # The floor and the letter's face follow the cap's top at their depth.
    wide, face, ground = 0.90 * CAP, 0.45, 1.60
    mesh = Mesh()
    mesh.sheet(lambda s, t: np.array([x + s * np.cos(t), height(s * np.cos(t), s * np.sin(t)) + ground, z + s * np.sin(t)]),
               [2e-4, 0.55 * wide, wide], around)
    rim = np.array([height(wide * np.cos(t), wide * np.sin(t)) + ground for t in around])
    mesh.sheet(lambda s, t: np.array([x + wide * np.cos(t), (1 - s) * np.interp(t, around, rim) + s * STEM, z + wide * np.sin(t)]),
               [0.0, 1.0], around)
    mesh.save(f"B{k}.obj", "the floor below a clear cap")

    outer, *holes = [np.array(l) * TALL for l in LETTERS[k]]
    letter = shapely.geometry.polygon.orient(Polygon(outer, holes))
    mesh = Mesh()
    for t in signs.triangles(letter):
        y = [height(*c) + face for c in t]
        n = np.column_stack([bowl[1] + 2 * bowl[3] * t[:, 0], -np.ones(3), bowl[2] + 2 * bowl[3] * t[:, 1]])
        mesh.add([np.column_stack([x + t[:, 0], y, z + t[:, 1]])], [n / np.linalg.norm(n, axis=1, keepdims=True)])
    for line in (letter.exterior, *letter.interiors):
        c = np.array(line.coords)
        for a, b in zip(c[:-1], c[1:]):
            # The letter lies to the left of an edge, so its side looks right.
            n = np.array([b[1] - a[1], 0, a[0] - b[0]]) / np.linalg.norm(b - a)
            q = np.array([[x + v[0], height(*v) + down, z + v[1]] for v, down in ((a, face), (b, face), (b, ground), (a, ground))])
            mesh.add([q[[0, 1, 2]], q[[0, 2, 3]]], np.tile(n, (2, 3, 1)))
    mesh.save(f"B{k}-Symbol.obj", f"the letter {'ABXY'[int(k) - 1]}")
    return x, z


def ring():
    """The black ring and its lit quarter."""
    r0, r1 = BAND

    def band(mesh, rows, around):
        for (a, ya), (b, yb) in zip(rows[:-1], rows[1:]):
            mesh.sheet(lambda s, t: np.array([RING[0] + ((1 - s) * a + s * b) * np.cos(t), (1 - s) * ya + s * yb,
                                              RING[1] + ((1 - s) * a + s * b) * np.sin(t)]), [0.0, 1.0], around)

    mesh = Mesh()
    band(mesh, ((r0, -16.42), (r1 - 0.08, -16.42), (r1, -16.34), (r1, STEM)), turns(72))
    mesh.save("SpecialRing.obj", "the ring around the Xbox button")
    mesh = Mesh()
    band(mesh, ((r0 + 0.02, -16.46), (r1 - 0.07, -16.46)), turns(18, 90.5, 179.5))
    mesh.save("SpecialRingLit.obj", "the lit quarter of the ring")


def sticks(former):
    """Soften the light in the hollow of the two caps, which are one piece of
    rubber. The hollow ended in a sharp edge and showed as a darker disc.
    Now it runs out level at its edge. No corner moves."""
    for side, x, z in STICKS:
        for name in (f"{side}StickClick.obj", f"Joystick-{side}-Ring.obj"):
            with open(os.path.join(former, name), "rb") as fh:
                lines = fh.read().split(b"\n")
            at = [i for i, line in enumerate(lines) if line.startswith(b"vn ")]
            places, looks = (np.array([[float(c) for c in line.split()[1:4]] for line in lines if line.startswith(kind)])
                             for kind in (b"v ", b"vn "))
            size = np.linalg.norm(looks, axis=1)
            corners = {tuple(int(k) for k in c.split(b"/")[::2]) for line in lines if line.startswith(b"f ") for c in line.split()[1:]}
            count = 0
            for p, n in sorted(corners):
                (u, y, w), out = places[p - 1] - [x, 0, z], looks[n - 1] / size[n - 1]
                far = np.hypot(u, w)
                # The four small dots stand above the hollow and keep their light.
                if far > HOLLOW or out[1] > -0.9 or not abs(y - np.interp(far, (0, 4.75, 7.2, 7.9), (-26.84, -27.19, -27.79, -28.0))) < 0.05:
                    continue
                lean = -0.11 * np.sin(np.pi * far / HOLLOW) / max(far, 1e-6)
                new = np.array([u * lean, -1.0, w * lean])
                lines[at[n - 1]] = b"vn %.4f %.4f %.4f" % tuple(new / np.linalg.norm(new)) + (b"\r" if lines[at[n - 1]].endswith(b"\r") else b"")
                count += 1
            with open(os.path.join(OUT, name), "wb") as fh:
                fh.write(b"\n".join(lines))
            print(f"  {name:22s} {count:5,} corners take the light more evenly")


def gaps(front, caps):
    """The dark gap around each button and around the directional pad. A
    cap's lies just below the shell's edge. The hole of a small button has
    too few corners to be round, so its dark line lies on the shell, a tenth
    of a millimeter above it."""
    mesh, around = Mesh(), turns(40)
    places = [(x, z, 0.89 * CAP, 0.89 * CAP, 5.19, 5.19, 0.12) for x, z in caps]
    places += [(side * IS[0], IS[1], 0.90 * IS[4], 0.90 * IS[5], IS[4] + 0.16, IS[5] + 0.16, -LIFT) for side in (-1, 1)]

    def brim(x, z, a, b, t):
        """The shell's height at the hole. Where the shell ends a little
        farther out, its slope there leads back to the hole."""
        for w in (0.02, 0.06, 0.12, 0.25, 0.40):
            hit = front.at(x + (a + w) * np.cos(t), z + (b + w) * np.sin(t))
            if hit and hit[0][1] < -10:
                (_, y, _), n = hit
                return y + w * (n[0] * np.cos(t) + n[2] * np.sin(t)) / n[1]
        raise SystemExit(f"the shell has no edge beside ({x:.1f}, {z:.1f})")

    for x, z, a0, b0, a1, b1, down in places:
        edge = np.array([brim(x, z, a1, b1, t) for t in around[:-1]])
        for _ in range(2):
            edge = (np.roll(edge, 1) + 2 * edge + np.roll(edge, -1)) / 4
        edge = np.append(edge, edge[0])
        mesh.sheet(lambda s, t: np.array([x + ((1 - s) * a0 + s * a1) * np.cos(t), np.interp(t, around, edge) + down,
                                          z + ((1 - s) * b0 + s * b1) * np.sin(t)]), [0.0, 1.0], around)
    r0, r1 = OPEN
    mesh.sheet(lambda s, t: np.array([PAD[0] + ((1 - s) * r0 + s * r1) * np.cos(t), -19.30, PAD[1] + ((1 - s) * r0 + s * r1) * np.sin(t)]),
               [0.0, 1.0], turns(60))
    mesh.save("ButtonGaps.obj", "the dark gap around each button and the directional pad")


def main():
    if len(sys.argv) != 2 or not os.path.isdir(sys.argv[1]):
        raise SystemExit(__doc__)
    former = sys.argv[1]
    points, normals = shell(former)
    front = Front(points, normals)
    shell_signs(front, step(points))
    small_button("Back", -1, front)
    small_button("Start", 1, front)
    caps = [cap(former, k) for k in "1234"]
    ring()
    gaps(front, caps)
    sticks(former)


if __name__ == "__main__":
    main()
