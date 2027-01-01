"""Put the printed signs and the engraved letters on the 2026 Steam Controller.

Usage:
    pip install numpy pymupdf shapely
    python tools/steam_controller_2026_signs.py
    (reads ../SteamControllerHardware/steam_controller_reference_20260429.pdf,
     or SC2026_PDF)

Run it after steam_controller_2026_mesh.py and steam_controller_2026_pads.py,
which write the meshes it works on.

Why the drawing. Valve's CAD is the bare plastic. The A, B, X and Y
letters, the Steam logo, the View and Menu icons and the three dots of the
Quick Access button are print, and the solid has no face for any of them.
It also leaves out L1, R1, L2 and R2, which are engraved on the real
buttons, though it does carry R4, L4, R5 and L5. The reference drawing
beside the CAD shows all of them as outlines at twice their size, so shape,
size and place come from Valve.

Registration. Nothing about the sheet is typed in but the two boxes a view
lies in. Each view's outline is laid over the meshes' own bounds, and the
tool stops when the two sizes differ.

Print. A sign is cut out of its own button's mesh: each triangle of the cap
is clipped to the outline, and the pieces are raised 0.08 mm along the
surface normals. The sign follows the cap's curve that way, it is shaded
like the cap, and no facet can break through it. The print on the
DualShock 4 model stands 0.07 to 0.08 mm above its parts.

Engraving. L1, R1, L2 and R2 are cut into the buttons' meshes, 0.3 mm deep
as the rear letters are in Valve's CAD. The view casts no shadows, and a
groove in its button's own color hardly shows there. So the inside of each
of the eight engravings, floor and walls, is written once more as a part of
its own, 0.02 mm inside the groove. The model paints those parts dark, which
is how the letters look on the real buttons. The walls belong to it because
the page looks at L1, R1, L2 and R2 from low in front, where the near wall
hides most of the floor.

The VALVE plate. The back of the real shell has a black plate with VALVE
left out of it. The CAD and the drawing's back view do not show it. Its
lettering and proportions are the logo in the drawing's title block, whose
frame is 3.54 times as wide as it is high, and so is the plate. Its size
and place were measured on Valve's picture of the back
(store.steampowered.com/hardware/steamcontroller) through a camera fitted
to the seven screw holes and the three contacts, whose places the CAD
gives. The fit missed none of the ten by more than 0.3 mm. The approval
marks under the plate are too faint in that picture to be read and are
left out.

Idempotent: a rerun writes the same signs, and a button whose letters are
cut already is left alone.
"""
import os

import numpy as np
import shapely
from shapely.geometry import LineString, Polygon
from shapely.ops import unary_union

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(PROJ_ROOT, "PadForge.App", "3DModels", "SteamController2")
PDF = os.environ.get("SC2026_PDF", os.path.join(
    os.path.dirname(PROJ_ROOT), "SteamControllerHardware",
    "steam_controller_reference_20260429.pdf"))

MM = 72 / 25.4 * 2          # sheet points for one millimeter: the scale is 2 to 1
LIFT = 0.08                 # how far print stands above its part, in mm
DEPTH = 0.30                # how deep the letters are engraved, in mm
HAIR = 0.02                 # how far a groove's dark inside stands off its walls and floor, in mm
CLOSE = 0.05 / MM           # half a line's width while outlines are closed, in mm
FINE = 0.005                # how far a simplified outline may stray, in mm

# A view of the model: the two axes across the picture, the direction the
# viewer stands in, and the box it fills on the sheet (points, y down).
# The model's front is -Y and its top edge is +Z.
FRONT = dict(page=0, axes=((1, 0, 0), (0, 0, 1)), viewer=(0, -1, 0), box=(450, 500, 1380, 1160))
ABOVE = dict(page=1, axes=((-1, 0, 0), (0, -1, 0)), viewer=(0, 0, 1), box=(630, 276, 1550, 655))
BEHIND = dict(axes=((-1, 0, 0), (0, 0, 1)), viewer=(0, 1, 0))

# The printed sign -> the part it sits on.
PRINT = {
    "B1-Symbol.obj": "B1.obj", "B2-Symbol.obj": "B2.obj",
    "B3-Symbol.obj": "B3.obj", "B4-Symbol.obj": "B4.obj",
    "SpecialIcon.obj": "Special.obj",
    "BackIcon.obj": "Back.obj", "StartIcon.obj": "Start.obj",
    "ThreeDotsIcon.obj": "ThreeDots.obj",
}
ENGRAVED = ("L1.obj", "R1.obj", "Shoulder-Left-Trigger.obj", "Shoulder-Right-Trigger.obj")
IN_THE_CAD = ("R4.obj", "L4.obj", "R5.obj", "L5.obj")      # engraved in Valve's solid already

# The logo in the title block (points, y down) and the plate on the back.
LOGO_BOX = (2125, 1400, 2230.2, 1440)
PLATE_WIDTH = 28.1
PLATE_MIDDLE_Z = -49.35

NOTE = "Its letters were cut in by tools/steam_controller_2026_signs.py"


# ----------------------------------------------------------------------
#  Meshes
# ----------------------------------------------------------------------

def load(name, folder=MODELS):
    """A mesh as triangle corners: positions and normals, both (n, 3, 3)."""
    v, vn, at, nat, head = [], [], [], [], []
    with open(os.path.join(folder, name), encoding="utf-8") as fh:
        for line in fh:
            if line.startswith("v "):
                v.append([float(x) for x in line.split()[1:4]])
            elif line.startswith("vn "):
                vn.append([float(x) for x in line.split()[1:4]])
            elif line.startswith("f "):
                corners = [tok.split("/") for tok in line.split()[1:]]
                at.append([int(c[0]) - 1 for c in corners])
                nat.append([int(c[2]) - 1 for c in corners])
            elif line.startswith("#"):
                head.append(line[1:].strip())
    return np.array(v)[np.array(at)], np.array(vn)[np.array(nat)], head


def save(name, points, normals, head, folder=MODELS):
    """Write triangle corners the way steam_controller_2026_mesh.py does,
    with each corner that occurs twice written once."""
    p = points.reshape(-1, 3)
    n = normals.reshape(-1, 3)
    n = n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-12)
    rows = np.round(np.column_stack([p, n]), 4) + 0.0
    seen, faces, corners = {}, [], []
    for r in map(tuple, rows):
        if r not in seen:
            seen[r] = len(corners) + 1
            corners.append(r)
        faces.append(seen[r])
    faces = [f for f in zip(faces[0::3], faces[1::3], faces[2::3]) if len(set(f)) == 3]
    with open(os.path.join(folder, name), "w", encoding="utf-8", newline="\n") as fh:
        for h in head:
            fh.write(f"# {h}\n")
        for c in corners:
            fh.write("v %.4f %.4f %.4f\n" % c[:3])
        for c in corners:
            fh.write("vn %.4f %.4f %.4f\n" % c[3:])
        fh.write("g %s\n" % os.path.splitext(name)[0])
        for f in faces:
            fh.write("f %d//%d %d//%d %d//%d\n" % (f[0], f[0], f[1], f[1], f[2], f[2]))
    return len(faces)


def across(points, view):
    """Where points lie in a view's picture."""
    return points @ np.array(view["axes"], float).T


# ----------------------------------------------------------------------
#  Outlines out of the drawing
# ----------------------------------------------------------------------

def strokes(page, box):
    """The black 1.44 pt lines inside a box, y counted upward. That pass is
    the real edge geometry. The thin gray one is surface topology and the
    dashed one is dimensioning, as steam_controller_2026_mesh.py has it."""
    top = page.rect.height
    out = []
    for d in page.get_drawings():
        color, width = d.get("color"), d.get("width") or 0
        if color is None or max(color) > 0.15 or abs(width - 1.44) > 0.2:
            continue
        if d.get("dashes") not in (None, "", "[] 0"):
            continue
        for item in d["items"]:
            if item[0] == "l":
                q = np.array([[p.x, p.y] for p in item[1:3]])
            elif item[0] == "c":
                a, b, c, e = (np.array([p.x, p.y]) for p in item[1:5])
                t = np.linspace(0, 1, 13)[:, None]
                q = ((1 - t) ** 3 * a + 3 * (1 - t) ** 2 * t * b
                     + 3 * (1 - t) * t * t * c + t ** 3 * e)
            else:
                raise SystemExit(f"the drawing has a line of a new kind: {item[0]}")
            if (q >= box[:2]).all() and (q <= box[2:]).all():
                out.append(np.column_stack([q[:, 0], top - q[:, 1]]))
    return out


def register(sheet, view):
    """The view's lines in model millimeters: its outline on the sheet laid
    over the outline of the meshes."""
    lines = strokes(sheet[view["page"]], view["box"])
    pts = np.concatenate(lines)
    model = np.concatenate([across(load(n)[0].reshape(-1, 3), view) for n in (
        "MainBody.obj", "L1.obj", "R1.obj", "Joystick-Left-Ring.obj", "Joystick-Right-Ring.obj",
        "Shoulder-Left-Trigger.obj", "Shoulder-Right-Trigger.obj")])
    lo, hi = model.min(0), model.max(0)
    off = np.abs(np.ptp(pts, axis=0) / MM - (hi - lo)).max()
    if off > 0.05:
        raise SystemExit(f"the sheet's view and the meshes differ by {off:.2f} mm")
    middle = (pts.min(0) + pts.max(0)) / 2 / MM - (lo + hi) / 2
    return [q / MM - middle for q in lines]


def loops(lines):
    """Every closed outline among some lines, as (its outer edge, its inner
    edge). The drawing gives an engraved letter's rim and, where it shows,
    its foot, a few hundredths of a millimeter apart, and leaves small gaps
    where the two meet. Lines a hundredth of a millimeter wide close the
    gaps, and the two edges of what they enclose are the rim either way:
    the outer edge around a letter and the inner edge around a counter."""
    thick = unary_union([LineString(q).buffer(CLOSE, cap_style="square", join_style="mitre")
                         for q in lines if np.ptp(q, axis=0).max() > 1e-6])
    out = []
    for part in getattr(thick, "geoms", [thick]):
        inside = sorted((Polygon(r) for r in part.interiors), key=lambda p: -p.area)
        if not inside or inside[0].area < 0.05:
            continue
        out.append((Polygon(part.exterior).buffer(-CLOSE, join_style="mitre"),
                    inside[0].buffer(CLOSE, join_style="mitre")))
    return out


def filled(found):
    """What the ink covers: an outline inside another one is a hole, and one
    inside that hole is ink again, the way the disc in the Steam logo is."""
    found = sorted(found, key=lambda lo: -lo[0].area)
    area = Polygon()
    for i, (outer, inner) in enumerate(found):
        depth = sum(big.contains(outer.representative_point()) for big, _ in found[:i])
        area = area.difference(inner) if depth % 2 else area.union(outer)
    return area.simplify(FINE)


def on_part(lines, part, view, largest=None):
    """The sign the drawing shows on a part: the lines within the part's own
    picture, clear of its edge."""
    p, _, _ = load(part)
    flat = shapely.polygons(across(p, view))
    ground = shapely.union_all(shapely.buffer(flat[shapely.area(flat) > 1e-9], 1e-4)).buffer(-0.15)
    shapely.prepare(ground)
    found = loops([q for q in lines if ground.contains(LineString(q))])
    if largest is not None:
        found = [f for f in found if max(np.subtract(f[0].bounds[2:], f[0].bounds[:2])) < largest]
    return filled(found)


# ----------------------------------------------------------------------
#  Cutting
# ----------------------------------------------------------------------

def facing(points, normals, view, area):
    """The triangles that face the viewer and lie under an area."""
    viewer = np.array(view["viewer"], float)
    fn = np.cross(points[:, 1] - points[:, 0], points[:, 2] - points[:, 0])
    fn /= np.maximum(np.linalg.norm(fn, axis=1, keepdims=True), 1e-12)
    toward = np.sign(np.einsum("ij,ij->i", fn, normals.mean(axis=1))) * (fn @ viewer)
    flat = across(points, view)
    x0, y0, x1, y1 = area.bounds
    near = ((flat[..., 0].max(1) > x0) & (flat[..., 0].min(1) < x1)
            & (flat[..., 1].max(1) > y0) & (flat[..., 1].min(1) < y1))
    shapely.prepare(area)
    return [i for i in np.nonzero(near & (toward > 0.3))[0]
            if area.intersects(Polygon(flat[i]))]


def triangles(shape):
    """A flat shape as triangles over its own corners."""
    for g in getattr(shape, "geoms", [shape]):
        if g.geom_type == "Polygon" and g.area > 1e-10:
            for t in shapely.constrained_delaunay_triangles(g).geoms:
                yield np.array(t.exterior.coords)[:3]


def lifted(flat, points, normals, view):
    """Bring points of a view's picture back onto one triangle: positions on
    it, and its corners' normals blended."""
    a, b, c = across(points, view)
    m = np.array([[a[0] - c[0], b[0] - c[0]], [a[1] - c[1], b[1] - c[1]]])
    w = np.linalg.solve(m, (np.asarray(flat) - c).T).T
    w = np.column_stack([w, 1 - w.sum(1)])
    n = w @ normals
    return w @ points, n / np.linalg.norm(n, axis=1, keepdims=True)


def wound(p, n):
    """The same triangle, turned so that its front is where its normals point."""
    if np.dot(np.cross(p[1] - p[0], p[2] - p[0]), n.sum(0)) < 0:
        return p[::-1], n[::-1]
    return p, n


def covered(tris, area, view, what):
    """The pieces have to cover the outline once: less means it hangs over
    an edge, more means it lies on two layers of the mesh."""
    flat = across(np.array(tris), view)
    share = shapely.area(shapely.polygons(flat)).sum() / area.area
    if abs(share - 1) > 0.005:
        raise SystemExit(f"{what}: its pieces cover {share:.1%} of the outline")


def printed(part, area, view, what, folder=MODELS):
    """A sign cut out of a part's surface and raised along the surface's
    normals. Pieces thinner than the file's four decimals are left out,
    since rounding would turn them over."""
    p, n, _ = load(part, folder)
    pts, nrm = [], []
    for i in facing(p, n, view, area):
        for t in triangles(area.intersection(Polygon(across(p[i], view)))):
            q, m = wound(*lifted(t, p[i], n[i], view))
            longest = max(np.linalg.norm(q[a] - q[b]) for a, b in ((0, 1), (1, 2), (2, 0)))
            if np.linalg.norm(np.cross(q[1] - q[0], q[2] - q[0])) > 2e-4 * longest:
                pts.append(q)
                nrm.append(m)
    covered(pts, area, view, what)
    pts, nrm = np.array(pts), np.array(nrm)
    return pts + LIFT * nrm, nrm


def engraved(points, normals, area, view, what):
    """A part's mesh with an area sunk into it: the surface around the
    outline, the same surface lower down inside it, and a wall between."""
    down = -DEPTH * np.array(view["viewer"], float)
    edge = area.boundary
    shapely.prepare(edge)
    hit = facing(points, normals, view, area)
    keep = np.ones(len(points), bool)
    keep[hit] = False
    pts, nrm, floor = [], [], []

    def add(q, m):
        q, m = wound(np.asarray(q), np.asarray(m))
        pts.append(q)
        nrm.append(m)

    for i in hit:
        flat = Polygon(across(points[i], view))
        for t in triangles(flat.difference(area)):
            add(*lifted(t, points[i], normals[i], view))
        inside = flat.intersection(area)
        for t in triangles(inside):
            q, m = lifted(t, points[i], normals[i], view)
            add(q + down, m)
            floor.append(q)
        for g in getattr(inside, "geoms", [inside]):
            if g.geom_type != "Polygon":
                continue
            g = shapely.geometry.polygon.orient(g)
            for ring in (g.exterior, *g.interiors):
                c = np.array(ring.coords)
                for a, b in zip(c[:-1], c[1:]):
                    if np.linalg.norm(b - a) < 1e-7 or edge.distance(shapely.Point((a + b) / 2)) > 1e-6:
                        continue
                    # The area lies to the left of an edge, so the wall looks left.
                    left = np.array([a[1] - b[1], b[0] - a[0]]) / np.linalg.norm(b - a)
                    m = np.tile(left @ np.array(view["axes"], float), (3, 1))
                    (qa, qb), _ = lifted([a, b], points[i], normals[i], view)
                    add([qa, qb, qb + down], m)
                    add([qa, qb + down, qa + down], m)
    covered(floor, area, view, what)
    return np.concatenate([points[keep], pts]), np.concatenate([normals[keep], nrm])


EDGES = ((0, 1), (1, 2), (2, 0))


def neighbors(points):
    """Each triangle's corners as numbers of places, and the triangles that
    share an edge."""
    places, beside = {}, {}
    at = np.array([[places.setdefault(tuple(c), len(places)) for c in t] for t in points])
    for i, t in enumerate(at):
        for a, b in EDGES:
            beside.setdefault(frozenset((t[a], t[b])), []).append(i)
    return at, beside


def floors_under(points, normals, area, view):
    """The bottom of the letters that were cut here: what faces the viewer
    under their outline."""
    floors = np.zeros(len(points), bool)
    for i in facing(points, normals, view, area):
        floors[i] = area.contains(shapely.Point(across(points[i], view).mean(0)))
    return floors


def floors_in_the_cad(points, normals, what):
    """The bottom of the two letters Valve engraved in a part.

    A CAD face comes out of the tessellation as triangles that share corners
    and normals. A letter's floor is the face whose neighbors, the walls,
    stand up from it. The button's own face and the islands in R and 4 have
    walls that go down."""
    at, beside = neighbors(points)
    corners, face = {}, []

    def root(c):
        while face[c] != c:
            c = face[c]
        return c

    for t, m in zip(points, normals):
        ids = []
        for corner in zip(map(tuple, t), map(tuple, m)):
            c = corners.setdefault(corner, len(corners))
            if c == len(face):
                face.append(c)
            ids.append(root(c))
        for c in ids:
            face[root(c)] = root(ids[0])
    of = np.array([root(corners[tuple(t[0]), tuple(m[0])]) for t, m in zip(points, normals)])

    size = np.linalg.norm(np.cross(points[:, 1] - points[:, 0], points[:, 2] - points[:, 0]), axis=1) / 2
    floors, count = np.zeros(len(points), bool), 0
    for f in np.unique(of):
        mine = of == f
        if size[mine].sum() < 1:
            continue
        rise = [(points[j, k] - points[i, a]) @ normals[i, a]
                for i in np.nonzero(mine)[0] for a, b in EDGES
                for j in beside[frozenset((at[i, a], at[i, b]))] if of[j] != f
                for k in range(3) if at[j, k] not in (at[i, a], at[i, b])]
        if rise and np.mean(rise) > 0.05:
            floors |= mine
            count += 1
    if count != 2:
        raise SystemExit(f"{what}: {count} engraved characters found, not two")
    return floors


def inside(points, normals, floors, up):
    """The floors of some letters and the walls that stand on them, each face
    moved a hair into the groove. The rim stays level with the surface."""
    def facets(t):
        fn = np.cross(t[:, 1] - t[:, 0], t[:, 2] - t[:, 0])
        size = np.linalg.norm(fn, axis=1)
        return fn / np.maximum(size, 1e-12)[:, None], size

    at, beside = neighbors(points)
    fn, size = facets(points)
    upright = np.abs(fn @ up) < 0.5
    groove, todo = floors.copy(), list(np.nonzero(floors)[0])
    while todo:
        i = todo.pop()
        for a, b in EDGES:
            for j in beside[frozenset((at[i, a], at[i, b]))]:
                if upright[j] and not groove[j]:
                    groove[j] = True
                    todo.append(j)

    # A corner moves so that each face that meets in it has moved by a hair.
    rim = set(at[~groove].ravel())
    faces = {}
    for i in np.nonzero(groove & (size > 1e-7))[0]:
        for c in at[i]:
            faces.setdefault(c, []).append(fn[i])
    move = np.zeros((at.max() + 1, 3))
    for c, rows in faces.items():
        want = [HAIR] * len(rows)
        if c in rim:
            rows, want = rows + [up], want + [0]
        move[c] = np.linalg.lstsq(np.array(rows), np.array(want), rcond=0.1)[0]

    # Where a corner is rounded by less than the hair, its pieces turn over
    # and their neighbors cross in front of them. Those pieces are left out.
    moved = points[groove] + move[at[groove]]
    stands = np.einsum("ij,ij->i", facets(np.round(moved, 4))[0], fn[groove]) > 0
    return moved[stands], normals[groove][stands]


# ----------------------------------------------------------------------

def valve_plate(sheet):
    """The plate on the back: the title block's logo with its frame filled
    and its letters left open, scaled to the plate's measured width."""
    lines = [q / MM for q in strokes(sheet[0], LOGO_BOX)]
    found = sorted(loops(lines), key=lambda lo: -lo[0].area)
    frame, letters = found[0][0], filled(found[2:])       # found[1] is the frame's inner line
    x0, y0, x1, y1 = frame.bounds
    plate = shapely.box(x0, y0, x1, y1).difference(letters)
    k = PLATE_WIDTH / (x1 - x0)
    middle = np.array([(x0 + x1) / 2, (y0 + y1) / 2])
    return shapely.transform(plate, lambda c: (c - middle) * k + (0, PLATE_MIDDLE_Z)).simplify(FINE)


def main():
    import fitz
    sheet = fitz.open(PDF)
    credit = "Valve Steam Controller (2026) CAD, CC BY-NC-SA 4.0"

    front = register(sheet, FRONT)
    signs = [(name, part, on_part(front, part, FRONT), FRONT) for name, part in PRINT.items()]
    signs.append(("ValvePlate.obj", "MainBody.obj", valve_plate(sheet), BEHIND))
    for name, part, area, view in signs:
        p, n = printed(part, area, view, name)
        x0, y0, x1, y1 = area.bounds
        count = save(name, p, n, [name, credit, f"Printed on {part}, by tools/steam_controller_2026_signs.py"])
        print(f"  {name:28s} {x1 - x0:5.2f} x {y1 - y0:4.2f} mm  {area.area:6.2f} mm2  {count:5,} tris  on {part}")

    above = register(sheet, ABOVE)
    for part in ENGRAVED:
        p, n, head = load(part)
        if NOTE in head:
            print(f"  {part:28s} has its letters already")
            continue
        area = on_part(above, part, ABOVE, largest=4.0)
        p, n = engraved(p, n, area, ABOVE, part)
        x0, y0, x1, y1 = area.bounds
        count = save(part, p, n, head + [NOTE])
        print(f"  {part:28s} {x1 - x0:5.2f} x {y1 - y0:4.2f} mm  {area.area:6.2f} mm2  {count:5,} tris  letters cut")

    for part in ENGRAVED + IN_THE_CAD:
        name = part.replace(".obj", "-Symbol.obj")
        p, n, _ = load(part)
        if part in ENGRAVED:
            floors = floors_under(p, n, on_part(above, part, ABOVE, largest=4.0), ABOVE)
            up = np.array(ABOVE["viewer"], float)
        else:
            floors = floors_in_the_cad(p, n, part)
            up = n[floors].reshape(-1, 3).mean(0)
            up /= np.linalg.norm(up)
        p, n = inside(p, n, floors, up)
        count = save(name, p, n, [name, credit,
                                  f"The inside of the letters in {part}, by tools/steam_controller_2026_signs.py"])
        print(f"  {name:32s} {count:5,} tris  in {part}")


if __name__ == "__main__":
    main()
