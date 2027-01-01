"""Put the Steam Deck's seams, dark openings, readable signs and round caps on its model.

Usage:
    pip install numpy shapely
    python tools/steam_deck_signs.py FORMER [OUT]
    (FORMER is a folder with the meshes as tools/steam_deck_stick_well.py
     left them, OUT is the model's own folder unless it is given)

What was wrong. The mesh set has the slots of the speakers, the vents, the
ports, the screws, the VALVE plate and every letter on the bumpers, the
triggers and the rear buttons as real grooves. The page's view casts no
shadows, so a groove in its part's own color does not show, and the Deck
looked blank there. The seams of the shell are missing, the word STEAM is
0.7 mm too wide, and every round outline has 14 to 20 corners.

Openings. The floor and the walls of each opening go from MainBody.obj to
Openings.obj, which the model paints nearly black, and a face just inside the
rim lies in front of them. Without them one would look past the edge of that
face into the case. Where the rim is curved there is no such face. The gaps
around the buttons and the sticks are dark rings in the same file, and so are
the signs engraved in the power button and the volume buttons. The light on
the top edge is a light gray dot and has a part of its own, Light.obj.

Letters on buttons. The floor of each engraved letter is written once more
as a part of its own, raised until it closes the groove. The button keeps
its groove. A dark letter level with the surface reads from every side, where
the near wall of a groove would hide it.

Seams. A thin line runs on each side from the outer edge around the
touchpad down to the lower edge. Its course was measured in photos of the
front. The line is cut out of the shell's own surface and raised by 0.06 mm.

Round parts. The caps of A, B, X, Y, View, Menu, STEAM and Quick Access, both
touchpads and the sticks are made anew with round outlines and the heights
of the former ones. The signs lie on them, taken from the former signs.
STEAM fills 55 percent of its button, as in two photos of the front, where
it filled 59 before.

The numbers were measured in photos of the Steam Deck LCD and in the former
meshes. The tool reads nothing else and writes the same bytes on each run.
"""
import os
import sys

import numpy as np
import shapely
from shapely import affinity
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union

import steam_controller_2026_signs as signs

MODEL = os.path.join(signs.PROJ_ROOT, "PadForge.App", "3DModels", "SteamDeck")
CREDIT = "Steam Deck mesh from Handheld Companion, CC BY-NC-SA 4.0"
MADE = "by tools/steam_deck_signs.py"

FRONT = dict(axes=((1, 0, 0), (0, 0, 1)), viewer=(0, -1, 0))
BACK = dict(axes=((-1, 0, 0), (0, 0, 1)), viewer=(0, 1, 0))

LIFT = 0.06                 # how far a seam or a sign stands above its part, in mm
GROOVE = 0.30               # how deep the letters are engraved, in mm
UNDER = 0.15                # how far a dark face goes under a rim that is lower than the face, in mm
STICK_X, STICK_Z = 102.83, 34.50

# The floors of the shell's openings: the way they face, how deep they lie
# along it (from, to), the box they lie in across it, and how the opening is
# drawn. A number is the level of a dark face just inside the rim, in front of
# the floor and the walls below it. WALLS keeps the floor and the walls alone,
# for a rim on a curved surface. RIM keeps only the walls, where a button hides
# the floor. HIDDEN draws nothing, because the cap has a gap ring of its own. A
# last number makes the dark face so much wider on each side.
WALLS, RIM, HIDDEN = "walls", "rim", "hidden"
FLOORS = (
    ((0, -1, 0), (-1.51, -1.49), (-107, -42, 107, -33), 0.03, 0.11),  # the speakers, as wide as the dark shows in the rounded rims
    ((0, -1, 0), (-1.51, -1.49), (-63, 53, 63, 54.5), -1.12),         # the two microphones
    ((0, -1, 0), (-1.01, -0.99), (-123, -28, -89, 18.5), HIDDEN),     # the pockets of the left pad and of STEAM
    ((0, -1, 0), (-1.01, -0.99), (89, -28, 123, 18.5), HIDDEN),       # and of the right pad and of Quick Access
    ((0, -1, 0), (-4.01, -3.89), (-144, 26, -119, 52.0), -0.15),      # the directional pad, its floor has a step
    ((0, -1, 0), (-3.01, -2.99), (-121, 49, 121, 54.5), HIDDEN),      # View and Menu
    ((0, -1, 0), (-3.01, -2.99), (118, 26, 146, 53.0), HIDDEN),       # the four letters
    ((0, 0, 1), (56.8, 56.9), (-55, 4.4, 56, 12.6), 57.85),           # the top edge: the vent, the jack and the USB port
    ((0, 0, 1), (55.9, 56.1), (73, 4.4, 81, 12.6), 57.97),            # the gap around the power button
    ((0, 0, 1), (55.9, 56.1), (-86, 4.4, -67, 12.6), 58.34),          # and around the two volume buttons
    ((0, 1, 0), (17.5, 17.56), (30, -38, 86, -12), WALLS),            # the vent on the back
    ((0, 1, 0), (18.86, 18.90), (-18, -1, 18, 11), WALLS),            # the VALVE plate
    ((0, 1, 0), (13.78, 13.82), (-110, -50.5, 110, -46.5), WALLS),    # the eight screws, two at a time
    ((0, 1, 0), (15.58, 15.62), (-99, 50, 99, 54), 18.97),
    ((0, 1, 0), (15.88, 15.92), (-30.5, -54, 30.5, -50), WALLS),
    ((0, 1, 0), (17.51, 17.75), (-29, 38, 29, 42), 19.01),
    ((0, 0.2196, -0.9756), (56.5, 56.85), (67, 8, 80.5, 10.3), WALLS),      # the slot for the memory card
    ((0, 1, 0), (11.9, 12.1), (-121, -34.5, 121, 11), RIM),           # the pockets of the four rear buttons
)
# The light on the top edge has a pocket too, but it is a light gray dot.
LIGHT = (((0, 0, 1), (56.8, 56.9), (63, 7, 66, 10), 58.34),)
# The engraved letters: the button and the way its face looks where they are.
LETTERS = {
    "L1": (0, 0.45, 0.88), "R1": (0, 0.45, 0.88),
    "Shoulder-Left-Trigger": (0, 0.45, 0.88), "Shoulder-Right-Trigger": (0, 0.45, 0.88),
    "L4": (0, 1, 0), "R4": (0, 1, 0), "L5": (0, 1, 0), "R5": (0, 1, 0),
}

# The seam beside the right pad, x and z. The left one is its mirror image.
SEAM = ((149.6, 17.565), (138.0, 17.565), (131.6, 17.565), (131.6, 11.065), (131.6, -7.435),
        (131.6, -14.935), (127.4, -21.035), (104.0, -55.135), (101.7, -58.435))
SEAM_WIDTH = 0.40

# The caps of A, B, X and Y: their middles in x and z, and the outline of a
# cap from its foot to its middle, radius and height above the shell.
LETTER_CAPS = {"B1": (131.71, 30.84), "B2": (140.46, 39.585), "B3": (122.955, 39.59), "B4": (131.71, 48.34)}
DOME = ((4.405, -3.0), (4.405, 1.0), (4.33, 1.45), (4.03, 1.735), (3.2, 2.03), (1.6, 2.3825), (0.0, 2.5))
# View and Menu the same way, up to the flat middle.
SMALL = ((1.815, -3.0), (1.815, 0.45), (1.715, 0.76), (1.585, 0.96), (1.285, 1.11), (0.7, 1.225))
STEAM_WIDTH = 8.95          # the word STEAM, 55 percent of its button


# The sticks, turned about their own axes. The dome is a ball around the
# point the stick turns on, so it closes the well however the stick leans.
RING = ((6.12, 8.22), (7.15, 8.5), (7.79, 8.92), (8.05, 9.54), (7.68, 10.66), (7.31, 11.64), (6.83, 12.11),
        (6.25, 12.16), (6.24, 11.36))
DISC = ((6.12, 8.4), (6.12, 11.72), (5.99, 11.92), (5.84, 11.86), (5.65, 11.52))
BALL, BALL_Y = 12.4, 6.17
NECK = tuple((r, round(BALL_Y * -1 + (BALL ** 2 - r ** 2) ** 0.5, 4)) for r in (10.5, 8.3, 5.7)) + (
    (5.15, 5.25), (4.88, 6.3), (4.95, 8.6))


def plate(radius, height):
    """The outline of a flat cap whose edge is rounded by 0.2 mm."""
    return ((radius, -1.0), (radius, height - 0.2), (radius - 0.059, height - 0.059), (radius - 0.2, height))


PLATE = ((1, 0), (1, 0), (0.7071, 0.7071), (0, 1))


# ----------------------------------------------------------------------
#  Meshes
# ----------------------------------------------------------------------

def load(name, folder):
    """Triangle corners: positions and unit normals, both (n, 3, 3)."""
    p, n, _ = signs.load(name, folder)
    return np.round(p, 4) + 0.0, n / np.maximum(np.linalg.norm(n, axis=2, keepdims=True), 1e-12)


def facets(p):
    """The way each triangle itself faces, and its size."""
    g = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
    size = np.linalg.norm(g, axis=1)
    return g / np.maximum(size, 1e-12)[:, None], size / 2


def turned_out(p, n):
    """The same triangles, each turned so that its front is where its normals point."""
    back = (facets(p)[0] * n.sum(1)).sum(1) < 0
    p, n = p.copy(), n.copy()
    p[back], n[back] = p[back][:, ::-1], n[back][:, ::-1]
    return p, n


def save(folder, name, parts, note):
    """Write a part made of one or more groups of triangles."""
    p = np.concatenate([np.asarray(q[0]) for q in parts])
    n = np.concatenate([np.asarray(q[1]) for q in parts])
    p, n = turned_out(p, n)
    count = signs.save(name + ".obj", p, n, [name + ".obj", CREDIT, f"{note}, {MADE}"], folder)
    print(f"  {name + '.obj':34s} {count:6,} triangles")
    return count


# ----------------------------------------------------------------------
#  Openings
# ----------------------------------------------------------------------

def cad_faces(p, n):
    """Which triangles make one face of the CAD: they share corners with the same normal."""
    ids, parent = {}, []

    def root(c):
        while parent[c] != c:
            parent[c] = parent[parent[c]]
            c = parent[c]
        return c

    first = []
    for t, m in zip(np.round(p, 3), np.round(n, 3)):
        corners = []
        for corner in zip(map(tuple, t), map(tuple, m)):
            c = ids.setdefault(corner, len(ids))
            if c == len(parent):
                parent.append(c)
            corners.append(c)
        first.append(corners[0])
        for c in corners[1:]:
            parent[root(c)] = root(corners[0])
    return np.array([root(c) for c in first])


def wells(floors, p, up, room=0.35):
    """Each connected floor with the upright faces that stand on it, no farther out than the floor itself."""
    at, beside = signs.neighbors(np.round(p, 3))
    upright = np.abs(facets(p)[0] @ up) < 0.5
    flat = [k for k in range(3) if abs(up[k]) < 0.5]
    taken = floors.copy()

    def grown(start, may):
        mine, todo = list(start), list(start)
        while todo:
            i = todo.pop()
            for a, b in signs.EDGES:
                for j in beside[frozenset((at[i, a], at[i, b]))]:
                    if may(j):
                        mine.append(j)
                        todo.append(j)
        return mine

    seen = np.zeros(len(p), bool)
    for first in np.flatnonzero(floors):
        if seen[first]:
            continue
        seen[first] = True

        def more_floor(j):
            if not floors[j] or seen[j]:
                return False
            seen[j] = True
            return True

        floor = grown([first], more_floor)
        q = p[floor].reshape(-1, 3)[:, flat]
        lo, hi = q.min(0) - room, q.max(0) + room

        def more_wall(j):
            if not upright[j] or taken[j] or not ((p[j][:, flat] > lo).all() and (p[j][:, flat] < hi).all()):
                return False
            taken[j] = True
            return True

        walls = grown(floor, more_wall)[len(floor):]
        yield np.array(floor), np.array(walls, int)


def widened(floor, up, level, wide):
    """The outline of a floor, wider by so much on each side, as a flat face at a level."""
    flat = [k for k in range(3) if abs(up[k]) < 0.5]
    shape = unary_union([Polygon(t).buffer(0) for t in floor[:, :, flat]]).buffer(wide, quad_segs=2).simplify(0.005)
    t = np.array(list(signs.triangles(shape)))
    face = np.empty((len(t), 3, 3))
    face[:] = level * up
    face[:, :, flat] = t
    return face


def drop(places, rim, up, level):
    """How much lower than its level a dark face is at each place, because the rim beside it is lower than the face.

    The shell curves back at the outer end of the directional pad. A level
    face stood in front of it there, and one looked under it into the case."""
    flat = [k for k in range(3) if abs(up[k]) < 0.5]
    # The highest first, so it counts where a wall has corners above each other.
    rim = rim[np.argsort(-(rim @ up), kind="stable")]
    beside = rim[np.linalg.norm((places[:, :, None] - rim)[..., flat], axis=-1).round(2).argmin(-1)] @ up
    return np.where(beside < level, level - beside + UNDER, 0)


def openings(p, n, rows):
    """The insides of the shell's openings: which triangles leave the shell, and what is drawn in their place.

    The view casts no shadows, so a dark hole looks the same at any depth,
    and a dark face just inside the rim stands for the walls and the floor.
    They are drawn behind it, since one looks past its edge from the side."""
    fn, _ = facets(p)
    gone, pts, nrm = np.zeros(len(p), bool), [], []
    for up, (low, high), box, how, *wide in rows:
        up = np.asarray(up, float)
        flat = [k for k in range(3) if abs(up[k]) < 0.5]
        deep, across = p @ up, p[:, :, flat]
        floors = ((fn @ up > 0.95) & (deep.min(1) > low) & (deep.max(1) < high)
                  & (across.min(1) > box[:2]).all(1) & (across.max(1) < box[2:]).all(1))
        found = list(wells(floors, p, up))
        if not found:
            raise SystemExit(f"no opening found in {box}")
        level = how not in (WALLS, RIM, HIDDEN)
        if level:
            rim = p[np.concatenate([walls for _, walls in found])].reshape(-1, 3)
            rim = rim[rim @ up > (low + how) / 2]
        for floor, walls in found:
            if level:
                lower = [0, 0] if wide else [drop(p[q], rim, up, how) for q in (floor, walls)]
                walls = walls[(deep[walls] + lower[1]).max(1) < how + 0.05]
            gone[floor] = gone[walls] = True
            if level:
                face = (widened(p[floor], up, how, *wide) if wide
                        else p[floor] + (how - deep[floor].max() - lower[0])[..., None] * up)
                pts.append(face)
                nrm.append(np.tile(up, (len(face), 3, 1)))
            if how != HIDDEN:
                kept = walls if how == RIM else np.concatenate([floor, walls])
                pts.append(p[kept])
                nrm.append(n[kept])
    return gone, np.concatenate(pts), np.concatenate(nrm)


def engraved(p, n, up, count, least=1.0, most=5.0):
    """The floors of the signs engraved in a button, raised until they close the groove.

    The groove stays in the button. A dark sign level with the surface reads
    from every side, where the walls of a groove would hide it."""
    face = cad_faces(p, n)
    at, beside = signs.neighbors(np.round(p, 3))
    up = np.asarray(up, float) / np.linalg.norm(up)
    size = facets(p)[1]
    pts, nrm, found = [], [], 0
    for f in np.unique(face):
        mine = face == f
        if not least < size[mine].sum() < most or n[mine].reshape(-1, 3).mean(0) @ up < 0.75:
            continue
        rise = [(p[j, k] - p[i, a]) @ n[i, a] for i in np.flatnonzero(mine) for a, b in signs.EDGES
                for j in beside[frozenset((at[i, a], at[i, b]))] if face[j] != f
                for k in range(3) if at[j, k] not in (at[i, a], at[i, b])]
        if rise and np.mean(rise) > 0.15:
            pts.append(p[mine] + (GROOVE + LIFT) * n[mine])
            nrm.append(n[mine])
            found += 1
    if found != count:
        raise SystemExit(f"{found} engraved signs found, not {count}")
    return np.concatenate(pts), np.concatenate(nrm)


# ----------------------------------------------------------------------
#  Flat shapes on a surface
# ----------------------------------------------------------------------

def smoothed(line, times=3):
    """A line with its corners rounded off."""
    q = np.asarray(line, float)
    for _ in range(times):
        q = np.concatenate([q[:1], np.stack([0.75 * q[:-1] + 0.25 * q[1:],
                                             0.25 * q[:-1] + 0.75 * q[1:]], 1).reshape(-1, 2), q[-1:]])
    return q


def cut_out(p, n, area, view, lift=LIFT, least=0.12):
    """An area cut out of the outer surface of a part and raised along the surface's normals."""
    viewer = np.array(view["viewer"], float)
    fn, _ = facets(p)
    toward = fn @ viewer
    flat = signs.across(p, view)
    x0, y0, x1, y1 = area.bounds
    near = ((flat[..., 0].max(1) > x0) & (flat[..., 0].min(1) < x1)
            & (flat[..., 1].max(1) > y0) & (flat[..., 1].min(1) < y1) & (toward > least))
    shapely.prepare(area)
    pts, nrm = [], []
    for i in np.flatnonzero(near):
        piece = area.intersection(Polygon(flat[i]))
        for t in signs.triangles(piece):
            q, m = signs.lifted(t, p[i], n[i], view)
            longest = max(np.linalg.norm(q[a] - q[b]) for a, b in signs.EDGES)
            if np.linalg.norm(np.cross(q[1] - q[0], q[2] - q[0])) > 2e-4 * longest:
                pts.append(q + lift * m)
                nrm.append(m)
    return np.array(pts), np.array(nrm)


def outline(name, folder, least=0.05):
    """The shape of a part as the reader sees it from the front, x and z."""
    p, _ = load(name + ".obj", folder)
    seen = facets(p)[0][:, 1] < -least
    return unary_union([Polygon(t).buffer(0) for t in p[seen][:, :, [0, 2]]]).buffer(0.02).buffer(-0.02)


def holes(name, folder, least):
    """The signs that are left open in the top of a former cap, x and z."""
    p, _ = load(name + ".obj", folder)
    seen = (facets(p)[0][:, 1] < -0.05) & (-p[:, :, 1].max(1) > least)
    top = unary_union([Polygon(t).buffer(0) for t in p[seen][:, :, [0, 2]]]).buffer(0.01).buffer(-0.01)
    inner = unary_union([Polygon(r) for g in getattr(top, "geoms", [top]) for r in g.interiors])
    return inner.difference(top).buffer(-0.02).buffer(0.02).simplify(0.01)


def curved(shape, times=2):
    """A shape whose arcs are a few straight pieces, as curves. Turns of more than 50 degrees stay corners."""
    def line(q):
        q = np.asarray(q)[:-1]
        for _ in range(times):
            a, b = q - np.roll(q, 1, 0), np.roll(q, -1, 0) - q
            turn = np.abs(np.degrees(np.arctan2(a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0], (a * b).sum(1))))
            q = np.concatenate([[p] if k > 50 or k < 1 else [p - 0.25 * u, p + 0.25 * w]
                                for p, k, u, w in zip(q, turn, a, b)])
        return q
    return unary_union([Polygon(line(g.exterior.coords), [line(h.coords) for h in g.interiors]).buffer(0)
                        for g in getattr(shape, "geoms", [shape])])


def laid(shape, high, step=1.2, lift=LIFT):
    """A flat shape in x and z laid on a cap whose height at a place is known."""
    d = 0.01
    pts, nrm = [], []
    todo = [t for t in signs.triangles(shape)]
    while todo:
        t = todo.pop()
        size = [np.linalg.norm(t[b] - t[a]) for a, b in signs.EDGES]
        k = int(np.argmax(size))
        if size[k] > step:
            a, b, c = t[k], t[(k + 1) % 3], t[(k + 2) % 3]
            todo += [np.array([a, (a + b) / 2, c]), np.array([(a + b) / 2, b, c])]
            continue
        y = high(t)
        n = np.stack([(high(t - (d, 0)) - high(t + (d, 0))) / (2 * d), -np.ones(3),
                      (high(t - (0, d)) - high(t + (0, d))) / (2 * d)], -1)
        n /= np.linalg.norm(n, axis=1, keepdims=True)
        pts.append(np.stack([t[:, 0], -y, t[:, 1]], -1) + lift * n)
        nrm.append(n)
    return np.array(pts), np.array(nrm)


# ----------------------------------------------------------------------
#  Round parts
# ----------------------------------------------------------------------

def swept(middle, half, rows, corner=12, closed=True, normals=None):
    """A part with a round outline: a circle, a rectangle with round corners or a long hole.

    half says how far the middles of the corners lie from the middle in x
    and z (0, 0 for a circle), rows are radius and height from the outside
    to the inside. A closed part gets a flat top inside the last row."""
    rows = np.asarray(rows, float)
    t = np.concatenate([np.radians(np.linspace(q, q + 90, corner + 1)) for q in (0, 90, 180, 270)])
    s = np.repeat(np.array([(1, 1), (-1, 1), (-1, -1), (1, -1)]), corner + 1, 0) * half
    o = np.stack([np.cos(t), np.sin(t)], -1)
    keep = np.ones(len(t), bool)
    if not np.any(half):
        keep[corner::corner + 1] = False
    elif not np.all(half):
        ends = np.abs(np.diff(np.concatenate([s, s[:1]]), axis=0)).sum(1) + np.abs(
            np.diff(np.concatenate([o, o[:1]]), axis=0)).sum(1) < 1e-9
        keep[ends] = False
    o, s = o[keep], s[keep]
    e = len(o)
    if normals is None:
        g = np.gradient(rows, axis=0)
        normals = np.stack([g[:, 1], -g[:, 0]], -1)
    normals = np.array(normals, float)
    if rows[-1, 0] < 1e-6:
        normals[-1] = 0, 1
    normals = normals / np.linalg.norm(normals, axis=1, keepdims=True)
    at = np.asarray(middle, float) + s + rows[:, None, :1] * o
    P = np.stack([at[..., 0], np.repeat(-rows[:, 1:], e, 1), at[..., 1]], -1)
    N = np.stack([normals[:, :1] * o[:, 0], np.repeat(-normals[:, 1:], e, 1), normals[:, :1] * o[:, 1]], -1)
    pts, nrm = [], []
    for i in range(len(rows) - 1):
        for j in range(e):
            k = (j + 1) % e
            for tri in (((i, j), (i, k), (i + 1, j)), ((i, k), (i + 1, k), (i + 1, j))):
                pts.append([P[a, b] for a, b in tri])
                nrm.append([N[a, b] for a, b in tri])
    if closed:
        flat = Polygon(at[-1])
        for q in signs.triangles(flat):
            pts.append(np.stack([q[:, 0], np.full(3, -rows[-1, 1]), q[:, 1]], -1))
            nrm.append(np.tile([0.0, -1.0, 0.0], (3, 1)))
    pts, nrm = np.array(pts), np.array(nrm)
    solid = facets(pts)[1] > 1e-7
    return turned_out(pts[solid], nrm[solid])


# ----------------------------------------------------------------------

def heights(p, places, below=False):
    """How far a part's front reaches out at places in x and z. Outside of the part it is not a number."""
    fn, _ = facets(p)
    t = p[fn[:, 1] < -0.05]
    a, b, c = (t[:, k][:, [0, 2]] for k in range(3))
    d = (b[:, 1] - c[:, 1]) * (a[:, 0] - c[:, 0]) + (c[:, 0] - b[:, 0]) * (a[:, 1] - c[:, 1])
    ok = np.abs(d) > 1e-9
    t, a, b, c, d = t[ok], a[ok], b[ok], c[ok], d[ok]
    out = np.full(len(places), np.nan)
    for i, (x, z) in enumerate(places):
        u = ((b[:, 1] - c[:, 1]) * (x - c[:, 0]) + (c[:, 0] - b[:, 0]) * (z - c[:, 1])) / d
        w = ((c[:, 1] - a[:, 1]) * (x - c[:, 0]) + (a[:, 0] - c[:, 0]) * (z - c[:, 1])) / d
        on = (u > -1e-6) & (w > -1e-6) & (u + w < 1 + 1e-6)
        if on.any():
            out[i] = (-(u * t[:, 0, 1] + w * t[:, 1, 1] + (1 - u - w) * t[:, 2, 1]))[on].max()
    return out


def gap(shell, middle, half, radius, wide, corner=12, lift=0.03):
    """The dark gap around a cap: a ring from below the cap's edge out over the pocket's coarse rim, on the shell's surface."""
    outer, _ = swept(middle, half, [(radius + wide, 0), (radius - 0.25, 0)], corner, closed=False, normals=[(0, 1), (0, 1)])
    far, _ = swept(middle, half, [(radius + wide + 0.06, 0), (radius - 0.25, 0)], corner, closed=False, normals=[(0, 1), (0, 1)])
    # Each place on the ring takes the surface's height just beyond its outer edge.
    mid = np.asarray(middle, float)
    flat = outer.reshape(-1, 3)[:, [0, 2]]
    core = mid + np.clip(flat - mid, -np.asarray(half, float), half)
    way = flat - core
    way /= np.linalg.norm(way, axis=1, keepdims=True)
    y = heights(shell, core + way * (radius + wide + 0.06))
    pts = np.stack([flat[:, 0], -y - lift, flat[:, 1]], -1).reshape(-1, 3, 3)
    return pts, np.tile([0.0, -1.0, 0.0], (len(pts), 3, 1))


def main(former, out):
    os.makedirs(out, exist_ok=True)

    # The shell without the insides of its openings, and those insides.
    p, n = load("MainBody.obj", former)
    hole, q, m = openings(p, n, FLOORS)
    pocket, *light = openings(p, n, LIGHT)
    hole |= pocket
    shell, dark = p[~hole], [(q, m)]
    save(out, "Light", [light], "The light on the top edge")

    # A, B, X and Y: a dome with a round edge, and the letter on it.
    for part, middle in LETTER_CAPS.items():
        save(out, part, [swept(middle, (0, 0), DOME, corner=10, closed=False)], "The round cap")
        sign = curved(outline(part + "-Symbol", former).simplify(0.01))
        high = lambda q, m=np.array(middle): 2.5 - 0.0459 * ((np.asarray(q, float) - m) ** 2).sum(-1)
        save(out, part + "-Symbol", [laid(sign, high)], f"The letter, printed on {part}.obj")
        dark.append(gap(shell, middle, (0, 0), DOME[0][0], 0.262, corner=10))

    # STEAM and Quick Access: flat, the edge a little round.
    for part, sign, x in (("Special", "SteamText", -97.655), ("OEM1", "ThreeDots", 97.655)):
        middle, half = (x, -24.09), (4.88, 0)
        shape = holes(part, former, 0.15)
        if sign == "SteamText":
            x0, _, x1, _ = shape.bounds
            shape = affinity.scale(curved(shape), STEAM_WIDTH / (x1 - x0), 1.0, origin=((x0 + x1) / 2, 0))
        else:
            shape = unary_union([Point(g.centroid.x, g.centroid.y).buffer(np.sqrt(g.area / np.pi) * 1.01, quad_segs=6)
                                 for g in shape.geoms])
        save(out, part, [swept(middle, half, plate(3.255, 0.4), normals=PLATE)], "The round cap")
        save(out, sign, [laid(shape, lambda q: np.full(len(q), 0.4), step=9.0)], f"The sign, printed on {part}.obj")
        dark.append(gap(shell, middle, half, 3.255, 0.305))

    # View and Menu.
    for part, sign, x in (("Back", "BackIcon", -115.12), ("Start", "StartIcon", 115.12)):
        middle, half = np.array((x, 51.85)), (2.645, 0)
        high = lambda q, m=middle: np.interp(np.hypot(np.maximum(np.abs(np.asarray(q)[:, 0] - m[0]) - 2.645, 0),
                                                      np.asarray(q)[:, 1] - m[1]), [r for r, _ in SMALL[:0:-1]], [h for _, h in SMALL[:0:-1]])
        save(out, part, [swept(middle, half, SMALL, corner=8)], "The round cap")
        save(out, sign, [laid(holes(part, former, 0.3), high, step=9.0)], f"The sign, printed on {part}.obj")
        dark.append(gap(shell, middle, half, SMALL[0][0], 0.3, corner=8))

    # The touchpads.
    for part, x in (("LeftPadTouch", -105.78), ("RightPadTouch", 105.78)):
        middle, half = (x, 1.34), (11.875, 11.875)
        save(out, part, [swept(middle, half, plate(4.375, 0.8), corner=9, normals=PLATE)], "The touchpad with round corners")
        dark.append(gap(shell, middle, half, 4.375, 0.3, corner=9))

    # The sticks: the ring, the disc in it, and below them the neck on its dome.
    for side, x in (("Left", -STICK_X), ("Right", STICK_X)):
        middle = (x, STICK_Z)
        save(out, f"Joystick-{side}-Ring", [swept(middle, (0, 0), RING, closed=False)], "The round ring of the stick")
        save(out, f"{side}StickTouch", [swept(middle, (0, 0), DISC)], "The disc in the stick's ring")
        save(out, f"{side}StickClick", [swept(middle, (0, 0), NECK, closed=False)], "The neck of the stick and its dome")
        # The gap between the dome and the collar. It lies on the ball's own way, so the dome never comes through it.
        dark.append(swept(middle, (0, 0), [(r, -BALL_Y + ((BALL + 0.1) ** 2 - r ** 2) ** 0.5) for r in (9.3, 8.0)],
                          closed=False, normals=[(0.7, 0.7), (0.7, 0.7)]))

    # The signs engraved in the power button and in the two volume buttons on the top edge.
    for name, count in (("PowerButton", 2), ("VolumeUp", 1), ("VolumeDown", 1)):
        dark.append(engraved(*load(name + ".obj", former), (0, 0, 1), count, least=0.5))

    save(out, "MainBody", [(p[~hole], n[~hole])], "Without the insides of its openings, which are in Openings.obj")
    save(out, "Openings", dark, "The dark openings, the gaps around the caps and the signs on the top edge")

    for name, up in LETTERS.items():
        save(out, name + "-Symbol", [engraved(*load(name + ".obj", former), up, 2)], f"The letters engraved in {name}.obj")

    # The seams, cut out of the shell's front.
    lines = []
    for side in (-1, 1):
        lines.append(LineString(smoothed(SEAM) * [side, 1]).buffer(SEAM_WIDTH / 2, cap_style="flat"))
    seams = [cut_out(p[~hole], n[~hole], line, FRONT) for line in lines]
    save(out, "Seams", seams, "The seams of the shell")


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        raise SystemExit(__doc__)
    main(sys.argv[1], sys.argv[2] if len(sys.argv) == 3 else MODEL)
