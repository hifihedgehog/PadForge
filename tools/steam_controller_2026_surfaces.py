"""Open the stick wells, knurl the sticks and draw the gaps around the
trackpads and the dull buttons of the 2026 Steam Controller.

Usage:
    pip install numpy pillow shapely
    python tools/steam_controller_2026_surfaces.py FOLDER
    (FOLDER holds the meshes as steam_controller_2026_mesh.py,
     steam_controller_2026_pads.py and steam_controller_2026_signs.py
     write them)

It reads the shell and the meshes of the two sticks from FOLDER and writes
them, Gaps.obj and Knurl.png to PadForge.App/3DModels/SteamController2. The
same meshes give the same bytes on every run.

Valve's CAD is one merged solid, so nothing in it is open. A flat ring closes
the well around each stick, and the trackpads and buttons grow out of the
shell without a gap. The rubber on the sticks is smooth.

The wells. On the real controller each stick stands in an open well, on a
glossy black dome that moves with it. The flat ring is cut out of the shell
from the stick to where the rounding of the well's edge begins, at
9.5 mm. The dome goes on from the stick's foot in the same mesh, so it
turns with the stick and lights with its button. Its shape was read in
photos of the controller: it falls 4.5 mm over 2.9 mm. A dark cup behind it
closes the shell, which is hollow in the model.

The sticks. The disc on each stick is glossy black and the ring around it is
dull rubber. steam_controller_2026_mesh.py parted the two along a ragged line
inside the rounding between them. The ring gets the whole rounding, so the
disc ends in a circle. The ring is knurled from its crest over the side to
its back, with a smooth lip beside the disc. The knurl is a honeycomb of
small scales, 80 to a turn in rows 0.59 mm apart, measured in a photo laid
flat around the ring. A mesh would need thousands of triangles for it, so it
is a picture of the ring laid flat, with a scale more on each side, and the
ring is turned anew from its own outline with 80 corners to a turn.

The gaps. A dark gap of 0.4 mm runs around each trackpad, measured in the
same photos, and one of 0.25 mm around View, Menu, the Steam button and the
three dots, which are as dull and as dark as the shell. A gap is laid on the
shell along the opening the part stands in, raised as the printed signs are.

The small light between View and Menu is black glass on the real controller.
It gets a lens of its own, a hair in front of the shell's.
"""
import os
import sys

import numpy as np
import shapely
from PIL import Image

import steam_controller_2015_surfaces as surfaces
import steam_controller_2026_signs as signs

STICKS = {"Left": (-23.0, -31.5), "Right": (23.0, -31.5)}
LID = 28.25                 # how far the flat ring stands to the front, in mm
EDGE = 9.51                 # its outer edge, where the rounding of the well begins
# The dome from the stick's foot down: radius and height in mm.
DOME = ((6.42, 28.25), (7.0, 27.8), (7.6, 27.3), (8.2, 26.6), (8.7, 25.8), (9.1, 24.8), (9.3, 23.8))
ROUNDING = (6.255, 36.05)   # where the rounding between disc and ring begins: radius and height
CUP = ((9.48, 28.2), (9.48, 20.0), (0, 20.0))
AROUND = 64                 # pieces around a stick
# How wide the gap around a part is, in mm.
GAPS = {"LeftPadTouch.obj": 0.38, "RightPadTouch.obj": 0.38,
        "Back.obj": 0.25, "Start.obj": 0.25, "Special.obj": 0.25, "ThreeDots.obj": 0.25}
LIGHT = (0.0, -8.7)         # the small light, and its lens as radius and height
LENS = ((0, 27.95), (0.4, 27.9), (0.73, 27.8))
SCALES, ROW = 80, 0.59      # the knurl: scales to a turn, and from row to row in mm
KNURL = (7.33, 7.36)        # its first and its last radius, on the crest and on the back
DOT = 13                    # pixels from scale to scale
FINE = DOT * SCALES / (2 * np.pi * 8.65)    # pixels to a millimeter of the outline
LIP, DEEP, HIGH = 41, 24, 62                # grays of the lip, between the scales and on them


def turned(middle, profile, inward=False):
    """A profile of radius and height turned around a stick's axis: corners,
    normals and triangles that face outward, or inward."""
    p = np.array(profile, float)
    slope = np.gradient(p, axis=0)
    out = np.column_stack([-slope[:, 1], slope[:, 0]]) / np.linalg.norm(slope, axis=1, keepdims=True)
    if inward:
        out = -out
    v, n, f = [], [], []
    for r, h, a, b in np.column_stack([p, out]):
        for i in range(AROUND):
            t = 2 * np.pi * i / AROUND
            v.append((middle[0] + r * np.cos(t), -h, middle[1] + r * np.sin(t)))
            n.append((a * np.cos(t), -b, a * np.sin(t)))
    v, n = np.array(v), np.array(n)
    for row in range(len(p) - 1):
        for i in range(AROUND):
            j = (i + 1) % AROUND
            a, b, c, d = (row * AROUND + i, row * AROUND + j,
                          (row + 1) * AROUND + i, (row + 1) * AROUND + j)
            for t in ((a, b, d), (a, d, c)):
                side = np.cross(v[t[1]] - v[t[0]], v[t[2]] - v[t[0]])
                if np.linalg.norm(side) > 1e-9:
                    f.append(t if side @ n[list(t)].sum(0) > 0 else t[::-1])
    return v, n, np.array(f)


def joined(*parts):
    """Several meshes as one."""
    start = np.cumsum([0] + [len(p[0]) for p in parts])
    return (np.concatenate([p[0] for p in parts]), np.concatenate([p[1] for p in parts]),
            np.concatenate([p[2] + s for p, s in zip(parts, start)]))


def open_the_wells(folder):
    """Cut the flat rings out of the shell."""
    shell = surfaces.Mesh(os.path.join(folder, "MainBody.obj"))
    p, ring = shell.v[shell.f], np.zeros(len(shell.f), bool)
    for x, z in STICKS.values():
        ring |= ((np.hypot(p[..., 0] - x, p[..., 2] - z).max(1) < EDGE)
                 & (abs(p[..., 1] + LID).max(1) < 0.01))
    if not ring.any():
        raise SystemExit("MainBody.obj: its wells are open already")
    print(f"  MainBody.obj: {ring.sum()} triangles closed the two wells")
    shell.f = shell.f[~ring]
    shell.head.append("Its stick wells were opened by tools/steam_controller_2026_surfaces.py")
    shell.save("MainBody.obj", signs.MODELS)


def outline(ring, middle):
    """The rows of corners a ring consists of: radius, height and the two
    parts of the normal, from the disc over the crest and the side to the
    back, and how far along the outline each one lies."""
    used = np.unique(ring.f)
    v, n = ring.v[used], ring.n[used]
    x, z = v[:, 0] - middle[0], v[:, 2] - middle[1]
    r = np.hypot(x, z)
    corners = np.column_stack([r, -v[:, 1], (n[:, 0] * x + n[:, 2] * z) / r, -n[:, 1]])
    _, first, row, count = np.unique(corners[:, :2].round(2), axis=0, return_index=True,
                                     return_inverse=True, return_counts=True)
    rows = np.array([corners[row.ravel() == i].mean(0) for i in np.nonzero(count > 80)[0]])
    rows = rows[np.argsort(-np.arctan2(rows[:, 1] - 34.2, rows[:, 0] - 7.3))]
    kept = [rows[0]]
    for p in rows[1:-1]:
        if np.hypot(*(p[:2] - kept[-1][:2])) > 0.055:
            kept.append(p)
    kept = np.array([*kept, rows[-1]])
    way = np.concatenate([[0], np.cumsum(np.hypot(*np.diff(kept[:, :2], axis=0).T))])
    return kept, way


def finish_the_sticks(folder):
    """Let the disc on each stick end in a circle, give the ring its knurl
    and let the stick go on below its foot."""
    for side, middle in STICKS.items():
        stick = surfaces.Mesh(os.path.join(folder, f"{side}StickClick.obj"))
        ring = surfaces.Mesh(os.path.join(folder, f"Joystick-{side}-Ring.obj"))

        def far_and_high(m):
            p = m.v[m.f]
            return np.hypot(p[..., 0] - middle[0], p[..., 2] - middle[1]), -p[..., 1]

        far, high = far_and_high(stick)
        rounding = (far.min(1) > ROUNDING[0]) & (high.min(1) > ROUNDING[1])
        far, high = far_and_high(ring)
        foot = (far.min(1) < ROUNDING[0]) & (high.max(1) < 33)
        whole = joined((ring.v, ring.n, ring.f), (stick.v, stick.n, stick.f[rounding]))
        stick.v, stick.n, stick.f = joined((stick.v, stick.n, stick.f[~rounding]),
                                           (ring.v, ring.n, ring.f[foot]), turned(middle, DOME))
        print(f"  {side} stick: {rounding.sum()} triangles go from the disc to the ring, {foot.sum()} back")
        stick.head.append("Its dome was added by tools/steam_controller_2026_surfaces.py")
        stick.save(f"{side}StickClick.obj", signs.MODELS)

        ring.v, ring.n, ring.f = whole
        rows, way = outline(ring, middle)
        if side == "Left":
            knurl(rows, way)
        ring.v, ring.n, ring.at, ring.f = around(middle, rows, way)
        ring.head.append("Turned anew for its knurl by tools/steam_controller_2026_surfaces.py")
        ring.save(f"Joystick-{side}-Ring.obj", signs.MODELS)


def height(way):
    """The height of the picture, in pixels."""
    return int(np.ceil(way[-1] * FINE)) + 4


def knurl(rows, way):
    """Draw a ring's rubber laid flat: a turn across, and the outline
    downward from the disc."""
    over = np.arange(rows[:, 0].argmax() + 1)
    top = np.interp(KNURL[0], rows[over, 0], way[over])
    back = np.interp(-KNURL[1], -rows[len(over):, 0], way[len(over):])
    y, x = np.mgrid[:height(way), :(SCALES + 2) * DOT] + 0.5
    x, y = x / DOT, (y - 2) / FINE
    row = (y - top) / ROW
    scale = (2 * np.cos(2 * np.pi * x) * np.cos(np.pi * row) + np.cos(2 * np.pi * row) + 1.5) / 4.5
    on = np.clip(np.minimum(y - top, back - y) / 0.3, 0, 1)
    gray = LIP + on * (DEEP + (HIGH - DEEP) * scale ** 0.7 - LIP)
    rgb = np.stack([gray - 1, gray, gray + 2], -1).round().astype(np.uint8)
    Image.fromarray(rgb).save(os.path.join(signs.MODELS, "Knurl.png"))
    print(f"  Knurl.png            {rgb.shape[1]} x {rgb.shape[0]} pixels")


def around(middle, rows, way):
    """Turn an outline around a stick's axis, with a place in the picture for
    each corner: corners, normals, places and triangles."""
    v, n, at, f = [], [], [], []
    for i in range(SCALES + 1):
        t = 2 * np.pi * i / SCALES
        for (r, h, a, b), e in zip(rows, way):
            v.append((middle[0] + r * np.cos(t), -h, middle[1] + r * np.sin(t)))
            n.append((a * np.cos(t), -b, a * np.sin(t)))
            at.append(((i + 1) / (SCALES + 2), 1 - (e * FINE + 2) / height(way)))
    for i in range(SCALES):
        for k in range(len(rows) - 1):
            a, b = i * len(rows) + k, (i + 1) * len(rows) + k
            f += [(a, a + 1, b + 1), (a, b + 1, b)]
    v, n, f = np.array(v), np.array(n), np.array(f)
    side = np.cross(v[f[:, 1]] - v[f[:, 0]], v[f[:, 2]] - v[f[:, 0]])
    wrong = (side * n[f].sum(1)).sum(1) < 0
    f[wrong] = f[wrong][:, ::-1]
    return v, n, np.array(at), f


def opening(folder, part):
    """The opening in the shell a trackpad or a button stands in, and the
    part's outline, both as they look from the front."""
    def seen(name, box=None):
        p, _, _ = signs.load(name, folder)
        side = np.cross(p[:, 1] - p[:, 0], p[:, 2] - p[:, 0])
        flat = signs.across(p, signs.FRONT)
        on = side[:, 1] < -0.3 * np.linalg.norm(side, axis=1)
        if box is not None:
            x0, z0, x1, z1 = box
            on &= ((flat[..., 0].max(1) > x0) & (flat[..., 0].min(1) < x1)
                   & (flat[..., 1].max(1) > z0) & (flat[..., 1].min(1) < z1))
        return shapely.union_all(shapely.buffer(shapely.polygons(flat[on]), 1e-4))

    rim = shapely.Polygon(max(shapely.get_parts(seen(part)), key=shapely.area).exterior)
    shell = seen("MainBody.obj", rim.buffer(2).bounds)
    holes = [shapely.Polygon(r) for piece in shapely.get_parts(shell) for r in piece.interiors]
    return max(holes, key=shapely.area).buffer(1e-4), rim


def gaps(folder):
    """The dark parts: a cup in each well, the small light, and a line around
    each trackpad and each dull button."""
    parts = [turned(middle, CUP, inward=True) for middle in STICKS.values()]
    parts.append(turned(LIGHT, LENS))
    for part, wide in GAPS.items():
        hole, rim = opening(folder, part)
        area = hole.union(rim).buffer(wide).difference(hole).simplify(signs.FINE)
        p, n = signs.printed("MainBody.obj", area, signs.FRONT, part, folder)
        parts.append((p.reshape(-1, 3), n.reshape(-1, 3), np.arange(3 * len(p)).reshape(-1, 3)))
    v, n, f = joined(*parts)
    count = signs.save("Gaps.obj", v[f], n[f], [
        "Gaps.obj", "Valve Steam Controller (2026) CAD, CC BY-NC-SA 4.0",
        "The stick wells and the gaps around trackpads and buttons, by tools/steam_controller_2026_surfaces.py"])
    print(f"  Gaps.obj             {count:7,} triangles")


def main():
    if len(sys.argv) != 2:
        raise SystemExit("Name the folder with the former meshes.")
    open_the_wells(sys.argv[1])
    finish_the_sticks(sys.argv[1])
    gaps(sys.argv[1])


if __name__ == "__main__":
    main()
