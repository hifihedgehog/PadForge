"""Repair the letter B and part the glossy face from the dull shell on the
2015 Steam Controller.

Usage:
    pip install numpy shapely
    python tools/steam_controller_2015_surfaces.py FOLDER
    (FOLDER holds B2.obj, B2-Symbol.obj and MainBody.obj as
     steam_controller_2015_mesh.py writes them)

It reads the three meshes from FOLDER and writes B2.obj, MainBody.obj and
MainBody-Gloss.obj to PadForge.App/3DModels/SteamController. The same
meshes give the same bytes on every run.

The letter B. Its two counters are islands of the black cap that stand
inside the colored letter. steam_controller_2015_mesh.py meshes the caps
with elements of at least 1.0 mm, and the islands are hardly wider. The
mesher left the rounded end of each island out, so each face covered little
more than half of its counter and the eye fell 1.2 mm deep beside it. The
letter's own mesh is finer (0.4 mm) and has the whole outline of both
counters, with the same places and the same surface normals, since the two
solids meet there. Each island gets its face from that outline.

The glossy face. The real shell has two surfaces. The face around the plate
with the buttons is polished: the strip above the plate, the inside of both
grips and the bridge below. The plate, the rim around it all and the outside
of the grips are dull. The border was read in two photos of the controller
through cameras fitted to the model. Both photos and both halves agree
within half a millimeter, and on the grips an edge of Valve's own CAD runs
within 0.6 mm of it. The polished face becomes a mesh of its own, so that it
can have a material of its own. Triangles across the border are cut on it,
with the normals blended, so the two meshes meet without a gap and without a
crease.
"""
import os
import sys

import numpy as np
import shapely

PROJ_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MODELS = os.path.join(PROJ_ROOT, "PadForge.App", "3DModels", "SteamController")

# The right half of the polished face and of the plate in it, x and z in mm.
FACE = ((0, 34.3), (10, 34.3), (18.7, 34.05), (26, 34.0), (33.5, 33.9),
        (40.5, 33.6), (46, 33.1), (49.5, 32.5), (53.4, 31.4), (56.5, 30.0),
        (59.2, 28.3), (62.1, 25.7), (64.5, 22.3), (66.1, 17.8), (67.2, 12.3),
        (67.9, 6.2), (68.1, 0), (67.9, -5), (67.4, -10.5), (66.4, -16),
        (65.0, -22), (63.4, -27.8), (61.9, -32.7), (60.1, -37.5),
        (58.2, -42.5), (56.3, -47.3), (54.5, -51.5), (52.5, -55.3),
        (50.1, -59.3), (47.6, -62.8), (44.9, -66.3), (42, -70), (0, -70))
# The plate's upper corner lies under the trackpad, where the shell is open.
PLATE = ((0, 24.2), (30.5, 24.2), (33, 10), (43.05, -10.5), (39.7, -15),
         (35.6, -20), (31.5, -25), (27.5, -30), (26.1, -31.3), (24.3, -32.3),
         (22.5, -32.6), (0, -32.6))
NEAR = 0.6          # a CAD face that crosses the border by less than this ends there, in mm
THIN = 0.02         # a corner this near to the border lies on it, in mm


class Mesh:
    """An OBJ file whose corners have one normal each, as
    steam_controller_2015_mesh.py writes them. Set at to give each corner a
    place in a picture."""

    def __init__(self, path):
        self.head, self.group, self.at, v, vn, f = [], "", None, [], [], []
        with open(path, encoding="utf-8") as fh:
            for line in fh:
                if line.startswith("v "):
                    v.append([float(x) for x in line.split()[1:]])
                elif line.startswith("vn "):
                    vn.append([float(x) for x in line.split()[1:]])
                elif line.startswith("f "):
                    f.append([int(c.split("/")[0]) - 1 for c in line.split()[1:]])
                elif line.startswith("#"):
                    self.head.append(line[1:].strip())
                elif line.startswith("g "):
                    self.group = line.split()[1]
        self.v, self.n, self.f = np.array(v), np.array(vn), np.array(f)

    def save(self, name, folder=MODELS):
        """Write the corners the triangles use. The last ones move into the
        places that fell free, so that the rest of the file stays as it
        was."""
        used = np.zeros(len(self.v), bool)
        used[self.f] = True
        count = used.sum()
        to = np.arange(len(self.v))
        to[np.nonzero(used[count:])[0] + count] = np.nonzero(~used[:count])[0]
        v, n = np.zeros((count, 3)), np.zeros((count, 3))
        v[to[used]], n[to[used]] = self.v[used], self.n[used]
        f, corner = to[self.f] + 1, "%d//%d"
        with open(os.path.join(folder, name), "w", encoding="utf-8", newline="\n") as fh:
            for line in self.head:
                fh.write(f"# {line}\n")
            for c in v:
                fh.write("v %.4f %.4f %.4f\n" % tuple(c))
            if self.at is not None:
                at, corner = np.zeros((count, 2)), "%d/%d/%d"
                at[to[used]] = self.at[used]
                for c in at:
                    fh.write("vt %.4f %.4f\n" % tuple(c))
            for c in n:
                fh.write("vn %.4f %.4f %.4f\n" % tuple(c))
            if self.group:
                fh.write(f"g {self.group}\n")
            for t in f:
                fh.write("f " + " ".join(corner % ((c,) * corner.count("d")) for c in t) + "\n")
        print(f"  {name:20s} {len(f):7,} triangles {len(v):7,} corners")


def faces(m):
    """The number of each triangle's CAD face: the triangles that share
    corners."""
    root = np.arange(len(m.v))

    def find(i):
        while root[i] != i:
            root[i] = root[root[i]]
            i = root[i]
        return i

    for a, b, c in m.f:
        a = find(a)
        root[find(b)] = a
        root[find(c)] = a
    return np.array([find(i) for i in m.f[:, 0]])


def rims(tris):
    """The closed outlines of some triangles, as corner numbers in order."""
    edges = {(t[i], t[(i + 1) % 3]) for t in tris.tolist() for i in range(3)}
    after = {a: b for a, b in edges if (b, a) not in edges}
    out = []
    while after:
        start = at = min(after)
        loop = [start]
        while after[at] != start:
            loop.append(after[at])
            at = after.pop(at)
        after.pop(at)
        out.append(loop)
    return out


def level_the_counters(folder):
    """Give the two islands in the letter B whole faces."""
    cap, letter = Mesh(os.path.join(folder, "B2.obj")), Mesh(os.path.join(folder, "B2-Symbol.obj"))
    # The corners of the letter's face, which looks to the front.
    places = {tuple(p): i for i, p in enumerate(map(tuple, letter.v)) if letter.n[i, 1] < -0.9}
    of, print_of = faces(cap), faces(letter)
    done = 0
    for face in np.unique(of):
        mine = of == face
        corners = np.unique(cap.f[mine])
        # An island's face is the one whose corners all lie on the letter's.
        at = [places.get(tuple(p)) for p in cap.v[corners]]
        if None in at or cap.n[corners, 1].max() > -0.9:
            continue
        ink = letter.f[print_of == print_of[(letter.f == at[0]).any(1)][0]]
        rim = next(r for r in rims(ink) if set(at) <= set(r))
        # The letter lies to the left of its rims, so the island lies to the
        # left of the same rim walked backward.
        rim = rim[::-1]
        number = {i: c for i, c in zip(at, corners)}
        for i in rim:
            if i not in number:
                number[i] = len(cap.v)
                cap.v, cap.n = np.vstack([cap.v, letter.v[i]]), np.vstack([cap.n, letter.n[i]])
        back = {(letter.v[i, 0], letter.v[i, 2]): number[i] for i in rim}
        flat = shapely.Polygon([(letter.v[i, 0], letter.v[i, 2]) for i in rim])
        new = []
        for t in shapely.constrained_delaunay_triangles(flat).geoms:
            t = [back[c] for c in t.exterior.coords[:3]]
            p = cap.v[t]
            if np.cross(p[1] - p[0], p[2] - p[0]) @ cap.n[t].sum(0) < 0:
                t = t[::-1]
            new.append(t)
        old = mine.sum()
        of = np.concatenate([of[~mine], np.full(len(new), -1)])
        cap.f = np.concatenate([cap.f[~mine], sorted(new)])
        print(f"  B2.obj: a counter of {flat.area:.2f} mm2, its face had {old} triangles and has {len(new)}")
        done += 1
    if done != 2:
        raise SystemExit(f"B2.obj: {done} counters found, not two")
    cap.save("B2.obj")


def whole(half):
    """An outline that is the same on both sides."""
    return shapely.Polygon([*half, *[(-x, z) for x, z in half[::-1]]]).buffer(0)


def part_the_shell(folder):
    """Cut the polished face out of the shell."""
    m = Mesh(os.path.join(folder, "MainBody.obj"))
    area = whole(FACE).difference(whole(PLATE))
    flat = shapely.points(m.v[:, [0, 2]])
    far = shapely.distance(area.boundary, flat)
    far = np.where(shapely.contains(area, flat), far, -far)
    far[abs(far) < THIN] = 0

    # Only the shell's front counts, not what lies under it: the CAD faces
    # that look to the front, taken whole, since they run over the lower edge
    # down to the seam. A CAD face that crosses the border by a hair ends
    # there and is not cut.
    side = np.cross(m.v[m.f[:, 1]] - m.v[m.f[:, 0]], m.v[m.f[:, 2]] - m.v[m.f[:, 0]])
    of, front = faces(m), np.zeros(len(m.f), bool)
    for face in np.unique(of):
        mine = of == face
        size = np.linalg.norm(side[mine], axis=1)
        if side[mine, 1].sum() > -0.3 * size.sum() or m.v[m.f[mine], 1].max() > 1.0:
            continue
        front[mine] = True
        corners = np.unique(m.f[mine])
        if min(far[corners].max(), -far[corners].min()) < NEAR:
            within = far[m.f[mine]].mean(1) @ size > 0
            far[corners] = 1 if within else -1

    v, n, points = list(m.v), list(m.n), {}

    def crossing(a, b):
        """The point of an edge that lies on the border."""
        if far[a] < far[b]:
            a, b = b, a
        if (a, b) not in points:
            t = far[a] / (far[a] - far[b])
            points[a, b] = len(v)
            v.append(m.v[a] + (m.v[b] - m.v[a]) * t)
            w = m.n[a] + (m.n[b] - m.n[a]) * t
            n.append(w / np.linalg.norm(w))
        return points[a, b]

    gloss, rest, cut = [], [], 0
    for i, t in enumerate(m.f.tolist()):
        d = far[t]
        if not front[i] or d.max() <= 0:
            rest.append(t)
        elif d.min() >= 0:
            gloss.append(t)
        else:
            cut += 1
            for part, sign in ((gloss, 1), (rest, -1)):
                ring = []
                for a, b in ((t[0], t[1]), (t[1], t[2]), (t[2], t[0])):
                    if far[a] * sign >= 0:
                        ring.append(a)
                    if far[a] * far[b] < 0:
                        ring.append(crossing(a, b))
                for k in range(1, len(ring) - 1):
                    part.append([ring[0], ring[k], ring[k + 1]])
    print(f"  MainBody.obj: {cut} triangles cut, {len(gloss) + len(rest) - len(m.f)} more in all")

    m.v, m.n = np.array(v), np.array(n)
    m.f = np.array(rest)
    m.save("MainBody.obj")
    m.f = np.array(gloss)
    m.head = ["MainBody-Gloss.obj", *m.head[1:],
              "The polished face of MainBody.obj, by tools/steam_controller_2015_surfaces.py"]
    m.group = "MainBody-Gloss"
    m.save("MainBody-Gloss.obj")


def main():
    if len(sys.argv) != 2:
        raise SystemExit("Name the folder with the former meshes.")
    level_the_counters(sys.argv[1])
    part_the_shell(sys.argv[1])


if __name__ == "__main__":
    main()
