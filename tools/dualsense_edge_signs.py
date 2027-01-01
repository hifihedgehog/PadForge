"""Put the signs of the real DualSense Edge on its model.

Usage:
    pip install numpy pillow matplotlib shapely
    python tools/dualsense_edge_signs.py FORMER

FORMER is a folder with the files that this tool changes as they were before
it (the Edge folder of the 3D models at the commit before this tool's). The
new ones go into PadForge.App/3DModels/DualSenseEdge/Edge. A second run over
the same former files writes the same bytes.

Every place and size below was measured in Sony's own pictures of the
controller (playstation.com, 2880 pixels wide, from the front, from behind
and from the top edge) and looked up in a photo. The scale of the picture
from behind comes from the two stop switches, which are 60.0 mm apart on the
model. The model agrees with it to 0.3 mm in every place of the back that
both have.

Decal.png holds the printed signs. Their places in the picture stay where
they are:
  * The signs over create and options and the marks beside the stop switches
    are gray, not white. The rays over create are as wide as the real ones,
    and the third mark is a dot.
  * The symbols on the touchpad are glossy on the real one and catch the
    light, so they are lighter than the pad, the upper rows more than the
    lower ones.
  * The arrows, the four symbols and the two Fn signs are a calm gray.
  * SONY over the port and the muted microphone are dim.
  * L1, L2, R1 and R2 are thin letters, not bold ones.

Decal-Back.obj holds the words on the back as shapes: they are thinner than
the ones the picture had, L B and R B are larger, and SONY has its registered
sign. Decal.obj loses the five plates that carried them.

Body.jpg, StickModule.jpg and Transparent.png hold the colors of the parts,
whose places stay as well:
  * The caps of the sticks are black, not navy, and so are L1, L2, R1 and R2.
  * The front cover is a glossy black, darker than the satin parts. The holes
    of the loudspeaker in it are black, and the face of the PS button stands
    out from it a little.
  * The strip that bends down behind the touchpad is black, and so are the
    thin gaps around create and options.
  * The rings around the sticks are as black as the front cover.
  * The light beside the touchpad is a deep blue, and the button for the
    microphone a dark glass.

FrontCover.obj is the front cover, taken out of MainBody.obj, because a part
is glossy as a whole or not at all. MainBody.obj also loses a slot between
SONY and the release switch, which the real one does not have.
"""
import io
import os
import struct
import sys
import zlib

import numpy as np
import shapely
from PIL import Image, ImageDraw, JpegImagePlugin
from shapely.geometry import LineString, Point, Polygon, box
from shapely.ops import unary_union

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(PROJ_ROOT, "PadForge.App", "3DModels", "DualSenseEdge", "Edge")
FONTS = os.path.join(os.environ.get("WINDIR", "C:/Windows"), "Fonts")
FONT, THIN = os.path.join(FONTS, "segoeui.ttf"), os.path.join(FONTS, "segoeuil.ttf")

SIZE = 2048                 # the pictures' width and height
LIFT = 0.08                 # how far print stands above its part, in mm

# Colors as the view's light has to find them. The page's view shows a face
# that looks at the reader at about its own color, the straight one at 1.3
# times that.
PAD_TOP, PAD_LOW = (134, 136, 143), (92, 94, 101)
SMALL = (140, 148, 158)
MARKS = (126, 136, 148)
KEYS = (156, 158, 168)
FN = (128, 131, 140)
DIM = (80, 84, 92)
RUBBER = (44, 46, 50)       # the rings of the sticks
CAP = (40, 42, 46)
SHOULDER = (36, 38, 42)     # L1, L2, R1 and R2
COVER = (19, 20, 23)
HOLE = (4, 4, 5)
LOGO, LOGO_SIDE = (47, 46, 51), (12, 12, 14)
STRIP = (10, 10, 12)
GAP = (24, 25, 28)
PLATE = (40, 40, 40)        # the back
LIGHT = (12, 66, 232, 242)
MUTE = (80, 83, 88, 236)

# Places in Decal.png, in pixels: left, top, right, bottom.
PAD = (0, 1079, 2048, 1985)
ON_KEYS = ((669, 747, 984, 1042), (200, 566, 496, 861), (1553, 566, 1843, 856), (1083, 745, 1379, 1041),
           (1928, 1755, 2041, 1819), (0, 1022, 112, 1086), (4, 1756, 117, 1820), (115, 1985, 228, 2045))
FN_SIGNS = (136, 44, 442, 159)
SHOULDERS = (("L1", 1787, 250, 1885, 330), ("R1", 1781, 81, 1890, 160), ("L2", 155, 238, 268, 319), ("R2", 334, 240, 459, 321))
ARE_DIM = ((699, 618, 1182, 745), (1183, 646, 1314, 744))       # SONY over the port, the microphone

# The stars on the ring of a stick: how many a turn, how far the first row is
# from the stick's middle, the step from row to row along the rubber, how high
# a star stands, half the width of an arm at its root and at its tip, and how
# wide its slope is. All in mm. An arm points outward, two point inward, each
# to a share of the pitch and of the step.
STARS = dict(turn=35, first=5.39, step=0.50, high=0.085, root=0.155, tip=0.06, slope=0.10)
ARMS = ((0.0, 1.2), (0.43, -0.86), (-0.43, -0.86))

# Where parts of the shell are, in mm. SPARE is the slot that goes: left,
# bottom, right and top seen from the front.
SPARE = (-4.19, -7.72, 4.19, -6.28)
COVER_AT, BACK_AT = (12, 8), (0, -5)            # a point (x, z) on the front cover and one on the back
SPEAKER = (-8.5, 7.5, 8.5, 14.6)                # around the holes of the loudspeaker
RING_BACK = -13                                 # how far back (y) the black of the rings around the sticks goes
SMALL_BUTTONS = ((-41.2, 36.2, -34.0, 44.6), (34.0, 36.2, 41.2, 44.6))          # around create and options

# The words on the back, in mm: left, right, top of the capitals, line they
# stand on. x runs to the right as the back is seen, so it is the model's
# with the other sign. The height is the model's z.
WORDS = (
    ("Sony Interactive Entertainment Inc.", -16.05, 15.33, 1.86, 0.46),
    ("RELEASE", -3.55, 3.59, -13.05, -14.36),
    ("R", -27.47, -26.05, -1.86, -3.86), ("B", -24.80, -23.44, -1.86, -3.86),
    ("L", 22.58, 23.72, -1.98, -3.92), ("B", 24.84, 26.24, -1.98, -3.92),
)
FRAMES = ((-25.62, -22.74, -1.37, -4.33), (24.09, 26.93, -1.52, -4.34))         # around the two B
FRAME_LINE, FRAME_ROUND = 0.19, 0.44
MAKER = (-6.80, 4.26, -1.85, -3.67)                                             # SONY
REGISTERED = (5.60, -2.77, 1.12, 0.14)                                          # its middle, radius and line
REGISTERED_R = (5.17, 6.06, -2.23, -3.32)
MAKER_IN_PICTURE = (802, 491, 1230, 616)
BACK_PLATES = ((576, 334, 1469, 448), (801, 490, 1231, 617), (953, 252, 1199, 324),
               (0, 1922, 113, 2047), (1879, 1922, 1991, 2046))


# ----------------------------------------------------------------------
#  Meshes
# ----------------------------------------------------------------------

def read(path):
    """A mesh as its lines, its corners, its places in the picture (pixels,
    y down), the line of each triangle and the triangles, each as three
    pairs (corner, place)."""
    lines = open(path, encoding="utf-8").read().split("\n")
    v = np.array([[float(x) for x in s.split()[1:4]] for s in lines if s.startswith("v ")])
    t = np.array([[float(x) for x in s.split()[1:3]] for s in lines if s.startswith("vt ")])
    t = np.column_stack([t[:, 0], 1 - t[:, 1]]) * SIZE
    at, f = [], []
    for i, s in enumerate(lines):
        if s.startswith("f "):
            c = [[int(k) - 1 for k in c.split("/")[:2]] for c in s.split()[1:]]
            for k in range(1, len(c) - 1):
                at.append(i)
                f.append([c[0], c[k], c[k + 1]])
    return lines, v, t, np.array(at), np.array(f)


def save(name, points, normal, head):
    """Triangle corners that share one normal, each corner written once."""
    rows = [tuple(r) for r in np.round(np.asarray(points).reshape(-1, 3), 4) + 0.0]
    seen = {}
    faces = [seen.setdefault(r, len(seen) + 1) for r in rows]
    faces = [f for f in zip(faces[0::3], faces[1::3], faces[2::3]) if len(set(f)) == 3]
    with open(os.path.join(MODELS, name), "w", encoding="utf-8", newline="\n") as fh:
        fh.write("".join(f"# {h}\n" for h in head))
        fh.write("".join("v %.4f %.4f %.4f\n" % r for r in seen))
        fh.write("vn %.4f %.4f %.4f\n" % tuple(normal))
        fh.write("g %s\n" % os.path.splitext(name)[0])
        fh.write("".join("f %d//1 %d//1 %d//1\n" % f for f in faces))
    return len(faces)


def parts_of(path):
    """A mesh as it is written: its points, places in the picture and
    normals, each a list of lines, and its faces, each a list of corners
    (point, place, normal) counted from 0."""
    rows, faces = {"v": [], "vt": [], "vn": []}, []
    for s in open(path, encoding="utf-8").read().split("\n"):
        kind = s.split(" ", 1)[0]
        if kind in rows:
            rows[kind].append(s)
        elif kind == "f":
            faces.append([tuple(int(k) - 1 for k in c.split("/")) for c in s.split()[1:]])
    return list(rows.values()), faces


def write(name, rows, faces):
    """Faces with the points, places and normals that they use."""
    used = [sorted({c[i] for f in faces for c in f}) for i in range(3)]
    at = [{k: j + 1 for j, k in enumerate(u)} for u in used]
    with open(os.path.join(MODELS, name), "w", encoding="utf-8", newline="\n") as fh:
        for kind, u in zip(rows, used):
            fh.write("".join(kind[k] + "\n" for k in u))
        fh.write("".join("f " + " ".join("/".join(str(at[i][c[i]]) for i in range(3)) for c in f) + "\n" for f in faces))
    print(f"  {name:15s} {sum(len(f) - 2 for f in faces):,} tris")


def pieces(v, f):
    """Which closed piece each triangle of a mesh belongs to."""
    _, same = np.unique(v.round(3), axis=0, return_inverse=True)
    g = same.reshape(-1)[f[:, :, 0]]
    label = np.arange(g.max() + 1)
    while True:
        low, new = label[g].min(1), label.copy()
        for k in range(3):
            np.minimum.at(new, g[:, k], low)
        new = new[new]
        if (new == label).all():
            return label[g[:, 0]]
        label = new


def normals(v, f):
    p = v[f[:, :, 0]]
    k = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
    return k / np.maximum(np.linalg.norm(k, axis=1, keepdims=True), 1e-12)


def within(v, f, area):
    """The triangles whose middle lies in an area: left, bottom, right, top
    seen from the front."""
    m = v[f[:, :, 0]].mean(1)
    return (m[:, 0] > area[0]) & (m[:, 2] > area[1]) & (m[:, 0] < area[2]) & (m[:, 2] < area[3])


def first(v, f, at, side):
    """The triangle that a line of sight through (x, z) meets first, from the
    front (side -1) or from behind (1)."""
    p = v[f[:, :, 0]]
    a, b, c = p[:, 0], p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]
    d = b[:, 0] * c[:, 2] - b[:, 2] * c[:, 0]
    hx, hz = at[0] - a[:, 0], at[1] - a[:, 2]
    flat = np.abs(d) < 1e-9
    d = np.where(flat, 1, d)
    m, n = (hx * c[:, 2] - hz * c[:, 0]) / d, (b[:, 0] * hz - b[:, 2] * hx) / d
    deep = np.where(flat | (m < 0) | (n < 0) | (m + n > 1), -np.inf, side * (a[:, 1] + m * b[:, 1] + n * c[:, 1]))
    return deep.argmax()


# ----------------------------------------------------------------------
#  The shell
# ----------------------------------------------------------------------

def shell(former):
    """MainBody.obj without the spare slot and without the front cover, which
    becomes a part of its own."""
    path = os.path.join(former, "MainBody.obj")
    _, v, _, at, f = read(path)
    rows, faces = parts_of(path)
    face = np.unique(at, return_inverse=True)[1]                # the face of each triangle
    piece = pieces(v, f)
    n = normals(v, f)

    # The slot: what lies below the back's plate there, and the black square
    # behind its hole.
    plate = first(v, f, BACK_AT, 1)
    high = (v - v[f[plate, 0, 0]]) @ n[plate]
    x, z = v[f[:, :, 0]][..., 0], v[f[:, :, 0]][..., 2]
    inside = (x.min(1) > SPARE[0]) & (z.min(1) > SPARE[1]) & (x.max(1) < SPARE[2]) & (z.max(1) < SPARE[3])
    gone = inside & (piece == piece[plate]) & (high[f[:, :, 0]].min(1) < -0.02)
    square = first(v, f[~gone], ((SPARE[0] + SPARE[2]) / 2, (SPARE[1] + SPARE[3]) / 2), 1)
    gone |= piece == piece[~gone][square]
    out = set(face[gone])

    # The plate goes on over it, between the corners that it has there.
    edges = {(c[k][0], c[(k + 1) % len(c)][0]) for i in out for c in [faces[i]] for k in range(len(c))}
    rim = {a: b for a, b in edges if (b, a) not in edges and min(high[a], high[b]) > -0.02}
    loop = [min(rim)]
    while rim[loop[-1]] != loop[0]:
        loop.append(rim[loop[-1]])
    corner = {c[0]: c for i, q in enumerate(faces) if i not in out for c in q if c[0] in rim}
    spots = {(v[k, 0], v[k, 2]): k for k in loop}
    fill = []
    for t in shapely.constrained_delaunay_triangles(Polygon([(v[k, 0], v[k, 2]) for k in loop])).geoms:
        k = [spots[c] for c in t.exterior.coords[:3]]
        if np.cross(v[k[1]] - v[k[0]], v[k[2]] - v[k[0]])[1] < 0:
            k.reverse()
        fill.append([corner[c] for c in k])

    cover = set(face[piece == piece[first(v, f, COVER_AT, -1)]])
    write("FrontCover.obj", rows, [c for i, c in enumerate(faces) if i in cover])
    write("MainBody.obj", rows, [c for i, c in enumerate(faces) if i not in cover and i not in out] + fill)


# ----------------------------------------------------------------------
#  Shapes
# ----------------------------------------------------------------------

def outlines(rings):
    """Rings as one shape: a ring inside another one is a hole."""
    out = Polygon()
    for r in sorted((Polygon(r).buffer(0) for r in rings if len(r) > 3), key=lambda p: -p.area):
        out = out.difference(r) if out.contains(r.representative_point()) else out.union(r)
    return out


def into(shape, old, new):
    """A shape moved and stretched from one box (left, bottom, right, top)
    into another."""
    kx, ky = (new[2] - new[0]) / (old[2] - old[0]), (new[3] - new[1]) / (old[3] - old[1])
    return shapely.transform(shape, lambda c: (c - [old[0], old[1]]) * [kx, ky] + [new[0], new[1]])


def letters(text, file):
    """A word of a font, and the box that its capitals fill."""
    from matplotlib.font_manager import FontProperties
    from matplotlib.textpath import TextPath
    font = FontProperties(fname=file)
    path = TextPath((0, 0), text, size=100, prop=font)
    capital = TextPath((0, 0), "H", size=100, prop=font).get_extents()
    shape = outlines([np.asarray(r)[:-1] for r in path.to_polygons(closed_only=True)])
    x0, _, x1, _ = shape.bounds
    return shape, (x0, capital.y0, x1, capital.y1)


def word(text, left, right, top, line):
    """A word whose capitals reach from the line to the top."""
    return into(*letters(text, FONT), (left, line, right, top)).simplify(0.004)


def traced(picture, place, left, right, top, line):
    """A sign of the picture as a shape: the line of half opacity around it."""
    from contourpy import contour_generator
    x0, y0, x1, y1 = place
    a = np.pad(picture[y0:y1, x0:x1, 3].astype(float), 1)
    shape = outlines(contour_generator(z=a).lines(127.5))
    x0, y0, x1, y1 = shape.bounds
    return into(shape, (x0, y1, x1, y0), (left, line, right, top)).simplify(0.004)


def on_the_back(picture):
    """Every word on the back as one flat shape, seen from behind."""
    out = [word(*w) for w in WORDS]
    for left, right, top, line in FRAMES:
        r = FRAME_ROUND
        plate = box(left + r, line + r, right - r, top - r).buffer(r, quad_segs=6)
        out.append(plate.difference(plate.buffer(-FRAME_LINE, quad_segs=6)))
    out.append(traced(picture, MAKER_IN_PICTURE, *MAKER))
    x, z, r, wide = REGISTERED
    out.append(Point(x, z).buffer(r, quad_segs=10).difference(Point(x, z).buffer(r - wide, quad_segs=10)))
    out.append(word("R", *REGISTERED_R))
    return unary_union(out)


def laid_on_the_back(shape, former):
    """The words on the back's plate, which is flat."""
    _, v, _, _, f = read(os.path.join(former, "MainBody.obj"))
    p = v[f[:, :, 0]]
    k = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
    n = k / np.maximum(np.linalg.norm(k, axis=1, keepdims=True), 1e-12)
    m = p.mean(1)
    on = (n[:, 1] > 0.95) & (np.abs(m[:, 0]) < 28) & (m[:, 2] < 2) & (m[:, 2] > -15)
    # The plate is by far the largest flat face there.
    share = {}
    for i in np.flatnonzero(on):
        share.setdefault(tuple(np.round([*n[i], p[i, 0] @ n[i]], 2)), []).append(i)
    plate = max(share.values(), key=lambda q: np.linalg.norm(k[q], axis=1).sum())
    c = p[plate].reshape(-1, 3)
    a, b, d = np.linalg.lstsq(np.column_stack([c[:, 0], c[:, 2], np.ones(len(c))]), c[:, 1], rcond=None)[0]
    off = np.abs(c @ [a, 0, b] + d - c[:, 1]).max()
    if off > 0.02:
        raise SystemExit(f"the back's plate is not flat: {off:.3f} mm")
    normal = np.array([-a, 1, -b]) / np.linalg.norm([a, 1, b])
    out = []
    for g in shape.geoms:
        for t in shapely.constrained_delaunay_triangles(g).geoms:
            u = np.array(t.exterior.coords)[:3]
            q = np.column_stack([-u[:, 0], -a * u[:, 0] + b * u[:, 1] + d, u[:, 1]]) + LIFT * normal
            if np.cross(q[1] - q[0], q[2] - q[0]) @ normal < 0:
                q = q[::-1]
            out.append(q)
    return np.array(out), normal


# ----------------------------------------------------------------------
#  The picture of the signs
# ----------------------------------------------------------------------

def paint(a, was, place, rgb):
    """The signs in a place in another color, those that were white. What was
    dark there, the rings of the sticks, stays."""
    x0, y0, x1, y1 = place
    a[y0:y1, x0:x1][was[y0:y1, x0:x1, :3].max(2) > 150, :3] = rgb


def redraw(a, place, shapes, rgb, fine=8):
    """New shapes, in pixels of the picture, in the place of a sign."""
    x0, y0, x1, y1 = place
    im = Image.new("L", ((x1 - x0) * fine, (y1 - y0) * fine), 0)
    d = ImageDraw.Draw(im)
    for s in shapes:
        for ring, ink in [(s.exterior, 255)] + [(r, 0) for r in s.interiors]:
            d.polygon([((x - x0) * fine - 0.5, (y - y0) * fine - 0.5) for x, y in ring.coords], fill=ink)
    a[y0:y1, x0:x1, 3] = np.asarray(im.resize((x1 - x0, y1 - y0), Image.BOX))
    a[y0:y1, x0:x1, :3] = rgb


def placed(v, t, f, place):
    """Where the model's x and z lie in the picture, for the plate that has a
    place in it: a function from mm to pixels, through the plate's own
    triangles."""
    x0, y0, x1, y1 = place
    q = t[f[:, :, 1]]
    on = ((q[..., 0] > x0 - 2) & (q[..., 0] < x1 + 2) & (q[..., 1] > y0 - 2) & (q[..., 1] < y1 + 2)).all(1)
    p, q = v[f[on][:, :, 0]][:, :, [0, 2]], q[on]
    a, e, g = p[:, 0], p[:, 1] - p[:, 0], p[:, 2] - p[:, 0]
    d = e[:, 0] * g[:, 1] - e[:, 1] * g[:, 0]

    def to(points):
        out = []
        for c in np.asarray(points):
            h = c - a
            m, n = (h[:, 0] * g[:, 1] - h[:, 1] * g[:, 0]) / d, (e[:, 0] * h[:, 1] - e[:, 1] * h[:, 0]) / d
            i = np.minimum(np.minimum(m, n), 1 - m - n).argmax()
            out.append(q[i, 0] + m[i] * (q[i, 1] - q[i, 0]) + n[i] * (q[i, 2] - q[i, 0]))
        return np.array(out)
    return to


def small_signs(a, v, t, f):
    """The rays over create, the lines over options and the marks beside the
    two stop switches. All sizes in mm."""
    def line(points, wide):
        return LineString(points).buffer(wide / 2, cap_style="flat")

    def pill(x0, x1, z, high):
        r = high / 2
        return LineString([(x0 + r, z), (x1 - r + 1e-4, z)]).buffer(r, quad_segs=12)

    x, z = -38.11, 46.82            # the top of the middle ray
    rays = [line([(x, z), (x, z - 1.51)], 0.27)]
    rays += [line([(x + s * 1.31, z - 0.69), (x + s * 0.80, z - 1.68)], 0.27) for s in (-1, 1)]
    x, z = 38.20, 46.72             # the middle of the upper line
    bars = [line([(x - 1.06, z - k * 0.785), (x + 1.06, z - k * 0.785)], 0.24) for k in range(3)]
    marks = {}
    for s in (-1, 1):
        x, z = s * 30.0, 35.05      # the middle of the switch's slot
        near = [x - s * 3.46, x - s * 3.46]
        marks[s] = [pill(*sorted((near[0], x - s * (3.46 + wide))), z + up, 0.72)
                    for wide, up in ((3.03, 3.67), (1.50, 0.0), (0.72, -3.30))]
    for place, shapes, rgb in (((0, 1822, 130, 1920), rays, SMALL), ((1915, 1821, 2046, 1918), bars, SMALL),
                               ((0, 16, 130, 443), marks[1], MARKS), ((1915, 15, 2047, 442), marks[-1], MARKS)):
        to = placed(v, t, f, place)
        redraw(a, place, [shapely.transform(s, to) for s in shapes], rgb)


def shoulder_letters(a):
    """L1, L2, R1 and R2 as thin letters, as high as the bold ones were and
    around the same middle. They stand on their head in the picture."""
    for text, x0, y0, x1, y1 in SHOULDERS:
        shape, box = letters(text, THIN)
        half = (box[2] - box[0]) / (box[3] - box[1]) * (y1 - y0) / 2
        shape = into(shape, box, ((x0 + x1) / 2 + half, y0, (x0 + x1) / 2 - half, y1))
        redraw(a, (x0 - 2, y0 - 2, x1 + 2, y1 + 2), shape.geoms, (0, 0, 0))


def starred(a, former, part, fine=2):
    """The stars on the ring of a stick, as light from above shows them. The
    picture has the ring laid flat, seen from the front."""
    _, v, t, _, f = read(os.path.join(former, part))
    q = f.reshape(-1, 2)
    p, u = v[q[:, 0]], t[q[:, 1]]
    x, y = (u.min(0) + u.max(0)) / 2
    mid = (p.min(0) + p.max(0)) / 2
    # The ring's section, from its inner edge to its outer one: pixels from
    # the middle, mm from the middle, mm along the rubber.
    rows = np.column_stack([np.hypot(u[:, 0] - x, u[:, 1] - y), np.hypot(p[:, 0] - mid[0], p[:, 2] - mid[2]), p[:, 1]])
    rows = rows[np.argsort(rows[:, 0], kind="stable")]
    rows = np.array([r.mean(0) for r in np.split(rows, np.flatnonzero(np.diff(rows[:, 0]) > 2) + 1)])
    k, r = rows[:, 0], rows[:, 1]
    along = np.r_[0, np.cumsum(np.hypot(np.diff(r), np.diff(rows[:, 2])))]

    n = int(k[-1]) + 3
    x0, y0 = int(round(x)) - n, int(round(y)) - n
    c = (np.arange(2 * n * fine) + 0.5) / fine
    dx, up = np.meshgrid(c + x0 - x, y - y0 - c)
    far = np.maximum(np.hypot(dx, up), 1)
    s, rad, turn = np.interp(far, k, along), np.interp(far, k, r), np.arctan2(dx, up)
    on = (far > k[0] - 2) & (far < k[-1] + 2)

    pitch = 2 * np.pi / STARS["turn"]
    first, step = np.interp(STARS["first"], r, along), STARS["step"]
    high = np.zeros(far.shape)
    for i in range(int((along[-1] - first) / step) + 3):
        at = on & (np.abs(s - first - i * step) < 1.5 * step)
        px = ((turn[at] / pitch - 0.5 * (i % 2) + 0.5) % 1 - 0.5) * pitch * rad[at]
        py = s[at] - first - i * step
        for ex, ey in ARMS:
            ax, ay = ex * pitch * rad[at], ey * step
            g = np.clip((px * ax + py * ay) / (ax * ax + ay * ay), 0, 1)
            d = STARS["root"] * (1 - g) + STARS["tip"] * g - np.hypot(px - g * ax, py - g * ay)
            d = np.clip(d / STARS["slope"], 0, 1)
            high[at] = np.maximum(high[at], (1 - 0.6 * g) * d * d * (3 - 2 * d))

    # How steeply the rubber climbs toward the top of the ring: mm a mm.
    down, right = np.gradient(high * STARS["high"] * fine)
    out = (right * dx - down * up) / far / np.interp(far, (k[1:] + k[:-1]) / 2, np.diff(along) / np.diff(k))
    side = (right * up + down * dx) / rad
    slope = (out * up - side * dx) / far
    light = 1 - 0.34 * np.tanh(1.5 * slope) + 0.30 * (high - 0.42)
    light = light.reshape(2 * n, fine, 2 * n, fine).mean((1, 3))
    light = np.round(light / 0.075) * 0.075         # few steps keep the file small
    on = on.reshape(2 * n, fine, 2 * n, fine).all((1, 3))
    left, top = max(0, -x0), max(0, -y0)
    q = a[y0 + top:y0 + 2 * n, x0 + left:x0 + 2 * n]
    light, on = (m[top:top + q.shape[0], left:left + q.shape[1]] for m in (light, on))
    on = on & (q[..., 3] > 0)
    q[on, :3] = np.clip(np.array(RUBBER) * light[on][:, None] + 0.5, 0, 255).astype(np.uint8)


def signs(former):
    was = np.array(Image.open(os.path.join(former, "Decal.png")).convert("RGBA"))
    a = was.copy()
    _, v, t, _, f = read(os.path.join(former, "Decal.obj"))

    # The touchpad's symbols, row by row down the pad. The signs of the up and
    # the down button lie in the corners of its place and come after it.
    x0, y0, x1, y1 = PAD
    k = np.linspace(0, 1, y1 - y0)[:, None, None]
    a[y0:y1, x0:x1, :3] = np.round(np.array(PAD_TOP) * (1 - k) + np.array(PAD_LOW) * k)
    for place in ON_KEYS:
        paint(a, was, place, KEYS)
    paint(a, was, FN_SIGNS, FN)
    for place in ARE_DIM:
        paint(a, was, place, DIM)
    small_signs(a, v, t, f)
    shoulder_letters(a)
    for part in ("Decal-Joystick-Left-Ring.obj", "Decal-Joystick-Right-Ring.obj"):
        starred(a, former, part)
    for x0, y0, x1, y1 in BACK_PLATES:
        a[y0:y1, x0:x1] = 0
    return a


# ----------------------------------------------------------------------
#  The colors of the parts
# ----------------------------------------------------------------------

def filled(t, f, more=2):
    """The place of some triangles in a picture, and so many pixels around
    it."""
    im = Image.new("L", (SIZE, SIZE), 0)
    d = ImageDraw.Draw(im)
    for q in t[f[:, :, 1]]:
        p = [(x - 0.5, y - 0.5) for x, y in q]
        d.polygon(p, fill=255, outline=255)
        if more:
            d.line(p + p[:1], fill=255, width=more)
    return np.array(im) > 0


def cut(v, t, f, area):
    """The part of some triangles that lies in an area, as places in the
    picture and triangles for `filled`."""
    places, faces = [], []
    for i in np.flatnonzero((v[f[:, :, 0]][..., 0].max(1) > area[0]) & (v[f[:, :, 0]][..., 0].min(1) < area[2])
                            & (v[f[:, :, 0]][..., 2].max(1) > area[1]) & (v[f[:, :, 0]][..., 2].min(1) < area[3])):
        p, q = v[f[i, :, 0]][:, [0, 2]], t[f[i, :, 1]]
        g = Polygon(p).intersection(box(*area))
        if g.geom_type != "Polygon" or g.is_empty:
            continue
        c = np.array(g.exterior.coords)[:-1]
        m = np.linalg.solve(np.vstack([p.T, np.ones(3)]), np.vstack([c.T, np.ones(len(c))])).T @ q
        faces += [[(0, len(places)), (0, len(places) + k), (0, len(places) + k + 1)] for k in range(1, len(m) - 1)]
        places += list(m)
    return np.array(places), np.array(faces)


def upward(path, low):
    """How far up a part looks in every pixel of its place in the picture, by
    the normals at its corners: -1 where it does not lie. Only what stands
    higher than `low` and does not look back."""
    rows, faces = parts_of(path)
    v, t, n = ([[float(x) for x in s.split()[1:]] for s in r] for r in rows)
    out, deep = np.full((SIZE, SIZE), -1.0), np.full((SIZE, SIZE), -np.inf)
    for c in [(c[0], *c[i:i + 2]) for c in faces for i in range(1, len(c) - 1)]:
        p, k = np.array([v[q[0]] for q in c]), np.array([n[q[2]] for q in c])
        if p[:, 2].min() < low or k[:, 1].max() > 0.1 or k[:, 2].min() < -0.1:
            continue
        u = np.array([[t[q[1]][0], 1 - t[q[1]][1]] for q in c]) * SIZE - 0.5
        x0, y0 = np.maximum(np.floor(u.min(0)).astype(int) - 2, 0)
        x1, y1 = np.minimum(np.ceil(u.max(0)).astype(int) + 3, SIZE)
        d = (u[1, 0] - u[0, 0]) * (u[2, 1] - u[0, 1]) - (u[1, 1] - u[0, 1]) * (u[2, 0] - u[0, 0])
        if abs(d) < 1e-6:
            continue
        x, y = np.meshgrid(np.arange(x0, x1) - u[0, 0], np.arange(y0, y1) - u[0, 1])
        a = (x * (u[2, 1] - u[0, 1]) - y * (u[2, 0] - u[0, 0])) / d
        b = (y * (u[1, 0] - u[0, 0]) - x * (u[1, 1] - u[0, 1])) / d
        # How deep a pixel lies inside, in pixels: a pixel belongs to the
        # triangle in which it lies deepest, and 2 pixels around the part
        # belong to it too.
        side = np.linalg.norm(u - np.roll(u, 1, 0), axis=1)
        inside = np.minimum(np.minimum(a / side[0], b / side[1]), (1 - a - b) / side[2]) * abs(d)
        at = (inside > -2) & (inside > deep[y0:y1, x0:x1])
        up = k[0, 2] + np.clip(a, 0, 1) * (k[1, 2] - k[0, 2]) + np.clip(b, 0, 1) * (k[2, 2] - k[0, 2])
        out[y0:y1, x0:x1][at], deep[y0:y1, x0:x1][at] = up[at], inside[at]
    return out


def body(former):
    """The black parts of the shell, each in its own black. What a part has
    in light and dark stays."""
    im = Image.open(os.path.join(former, "Body.jpg"))
    old = np.asarray(im.convert("RGB")).astype(float)
    light, new = old @ [0.299, 0.587, 0.114], old.copy()

    def tone(on, rgb, base=None):
        new[on] = np.array(rgb) * np.clip(light[on] / (base or np.median(light[on])), 0, 1.3)[:, None]

    for part in ("L1", "R1", "Shoulder-Left-Trigger", "Shoulder-Right-Trigger"):
        _, v, t, _, f = read(os.path.join(former, part + ".obj"))
        # Their blue runs a little over the edge of their place.
        tone(filled(t, f) | (filled(t, f, 12) & (old[..., 2] - old[..., 0] > 4)), SHOULDER, 61)
    # The strip begins where the touchpad bends back.
    k = np.clip((upward(os.path.join(former, "Touchpad.obj"), 45) - 0.25) / 0.3, 0, 1)
    k = (k * k * (3 - 2 * k))[..., None]
    new = new * (1 - k) + np.array(STRIP) * k
    _, v, t, _, f = read(os.path.join(former, "Special.obj"))
    face = normals(v, f)[:, 1] < -0.8
    tone(filled(t, f[~face]), LOGO_SIDE)
    tone(filled(t, f[face]), LOGO)

    _, v, t, _, f = read(os.path.join(former, "MainBody.obj"))
    n, piece = normals(v, f), pieces(v, f)
    cover = piece == piece[first(v, f, COVER_AT, -1)]
    tone(filled(t, f[cover]), COVER, 39)
    front = v[f[:, :, 0]][..., 1].mean(1) < -20
    new[filled(t, f[within(v, f, SPEAKER) & front & cover & (np.abs(n[:, 1]) < 0.5)], 1)] = HOLE
    new[filled(*cut(v, t, f[front & ~cover & (n[:, 1] < -0.9)], SPEAKER), 1)] = HOLE
    for area in SMALL_BUTTONS:
        y = v[f[:, :, 0]][..., 1]
        new[filled(t, f[within(v, f, area) & (np.abs(n[:, 1]) < 0.5) & (y.mean(1) < -21) & ~cover], 1)] = GAP
    # What the slot on the back left in the picture.
    plate = first(v, f, BACK_AT, 1)
    level = (np.abs((v[f[:, :, 0]] - v[f[plate, 0, 0]]) @ n[plate]) < 0.02).all(1)
    near = level & within(v, f, (SPARE[0] - 3, SPARE[1] - 3, SPARE[2] + 3, SPARE[3] + 3)) & (piece == piece[plate])
    p, q = v[f[near][:, :, 0]].reshape(-1, 3), t[f[near][:, :, 1]].reshape(-1, 2)
    to = np.linalg.lstsq(np.column_stack([p[:, 0], p[:, 2], np.ones(len(p))]), q, rcond=None)[0]
    spots = np.array([(x, z, 1) for x in SPARE[::2] for z in SPARE[1::2]]) @ to
    x0, y0, x1, y1 = np.r_[np.floor(spots.min(0)) - 1, np.ceil(spots.max(0)) + 1].astype(int)
    new[y0:y1, x0:x1] = PLATE
    return new, im


def sticks(former):
    """The caps of the sticks in black, which were navy in their picture, and
    the rings around them."""
    im = Image.open(os.path.join(former, "StickModule.jpg"))
    old = np.asarray(im.convert("RGB")).astype(float)
    light = old @ [0.299, 0.587, 0.114]
    navy = np.clip((old[..., 2] - old[..., 0] - 4) / 6, 0, 1)[..., None]
    new = old * (1 - navy) + np.array(CAP) * np.clip(light / 58, 0, 1.3)[..., None] * navy
    for part in ("StickHousingL.obj", "StickHousingR.obj"):
        _, v, t, _, f = read(os.path.join(former, part))
        piece = pieces(v, f)
        on = filled(t, f[(piece == np.bincount(piece).argmax()) & (v[f[:, :, 0]][..., 1].mean(1) < RING_BACK)])
        new[on] = np.array(COVER) * np.clip(light[on] / 36, 0, 1.3)[:, None]
    return new, im


def clear(former):
    """The light beside the touchpad and the button for the microphone."""
    a = np.array(Image.open(os.path.join(former, "Transparent.png")).convert("RGBA"))
    _, v, t, _, f = read(os.path.join(former, "Transparent.obj"))
    piece = pieces(v, f)
    for k in np.unique(piece):
        # The two strips of light are the pieces that reach up beside the pad.
        p = v[f[piece == k][:, :, 0]]
        if 27 < np.abs(p[..., 0]).min() and np.abs(p[..., 0]).max() < 35.5 and p[..., 2].max() > 45:
            a[filled(t, f[piece == k])] = LIGHT
    _, _, t, _, f = read(os.path.join(former, "MuteButton.obj"))
    a[filled(t, f)] = MUTE
    return a


def save_jpeg(name, new, like):
    """A picture written with the tables of the one it came from."""
    b = io.BytesIO()
    Image.fromarray(np.clip(new + 0.5, 0, 255).astype(np.uint8)).save(
        b, "JPEG", qtables=like.quantization, subsampling=JpegImagePlugin.get_sampling(like), progressive=True, optimize=True)
    with open(os.path.join(MODELS, name), "wb") as fh:
        fh.write(b.getvalue())
    print(f"  {name:15s} {len(b.getvalue()):,} bytes")


def save_png(name, a):
    """A picture with or without the filters of a PNG, whichever is smaller."""
    b = io.BytesIO()
    Image.fromarray(a, "RGBA").save(b, "PNG", optimize=True)
    out = b"\x89PNG\r\n\x1a\n"
    for kind, data in ((b"IHDR", struct.pack(">IIBBBBB", a.shape[1], a.shape[0], 8, 6, 0, 0, 0)),
                       (b"IDAT", zlib.compress(b"".join(b"\0" + r.tobytes() for r in a), 9)), (b"IEND", b"")):
        out += struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))
    out = min(b.getvalue(), out, key=len)
    with open(os.path.join(MODELS, name), "wb") as fh:
        fh.write(out)
    print(f"  {name:15s} {len(out):,} bytes")


# ----------------------------------------------------------------------

def main():
    if len(sys.argv) != 2:
        raise SystemExit(__doc__)
    former = sys.argv[1]
    credit = "DualSense Edge: the signs of the real one, by tools/dualsense_edge_signs.py"

    before = np.array(Image.open(os.path.join(former, "Decal.png")).convert("RGBA"))
    shape = on_the_back(before)
    points, normal = laid_on_the_back(shape, former)
    count = save("Decal-Back.obj", points, normal, ["Decal-Back.obj", credit])
    x0, z0, x1, z1 = shape.bounds
    print(f"  Decal-Back.obj  {x1 - x0:.2f} x {z1 - z0:.2f} mm  {shape.area:.2f} mm2  {count:,} tris")

    lines, _, t, at, f = read(os.path.join(former, "Decal.obj"))
    q = t[f[:, :, 1]]
    gone = np.zeros(len(f), bool)
    for x0, y0, x1, y1 in BACK_PLATES:
        gone |= ((q[..., 0] > x0 - 2) & (q[..., 0] < x1 + 2) & (q[..., 1] > y0 - 2) & (q[..., 1] < y1 + 2)).all(1)
    out = set(at[gone])
    with open(os.path.join(MODELS, "Decal.obj"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write("\n".join(s for i, s in enumerate(lines) if i not in out))
    print(f"  Decal.obj       {gone.sum()} tris fewer")

    save_png("Decal.png", signs(former))
    save_png("Transparent.png", clear(former))
    save_jpeg("Body.jpg", *body(former))
    save_jpeg("StickModule.jpg", *sticks(former))
    shell(former)


if __name__ == "__main__":
    main()
