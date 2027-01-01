"""Part the inside of the case from its outside on the 2015 Steam Controller and the Steam Deck.

Usage:
    pip install numpy numba
    python tools/steam_case_inside.py

It reads the meshes in PadForge.App/3DModels and writes MainBody.obj and
MainBody-Inside.obj of both models there, and the two grips of the Steam
Controller. What is in MainBody-Inside.obj stays there, so a second run writes
the same bytes. Run it again after a tool that writes one of these parts whole:
tools/steam_controller_2015_mesh.py, tools/steam_controller_2015_surfaces.py
and tools/steam_deck_signs.py. The Deck's body needs MainBodyLeftOver.obj
beside it then.

Both models come from CAD, where a case is made of solid parts with an inner
side. One sees it through the gaps around the buttons. As long as the case had
one color, nothing showed. With a front and a back in two colors, the inner
sides took one of them, and a light back shone through the gaps of a dark
front.

So what lies inside is a mesh of its own, and the model paints it in the color
of the black case, whatever a shell gives the outside. No triangle is cut and
no corner moves.

The 2015 Steam Controller. A face of the CAD lies inside when less than
HIDDEN of it is seen from outside, over DIRECTIONS looks at the model with
every part in its place. Along the upper edge, where the bumpers, the
triggers and the USB port are, the gaps are wider, and the limit is DEEP. At
its two ends, where the bumpers meet the two shells, it is EDGE. What lies
behind the window between the grips is the inside as a whole, and so is the
window's upper wall, which looks to the front. The rest of a part whose faces
lie inside goes with them, such as a rib behind the grips.

Each grip is a paddle on the back with an arm inside, most of its surface. One
sees the arm from the front through the gap around a touchpad. Its CAD faces
are single triangles, so what meets without a crease is one face there
(SMOOTH). The groove beside a paddle is open to the front shell. One saw the
ground through it from behind, and its light walls from the front. A plate
below the walls closes it (GROOVES).

The edge of the front shell is rounded in the seam, in two rows of triangles
a tenth of a millimeter wide that look every way. Each took the color of the
half it looks to, which drew a dashed line along the seam and a light sliver
beside each bumper. These rows are left out. The gap is narrower than a
pixel, and the rim of the shell lies behind it.

The Steam Deck. Only the two openings for the bumpers and the triggers are
parted, in the same way. The edge of the back shell goes inside where it
looks to the front, which was a light line beside L1 and L2 from behind, and
so does the narrow ledge in front of each bumper. The edge of the right
opening was a file of its own, MainBodyLeftOver.obj. It is a part of
MainBody.obj now, as on the left, so both sides have the same halves.
"""
import glob
import math
import os

import numba
import numpy as np

MODELS = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "PadForge.App", "3DModels")
BODY = ("MainBody", "MainBodyLeftOver", "MainBody-Inside")

DIRECTIONS = 160    # spread evenly over the ball
PIXEL = 0.2         # the grid the model is drawn on, in mm
HIDDEN = 0.02       # a face of which less than this share is seen lies inside
DEEP = 0.1          # the same share along the upper edge of the 2015 Steam Controller, and for the rest of a part
EDGE = 0.25         # the same share at the two ends of that edge, and for an edge in the Deck's openings
UPRIGHT = 0.06      # an edge that turns to the back by less than this looks to the front
SPLINTER = 2        # what is left of an edge in pieces smaller than this goes with it, in square mm
RIM = 100           # a face that looks to the back and is longer than this is the rim of the front shell, in mm
SMOOTH = 0.9        # an edge of a grip is a crease where the cosine between its two sides is below this
THIN = 0.15         # the rows that round the edge have no triangle wider than this, in mm

# Boxes, from and to in mm: x, y to the back, z up.
UPPER = ((-66, -21, 14, 66, 29, 40),)
ENDS = ((-66, -12, 14, -55, 29, 40), (55, -12, 14, 66, 29, 40))
WINDOW = ((-14, -12, -34.5, 14, -1, -22), (-7, -3, -33.5, 7, 5, -29.5))
GROOVES = ((-52, 17.4, -34, -45.5, 17.4, -3), (45.5, 17.4, -34, 52, 17.4, -3))
OPENINGS = ((-150, 4, 33, -100, 38, 59), (100, 4, 33, 150, 38, 59))
LEDGES = ((-150, 7, 33, -100, 14.1, 59), (100, 7, 33, 150, 14.1, 59))


class Mesh:
    """Triangles whose corners have one normal each, from one or more OBJ
    files, and plates that look to the back. One that stands in two files
    counts once."""

    def __init__(self, folder, names, plates=()):
        self.heads, v, n, f, part = {name: [] for name in names}, [], [], [], []
        for name in names:
            path = os.path.join(folder, name + ".obj")
            if not os.path.exists(path):
                continue
            places, normals, corners = [], [], []
            with open(path, encoding="utf-8") as fh:
                for line in fh:
                    if line.startswith("v "):
                        places.append([float(x) for x in line.split()[1:4]])
                    elif line.startswith("vn "):
                        normals.append([float(x) for x in line.split()[1:4]])
                    elif line.startswith("f "):
                        corners.append([[int(x) - 1 for x in c.split("/")[::2]] for c in line.split()[1:]])
                    elif line.startswith("#"):
                        self.heads[name].append(line[1:].strip())
            pairs, at = np.unique(np.array(corners).reshape(-1, 2), axis=0, return_inverse=True)
            f.append(at.reshape(-1, 3) + sum(map(len, v)))
            v.append(np.round(np.array(places)[pairs[:, 0]], 4))
            n.append(np.round(np.array(normals)[pairs[:, 1]], 4))
            part += [name] * len(corners)
        for x0, y, z0, x1, _, z1 in plates:
            f.append(np.array([[0, 1, 2], [0, 2, 3]]) + sum(map(len, v)))
            v.append(np.array([[x0, y, z0], [x0, y, z1], [x1, y, z1], [x1, y, z0]]))
            n.append(np.array([[0.0, 1, 0]] * 4))
            part += ["MainBody-Inside"] * 2
        self.v, self.n, self.f, self.part = np.concatenate(v), np.concatenate(n), np.concatenate(f), np.array(part)
        same = np.unique(np.concatenate([self.v, self.n], 1), axis=0, return_inverse=True)[1].reshape(-1)[self.f]
        self.keep(np.sort(np.unique(np.sort(same, axis=1), axis=0, return_index=True)[1]))

    def keep(self, which):
        self.f, self.part = self.f[which], self.part[which]

    def save(self, folder, name, mask, head):
        """Write some of the triangles with the corners they use."""
        used = np.unique(self.f[mask])
        to = np.zeros(len(self.v), int)
        to[used] = np.arange(len(used)) + 1
        with open(os.path.join(folder, name + ".obj"), "w", encoding="utf-8", newline="\n") as fh:
            for line in (name + ".obj", *head):
                fh.write(f"# {line}\n")
            for c in self.v[used]:
                fh.write("v %.4f %.4f %.4f\n" % tuple(c))
            for c in self.n[used]:
                fh.write("vn %.4f %.4f %.4f\n" % tuple(c))
            fh.write(f"g {name}\n")
            for t in to[self.f[mask]]:
                fh.write("f %d//%d %d//%d %d//%d\n" % tuple(np.repeat(t, 2)))
        print(f"  {name:16s} {mask.sum():7,} triangles {len(used):7,} corners")


def groups(count, pairs):
    """The number of the group each of count things is in, when the two of
    every pair are in one."""
    root = np.arange(count)

    def find(i):
        while root[i] != i:
            root[i] = root[root[i]]
            i = root[i]
        return i

    for a, b in pairs:
        root[find(b)] = find(a)
    return np.unique([find(i) for i in range(count)], return_inverse=True)[1]


def faces(f):
    """The number of each triangle's CAD face: the triangles that share
    corners."""
    first = np.unique(f.ravel(), return_index=True)
    owner = dict(zip(first[0].tolist(), (first[1] // 3).tolist()))
    return groups(len(f), ((owner[c], t) for t, tri in enumerate(f.tolist()) for c in tri))


def pieces(body, hidden, least=-2):
    """The number of the piece each triangle outside is in, and 0 for what
    lies inside. Triangles at the two sides of an edge are in one, also when
    they are of two CAD faces, unless the cosine of the crease between them is
    below least."""
    place = np.unique(body.v, axis=0, return_inverse=True)[1].reshape(-1)[body.f]
    a, b, c = np.moveaxis(body.v[body.f], 1, 0)
    look = np.cross(b - a, c - a)
    look = (look / np.maximum(np.linalg.norm(look, axis=1), 1e-12)[:, None]).tolist()
    first, pairs = {}, []
    for t in np.nonzero(~hidden)[0].tolist():
        a, b, c = place[t].tolist()
        for edge in ((a, b), (b, c), (c, a)):
            other = first.setdefault((min(edge), max(edge)), t)
            if sum(map(float.__mul__, look[t], look[other])) >= least:
                pairs.append((other, t))
    return np.where(hidden, 0, groups(len(body.f), pairs) + 1)


@numba.njit(parallel=True)
def drawn(tris, ways, rights, ups, size):
    """How many pixels of each triangle's outer side are seen, by
    direction."""
    seen = np.zeros((len(ways), len(tris)), np.int64)
    for d in numba.prange(len(ways)):
        near = np.full((size, size), np.inf)
        who = np.full((size, size), -1, np.int64)
        at = np.empty((3, 3))
        for t in range(len(tris)):
            for k in range(3):
                x, y, z = tris[t, k]
                at[0, k] = (x * rights[d, 0] + y * rights[d, 1] + z * rights[d, 2]) / PIXEL + size / 2
                at[1, k] = (x * ups[d, 0] + y * ups[d, 1] + z * ups[d, 2]) / PIXEL + size / 2
                at[2, k] = x * ways[d, 0] + y * ways[d, 1] + z * ways[d, 2]
            (x0, x1, x2), (y0, y1, y2), (z0, z1, z2) = at
            area = (x1 - x0) * (y2 - y0) - (x2 - x0) * (y1 - y0)
            if abs(area) < 1e-9:
                continue
            for j in range(math.ceil(min(y0, y1, y2) - 0.5), math.floor(max(y0, y1, y2) - 0.5) + 1):
                for i in range(math.ceil(min(x0, x1, x2) - 0.5), math.floor(max(x0, x1, x2) - 0.5) + 1):
                    a = ((x1 - i - 0.5) * (y2 - j - 0.5) - (x2 - i - 0.5) * (y1 - j - 0.5)) / area
                    b = ((x2 - i - 0.5) * (y0 - j - 0.5) - (x0 - i - 0.5) * (y2 - j - 0.5)) / area
                    far = a * z0 + b * z1 + (1 - a - b) * z2
                    if a >= 0 and b >= 0 and a + b <= 1 and far < near[j, i]:
                        near[j, i] = far
                        who[j, i] = t if area > 0 else -1
        for t in who.ravel():
            if t >= 0:
                seen[d, t] += 1
    return seen


def shares(tris, others):
    """What each triangle shows of itself from all directions, in pixels, and
    what it would show if it stood alone."""
    order = np.lexsort(np.sort(tris, axis=1).reshape(-1, 9).T)
    scene = np.concatenate([tris[order], others])
    low, high = scene.min((0, 1)), scene.max((0, 1))
    scene = scene - (low + high) / 2
    k = np.arange(DIRECTIONS) + 0.5
    z, a = 1 - 2 * k / DIRECTIONS, math.pi * (1 + 5 ** 0.5) * k
    ways = np.stack([np.sqrt(1 - z * z) * np.cos(a), np.sqrt(1 - z * z) * np.sin(a), z], 1)
    side = np.where(np.abs(z)[:, None] > 0.9, [[1.0, 0, 0]], [[0, 0, 1.0]])
    rights = np.cross(ways, side)
    rights /= np.linalg.norm(rights, axis=1)[:, None]
    seen = np.zeros(len(tris))
    seen[order] = drawn(scene, ways, rights, np.cross(rights, ways), int(np.linalg.norm(high - low) / PIXEL) + 4).sum(0)[:len(tris)]
    look = np.cross(tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0]) / 2
    return seen, np.maximum(-look @ ways.T, 0).sum(1) / PIXEL ** 2


def within(tris, boxes):
    """Which triangles lie in one of the boxes."""
    return np.any([((tris >= b[:3]) & (tris <= b[3:])).all((1, 2)) for b in boxes], axis=0)


def whole(face, boxes, tris):
    """Which triangles are of a CAD face that lies in one of the boxes as a
    whole."""
    return np.isin(face, face[~within(tris, boxes)], invert=True)


def rounding(body, tris, face):
    """The triangles that round the edge of the front shell: the faces that
    are thin all over, row by row from the rim on."""
    look = np.cross(tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0])
    size = np.linalg.norm(look, axis=1)
    longest = np.linalg.norm(tris - np.roll(tris, 1, axis=1), axis=2).max(1)
    count = face.max() + 1
    low, high, width = np.full(count, np.inf), np.full(count, -np.inf), np.zeros(count)
    np.minimum.at(low, face, tris[:, :, 2].min(1))
    np.maximum.at(high, face, tris[:, :, 2].max(1))
    np.maximum.at(width, face, size / np.maximum(longest, 1e-9))
    rim = ((high - low > RIM) & (np.bincount(face, look[:, 1]) > 0.9 * np.bincount(face, size)))[face]
    place = np.unique(body.v, axis=0, return_inverse=True)[1].reshape(-1)[body.f]
    found, rows = np.zeros(len(tris), bool), rim
    while (rows != found).any():
        found = rows
        beside = np.isin(place, place[found]).any(1)
        rows = rim | (width < THIN)[face] & np.isin(face, face[beside])
    return found & ~rim


def part(model, inside, left_out=None, more=(), plates=()):
    """Write the meshes of a model. more names the parts beside the body whose
    inside goes into the same mesh, and plates are added to it. left_out takes
    the body, its triangles and the number of each one's CAD face, and returns
    what no mesh gets. inside takes a function for the share of a group that
    is seen as well, and returns what lies inside."""
    folder = os.path.join(MODELS, model)
    body = Mesh(folder, BODY + more, plates)
    others = [Mesh(folder, [name]) for name in sorted(os.path.basename(p)[:-4] for p in glob.glob(os.path.join(folder, "*.obj"))) if name not in BODY + more]
    if left_out:
        body.keep(~left_out(body, body.v[body.f], faces(body.f)))
    tris = body.v[body.f]
    seen, alone = shares(tris, np.concatenate([m.v[m.f] for m in others]))

    def share(group):
        return (np.bincount(group, seen) / np.maximum(np.bincount(group, alone), 1e-9))[group]

    face, of_body = faces(body.f), ~np.isin(body.part, more)
    face = np.where(of_body, face, len(face) + pieces(body, of_body, SMOOTH))
    hidden = inside(body, tris, face, share) | (body.part == "MainBody-Inside")
    print(model)
    by = ", by tools/steam_case_inside.py"
    for name in ("MainBody", *more):
        mine = np.isin(body.part, BODY) if name in BODY else body.part == name
        head = [line for line in body.heads[name][1:] if not line.endswith(by)]
        body.save(folder, name, mine & ~hidden, [*head, "Without the inside of the case, which is in MainBody-Inside.obj" + by])
    source = body.heads["MainBody"][1]
    body.save(folder, "MainBody-Inside", hidden, [source, "The inside of the case, seen through its gaps" + by])


def steam_controller(body, tris, face, share):
    upper = whole(face, UPPER, tris) & (share(face) < DEEP) | whole(face, ENDS, tris) & (share(face) < EDGE)
    hidden = (share(face) < HIDDEN) | upper | whole(face, WINDOW, tris)
    return hidden | (share(pieces(body, hidden)) < DEEP)


def steam_deck(body, tris, face, share):
    opening = within(tris, OPENINGS)
    look = np.cross(tris[:, 1] - tris[:, 0], tris[:, 2] - tris[:, 0])
    size = np.linalg.norm(look, axis=1)
    edge = opening & (look[:, 1] < UPRIGHT * size)
    strip = np.zeros(len(tris), int)
    strip[edge] = faces(body.f[edge]) + 1
    hidden = opening & (share(face) < HIDDEN) | edge & (share(strip) < EDGE) | whole(face, LEDGES, tris) & (share(face) < EDGE)
    piece = pieces(body, hidden)
    return hidden | opening & (np.bincount(piece, size / 2)[piece] < SPLINTER)


part("SteamController", steam_controller, rounding, ("LeftGrip", "RightGrip"), GROOVES)
part("SteamDeck", steam_deck)
former = os.path.join(MODELS, "SteamDeck", "MainBodyLeftOver.obj")
if os.path.exists(former):
    os.remove(former)
